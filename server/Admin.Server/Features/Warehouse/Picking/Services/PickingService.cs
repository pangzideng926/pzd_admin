using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Picking.Services;

/// <summary>
/// 拣货单（<c>wms_pick_list</c>）核心服务实现（S1 B1-03）。
/// </summary>
public sealed class PickingService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    IFifoService fifoService,
    IInventoryReservationService reservationService,
    IUomConversionService uomConversionService,
    ISerialNumberGenerator serialNumberGenerator,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IBarcodeOperationService? barcodeOperationService = null,
    ITaskService? taskService = null,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IPickingService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record SourceLineCandidate(
        string SourcePage,
        long SourceId,
        string SourceNo,
        long SourceLineId,
        long MaterialId,
        long? UomId,
        long WarehouseId,
        long? LocationId,
        string? LotNo,
        decimal NeededQty);

    private sealed class PendingLineDraft
    {
        public string? SourcePage { get; init; }
        public long? SourceId { get; init; }
        public long? SourceLineId { get; init; }
        public string? SourceNo { get; init; }
        public long MaterialId { get; init; }
        public long? UomId { get; init; }
        public long WarehouseId { get; init; }
        public long LocationId { get; init; }
        public string LocationCode { get; set; } = string.Empty;
        public string LotNo { get; init; } = string.Empty;
        public DateTime? ExpireDate { get; set; }
        public decimal PlanQty { get; init; }
        public long? ReservationId { get; set; }
        public bool ReservationOwnedByPick { get; set; }
        public bool NeedsNewReservation { get; init; }
    }

    public async Task<PagedResult<PickListSummaryDto>> GetPageAsync(
        PickListPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim();
        var sourcePage = string.IsNullOrWhiteSpace(query.SourcePage) ? null : query.SourcePage.Trim();
        var keyword = query.Keyword?.Trim();

        var q = db.Queryable<WmsPickList>()
            .WhereIF(hasWhScope, p => allowedWhIds.Contains(p.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, p => p.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.WaveId is > 0, p => p.WaveId == query.WaveId!.Value)
            .WhereIF(status is not null, p => p.Status == status!)
            .WhereIF(sourcePage is not null, p => p.SourcePage == sourcePage!)
            .WhereIF(!string.IsNullOrEmpty(keyword), p =>
                p.PickNo.Contains(keyword!)
                || (p.SourceNo != null && p.SourceNo.Contains(keyword!))
                || (p.Remark != null && p.Remark.Contains(keyword!)))
            .OrderByDescending(p => p.CreatedAt)
            .OrderByDescending(p => p.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var summaries = await MapPickListSummariesAsync(rows, ct);

        return new PagedResult<PickListSummaryDto>
        {
            Items = summaries,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<PickListDetailDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var header = await db.Queryable<WmsPickList>()
            .Where(p => p.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException($"拣货单 {id} 不存在", 404, 404);

        EnsureWarehouseAccess(header.WarehouseId);
        return await BuildDetailDtoAsync(header, ct);
    }

    public async Task<IReadOnlyList<PickableSourceDocDto>> GetPickableSourcesAsync(
        string? sourcePage = null,
        long? warehouseId = null,
        string? keyword = null,
        CancellationToken ct = default)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var normalizedPage = string.IsNullOrWhiteSpace(sourcePage) ? null : sourcePage.Trim().ToLowerInvariant();
        var kw = keyword?.Trim();

        var results = new List<PickableSourceDocDto>();

        if (normalizedPage is null or SalesDocTypes.Order)
        {
            var orders = await db.Queryable<WmsSalOrderHeader>()
                .Where(h => h.DocStatus == DocStatuses.Audited && h.Progress != DocProgresses.Completed)
                .WhereIF(warehouseId is > 0, h => h.WarehouseId == warehouseId!.Value)
                .WhereIF(hasWhScope, h => h.WarehouseId != null && allowedWhIds.Contains(h.WarehouseId.Value))
                .WhereIF(!string.IsNullOrEmpty(kw), h => h.DocNo.Contains(kw!))
                .OrderByDescending(h => h.CreatedAt)
                .Take(50)
                .ToListAsync(ct);

            if (orders.Count > 0)
            {
                var orderIds = orders.Select(o => o.Id).ToList();
                var lines = await db.Queryable<WmsSalOrderLine>()
                    .Where(l => orderIds.Contains(l.HeaderId))
                    .ToListAsync(ct);
                var linesByHeader = lines.GroupBy(l => l.HeaderId).ToDictionary(g => g.Key, g => g.ToList());

                var whIds = orders.Where(o => o.WarehouseId is > 0).Select(o => o.WarehouseId!.Value).Distinct().ToList();
                var partnerIds = orders.Where(o => o.PartnerId is > 0).Select(o => o.PartnerId!.Value).Distinct().ToList();
                var whMap = whIds.Count > 0
                    ? (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id)
                    : [];
                var partnerMap = partnerIds.Count > 0
                    ? (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id)).ToListAsync(ct)).ToDictionary(p => p.Id)
                    : [];

                foreach (var o in orders)
                {
                    var oLines = linesByHeader.GetValueOrDefault(o.Id, []);
                    var rem = oLines.Sum(l => Math.Max(0m, l.Qty - l.ExecutedQty));
                    if (rem <= 0m) continue;

                    results.Add(new PickableSourceDocDto
                    {
                        SourcePage = SalesDocTypes.Order,
                        SourceId = o.Id,
                        SourceNo = o.DocNo,
                        WarehouseId = o.WarehouseId,
                        WarehouseName = o.WarehouseId.HasValue && whMap.TryGetValue(o.WarehouseId.Value, out var w) ? w.Name : null,
                        PartnerId = o.PartnerId,
                        PartnerName = o.PartnerId.HasValue && partnerMap.TryGetValue(o.PartnerId.Value, out var pt) ? pt.Name : null,
                        RemainingQty = rem,
                        LineCount = oLines.Count,
                        CreatedAt = o.CreatedAt
                    });
                }
            }
        }

        if (normalizedPage is null or SalesDocTypes.Delivery)
        {
            var deliveries = await db.Queryable<WmsSalDeliveryHeader>()
                .Where(h => h.DocStatus == DocStatuses.Audited)
                .WhereIF(warehouseId is > 0, h => h.WarehouseId == warehouseId!.Value)
                .WhereIF(hasWhScope, h => h.WarehouseId != null && allowedWhIds.Contains(h.WarehouseId.Value))
                .WhereIF(!string.IsNullOrEmpty(kw), h => h.DocNo.Contains(kw!))
                .OrderByDescending(h => h.CreatedAt)
                .Take(50)
                .ToListAsync(ct);

            if (deliveries.Count > 0)
            {
                var dlvIds = deliveries.Select(d => d.Id).ToList();
                var lines = await db.Queryable<WmsSalDeliveryLine>()
                    .Where(l => dlvIds.Contains(l.HeaderId))
                    .ToListAsync(ct);
                var linesByHeader = lines.GroupBy(l => l.HeaderId).ToDictionary(g => g.Key, g => g.ToList());

                var whIds = deliveries.Where(d => d.WarehouseId is > 0).Select(d => d.WarehouseId!.Value).Distinct().ToList();
                var partnerIds = deliveries.Where(d => d.PartnerId is > 0).Select(d => d.PartnerId!.Value).Distinct().ToList();
                var whMap = whIds.Count > 0
                    ? (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id)
                    : [];
                var partnerMap = partnerIds.Count > 0
                    ? (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id)).ToListAsync(ct)).ToDictionary(p => p.Id)
                    : [];

                foreach (var d in deliveries)
                {
                    var dLines = linesByHeader.GetValueOrDefault(d.Id, []);
                    var qty = dLines.Sum(l => l.Qty);
                    if (qty <= 0m) continue;

                    results.Add(new PickableSourceDocDto
                    {
                        SourcePage = SalesDocTypes.Delivery,
                        SourceId = d.Id,
                        SourceNo = d.DocNo,
                        WarehouseId = d.WarehouseId,
                        WarehouseName = d.WarehouseId.HasValue && whMap.TryGetValue(d.WarehouseId.Value, out var w) ? w.Name : null,
                        PartnerId = d.PartnerId,
                        PartnerName = d.PartnerId.HasValue && partnerMap.TryGetValue(d.PartnerId.Value, out var pt) ? pt.Name : null,
                        Carrier = d.Carrier,
                        RemainingQty = qty,
                        LineCount = dLines.Count,
                        CreatedAt = d.CreatedAt
                    });
                }
            }
        }

        return results.OrderByDescending(x => x.CreatedAt).ToList();
    }

    public async Task<PickListDetailDto> GenerateAsync(
        GeneratePickListRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            if (request.ReservationIds is { Count: > 0 })
            {
                return await CreateFromReservationIdsInternalAsync(
                    request.ReservationIds,
                    request.AssigneeUserId,
                    request.AutoRelease,
                    request.Remark,
                    ct);
            }

            if (request.SourceId is not > 0)
            {
                throw new BizException("必须指定有效的来源单据 ID 或预留记录 ID", 422, 422);
            }

            var srcPage = string.IsNullOrWhiteSpace(request.SourcePage)
                ? SalesDocTypes.Order
                : request.SourcePage.Trim().ToLowerInvariant();

            return await CreateFromSourcesInternalAsync(
                waveId: null,
                explicitWarehouseId: null,
                [(srcPage, request.SourceId.Value)],
                request.AssigneeUserId,
                request.AutoRelease,
                request.Remark,
                ct);
        }, ct);
    }

    public async Task<PickListDetailDto> CreateForWaveAsync(
        long waveId,
        long warehouseId,
        IReadOnlyList<(string SourcePage, long SourceId)> sources,
        long? assigneeUserId,
        bool autoRelease,
        string? remark,
        CancellationToken ct = default)
    {
        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
            await CreateFromSourcesInternalAsync(
                waveId,
                warehouseId,
                sources,
                assigneeUserId,
                autoRelease,
                remark,
                ct), ct);
    }

    public async Task<PickListDetailDto> ReleaseAsync(
        long id,
        ReleasePickListRequest? request = null,
        CancellationToken ct = default)
    {
        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.PickList, [id], ct);
            var header = await db.Queryable<WmsPickList>().Where(p => p.Id == id).FirstAsync(ct)
                ?? throw new BizException($"拣货单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(header.WarehouseId);

            if (!string.Equals(header.Status, PickListStatuses.Draft, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"拣货单当前状态为「{header.Status}」，仅草稿状态可下达", 422, 422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            header.Status = PickListStatuses.Released;
            header.ReleasedAt = now;
            if (request?.AssigneeUserId is > 0)
            {
                header.AssigneeUserId = request.AssigneeUserId.Value;
            }
            if (!string.IsNullOrWhiteSpace(request?.Remark))
            {
                header.Remark = string.IsNullOrWhiteSpace(header.Remark)
                    ? request.Remark.Trim()
                    : $"{header.Remark}；{request.Remark.Trim()}";
            }
            header.UpdatedBy = userId;
            header.UpdatedAt = now;

            await db.Updateable(header)
                .UpdateColumns(x => new { x.Status, x.ReleasedAt, x.AssigneeUserId, x.Remark, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<PickListDetailDto> CancelAsync(
        long id,
        CancelPickListRequest? request = null,
        CancellationToken ct = default)
    {
        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.PickList, [id], ct);
            var header = await db.Queryable<WmsPickList>().Where(p => p.Id == id).FirstAsync(ct)
                ?? throw new BizException($"拣货单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(header.WarehouseId);

            if (string.Equals(header.Status, PickListStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("拣货单已取消，请勿重复操作", 422, 422);
            }

            if (string.Equals(header.Status, PickListStatuses.Picked, StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Status, PickListStatuses.Packed, StringComparison.OrdinalIgnoreCase)
                || header.TotalPickedQty > 0m)
            {
                throw new BizException("拣货单已发生拣货或已完成，禁止取消", 422, 422);
            }

            var lines = await db.Queryable<WmsPickListLine>()
                .Where(l => l.PickListId == id)
                .ToListAsync(ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;

            // 仅释放由拣货单自身新建的预留；来源销售订单等原单预留保持归属原单不被破坏
            var pickOwnedReservationIds = lines
                .Where(l => l.ReservationOwnedByPick && l.ReservationId is > 0)
                .Select(l => l.ReservationId!.Value)
                .Distinct()
                .ToList();

            foreach (var resId in pickOwnedReservationIds)
            {
                var res = await db.Queryable<InvReservation>().Where(r => r.Id == resId).FirstAsync(ct);
                if (res is not null
                    && string.Equals(res.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                    && res.RemainingQty > 0m)
                {
                    await reservationService.ReleaseByIdAsync(
                        resId,
                        qty: res.RemainingQty,
                        remark: $"取消拣货单 {header.PickNo} 释放预留",
                        ct);
                }
            }

            // 兜底释放任何挂载在 wms_pick_list 来源上的预留
            await reservationService.ReleaseBySourceAsync(
                PickingTables.PickList,
                header.Id,
                sourceLineId: null,
                remark: $"取消拣货单 {header.PickNo} 释放预留",
                ct);

            foreach (var line in lines)
            {
                line.Status = PickListLineStatuses.Cancelled;
                line.UpdatedBy = userId;
                line.UpdatedAt = now;
                await db.Updateable(line)
                    .UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            header.Status = PickListStatuses.Cancelled;
            header.CancelledAt = now;
            if (!string.IsNullOrWhiteSpace(request?.Reason))
            {
                header.Remark = string.IsNullOrWhiteSpace(header.Remark)
                    ? $"取消：{request.Reason.Trim()}"
                    : $"{header.Remark}；取消：{request.Reason.Trim()}";
            }
            header.UpdatedBy = userId;
            header.UpdatedAt = now;

            await db.Updateable(header)
                .UpdateColumns(x => new { x.Status, x.CancelledAt, x.Remark, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            await SyncWaveStatusFromPickListsAsync(header.WaveId, userId, now, ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<PickListDetailDto> PickLineAsync(
        long id,
        PickLineRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LineId <= 0)
        {
            throw new BizException("必须指定拣货明细行 ID", 422, 422);
        }
        if (request.Qty <= 0m)
        {
            throw new BizException("拣货数量必须大于 0", 422, 422);
        }

        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.PickList, [id], ct);
            var header = await db.Queryable<WmsPickList>().Where(p => p.Id == id).FirstAsync(ct)
                ?? throw new BizException($"拣货单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(header.WarehouseId);

            if (header.Status is not (PickListStatuses.Released or PickListStatuses.Picking))
            {
                throw new BizException($"拣货单当前状态为「{header.Status}」，仅已下达或拣货中状态允许确认拣货", 422, 422);
            }

            await dbLockManager.LockRowsAsync(db, PickingTables.PickListLine, [request.LineId], ct);
            var lines = await db.Queryable<WmsPickListLine>()
                .Where(l => l.PickListId == id)
                .OrderBy(l => l.PickSeq)
                .ToListAsync(ct);

            var line = lines.FirstOrDefault(l => l.Id == request.LineId)
                ?? throw new BizException($"拣货明细行 {request.LineId} 不存在", 404, 404);

            if (string.Equals(line.Status, PickListLineStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("该拣货明细行已取消", 422, 422);
            }

            // 1. 库位校验
            if (request.LocationId is > 0 && request.LocationId.Value != line.LocationId)
            {
                throw new BizException($"库位不匹配：应拣库位 {line.LocationCode}，实际传入库位不符", 422, 422);
            }
            if (!string.IsNullOrWhiteSpace(request.LocationCode)
                && !string.Equals(request.LocationCode.Trim(), line.LocationCode, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"库位不匹配：应拣库位「{line.LocationCode}」，实际扫码「{request.LocationCode.Trim()}」", 422, 422);
            }

            // 2. 物料与批次校验
            if (request.MaterialId is > 0 && request.MaterialId.Value != line.MaterialId)
            {
                throw new BizException("物料不匹配，禁止错拣", 422, 422);
            }
            if (!string.IsNullOrWhiteSpace(request.LotNo)
                && !string.IsNullOrEmpty(line.LotNo)
                && !string.Equals(request.LotNo.Trim(), line.LotNo, StringComparison.Ordinal))
            {
                throw new BizException($"批次不匹配：应拣批号「{line.LotNo}」，实际「{request.LotNo.Trim()}」", 422, 422);
            }

            // 3. 条码核验（支持 BarcodeId 或 BarcodeCode）
            var pickedBarcodes = DeserializePickedBarcodes(line.PickedBarcodesJson);
            if (request.BarcodeId is > 0 || !string.IsNullOrWhiteSpace(request.BarcodeCode))
            {
                var bc = request.BarcodeId is > 0
                    ? await db.Queryable<BcBarcode>().Where(b => b.Id == request.BarcodeId.Value).FirstAsync(ct)
                    : await db.Queryable<BcBarcode>().Where(b => b.Code == request.BarcodeCode!.Trim()).FirstAsync(ct);

                if (bc is null)
                {
                    throw new BizException("扫描的条码不存在", 422, 422);
                }

                if (barcodeOperationService is not null)
                {
                    var bcDetail = await barcodeOperationService.GetDetailAsync(bc.Code, ct);
                    if (bcDetail.Barcode.IsHeld)
                    {
                        throw new BizException($"条码「{bc.Code}」已挂起（{bcDetail.Barcode.HoldReason}），禁止拣货", 422, 422);
                    }
                }

                if (!string.Equals(bc.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{bc.Code}」已作废，禁止拣货", 422, 422);
                }
                if (!string.Equals(bc.FlowStatus, BarcodeFlowStatuses.InStock, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{bc.Code}」非在库状态（{bc.FlowStatus}），禁止拣货", 422, 422);
                }
                if (bc.MaterialId != line.MaterialId)
                {
                    throw new BizException($"条码「{bc.Code}」物料与拣货行不匹配", 422, 422);
                }
                if (bc.LocationId is > 0 && bc.LocationId.Value != line.LocationId)
                {
                    throw new BizException($"条码「{bc.Code}」不在指定库位「{line.LocationCode}」", 422, 422);
                }
                if (!string.IsNullOrEmpty(line.LotNo)
                    && !string.Equals(InventoryLotHelper.NormalizeLotNo(bc.LotNo), line.LotNo, StringComparison.Ordinal))
                {
                    throw new BizException($"条码「{bc.Code}」批号「{bc.LotNo}」与应拣批号「{line.LotNo}」不符", 422, 422);
                }
                if (string.Equals(bc.Kind, BarcodeKinds.Unit, StringComparison.OrdinalIgnoreCase)
                    && pickedBarcodes.Any(x => string.Equals(x.BarcodeCode, bc.Code, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new BizException($"单品条码「{bc.Code}」已在本行拣货扫描，请勿重复扫描", 422, 422);
                }

                pickedBarcodes.Add(new PickedBarcodeItemDto
                {
                    BarcodeId = bc.Id,
                    BarcodeCode = bc.Code,
                    Qty = request.Qty,
                    ScannedAt = _timeProvider.GetUtcNow().UtcDateTime
                });
            }

            // 4. 超拣拦截
            var remaining = line.PlanQty - line.PickedQty - line.ShortQty;
            if (request.Qty > remaining)
            {
                throw new BizException(
                    $"超出待拣数量：当前剩余待拣 {FormatQty(remaining)}，本次提交 {FormatQty(request.Qty)}，禁止超拣",
                    422,
                    422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            line.PickedQty += request.Qty;
            line.PickedBarcodesJson = pickedBarcodes.Count > 0
                ? JsonSerializer.Serialize(pickedBarcodes, AdminJsonOptions.Default)
                : line.PickedBarcodesJson;
            line.Status = line.PickedQty + line.ShortQty >= line.PlanQty
                ? PickListLineStatuses.Picked
                : PickListLineStatuses.Picking;
            line.UpdatedBy = userId;
            line.UpdatedAt = now;

            await db.Updateable(line)
                .UpdateColumns(x => new { x.PickedQty, x.PickedBarcodesJson, x.Status, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            await RecalculateHeaderProgressAsync(header, lines, userId, now, ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<PickListDetailDto> ReportShortageAsync(
        long id,
        ReportShortageRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LineId <= 0)
        {
            throw new BizException("必须指定拣货明细行 ID", 422, 422);
        }
        if (request.ShortQty <= 0m)
        {
            throw new BizException("缺货数量必须大于 0", 422, 422);
        }
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BizException("缺货原因不能为空", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.PickList, [id], ct);
            var header = await db.Queryable<WmsPickList>().Where(p => p.Id == id).FirstAsync(ct)
                ?? throw new BizException($"拣货单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(header.WarehouseId);

            if (header.Status is not (PickListStatuses.Released or PickListStatuses.Picking))
            {
                throw new BizException($"拣货单当前状态为「{header.Status}」，不允许登记缺货", 422, 422);
            }

            await dbLockManager.LockRowsAsync(db, PickingTables.PickListLine, [request.LineId], ct);
            var lines = await db.Queryable<WmsPickListLine>()
                .Where(l => l.PickListId == id)
                .OrderBy(l => l.PickSeq)
                .ToListAsync(ct);

            var line = lines.FirstOrDefault(l => l.Id == request.LineId)
                ?? throw new BizException($"拣货明细行 {request.LineId} 不存在", 404, 404);

            var remaining = line.PlanQty - line.PickedQty - line.ShortQty;
            if (request.ShortQty > remaining)
            {
                throw new BizException(
                    $"缺货数量 {FormatQty(request.ShortQty)} 超出当前未完成数量 {FormatQty(remaining)}",
                    422,
                    422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var reason = request.Reason.Trim();

            // 若预留由本拣货单新建，释放对应缺货部分的预留数量
            if (line.ReservationOwnedByPick && line.ReservationId is > 0)
            {
                var res = await db.Queryable<InvReservation>().Where(r => r.Id == line.ReservationId.Value).FirstAsync(ct);
                if (res is not null
                    && string.Equals(res.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                    && res.RemainingQty > 0m)
                {
                    var releaseQty = Math.Min(request.ShortQty, res.RemainingQty);
                    if (releaseQty > 0m)
                    {
                        await reservationService.ReleaseByIdAsync(
                            res.Id,
                            releaseQty,
                            $"拣货单 {header.PickNo} 缺货释放预留：{reason}",
                            ct);
                    }
                }
            }

            var shortage = new WmsPickShortage
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                PickListId = header.Id,
                PickListLineId = line.Id,
                MaterialId = line.MaterialId,
                WarehouseId = line.WarehouseId,
                LocationId = line.LocationId,
                ShortQty = request.ShortQty,
                Reason = reason,
                Status = PickShortageStatuses.Open,
                ReportedBy = userId,
                ReportedAt = now
            };

            if (request.CreateTask && taskService is not null)
            {
                var assigneeId = request.TaskAssigneeId is > 0
                    ? request.TaskAssigneeId.Value
                    : header.AssigneeUserId is > 0
                        ? header.AssigneeUserId.Value
                        : userId;

                if (assigneeId > 0)
                {
                    var task = await taskService.CreateAsync(new TaskCreateRequest
                    {
                        Type = "pick_shortage",
                        Title = $"拣货缺货待补处理：{header.PickNo}",
                        Content = $"库位 {line.LocationCode} 缺货 {FormatQty(request.ShortQty)}，原因：{reason}",
                        LinkPage = PickingTables.PickList,
                        LinkId = header.Id,
                        AssigneeType = TaskAssigneeTypes.User,
                        AssigneeId = assigneeId,
                        SourceType = PickingTables.PickShortage,
                        SourceId = shortage.Id
                    }, ct);
                    shortage.TaskId = task.Id;
                }
            }

            await db.Insertable(shortage).ExecuteCommandAsync(ct);

            line.ShortQty += request.ShortQty;
            line.Status = line.PickedQty + line.ShortQty >= line.PlanQty
                ? PickListLineStatuses.Picked
                : PickListLineStatuses.Picking;
            line.UpdatedBy = userId;
            line.UpdatedAt = now;

            await db.Updateable(line)
                .UpdateColumns(x => new { x.ShortQty, x.Status, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            await RecalculateHeaderProgressAsync(header, lines, userId, now, ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<PickListDetailDto> PackAsync(
        long id,
        PackPickListRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.BoxCount <= 0)
        {
            throw new BizException("打包箱数必须大于 0", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.PickList, [id], ct);
            var header = await db.Queryable<WmsPickList>().Where(p => p.Id == id).FirstAsync(ct)
                ?? throw new BizException($"拣货单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(header.WarehouseId);

            if (string.Equals(header.Status, PickListStatuses.Packed, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("拣货单已完成复核打包", 422, 422);
            }

            if (string.Equals(header.Status, PickListStatuses.Cancelled, StringComparison.OrdinalIgnoreCase)
                || string.Equals(header.Status, PickListStatuses.Draft, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"拣货单当前状态为「{header.Status}」，不允许复核打包", 422, 422);
            }

            var lines = await db.Queryable<WmsPickListLine>()
                .Where(l => l.PickListId == id)
                .OrderBy(l => l.PickSeq)
                .ToListAsync(ct);

            var allLinesDone = lines.All(l => l.PickedQty + l.ShortQty >= l.PlanQty);
            if (!string.Equals(header.Status, PickListStatuses.Picked, StringComparison.OrdinalIgnoreCase) && !allLinesDone)
            {
                throw new BizException("拣货单尚有未拣完的明细行，请完成拣货或登记缺货后再复核打包", 422, 422);
            }

            var totalPicked = lines.Sum(l => l.PickedQty);
            if (totalPicked <= 0m)
            {
                throw new BizException("已拣数量为 0，无法生成复核打包记录", 422, 422);
            }

            var linesById = lines.ToDictionary(l => l.Id);
            var matIds = lines.Select(l => l.MaterialId).Distinct().ToList();
            var matMap = matIds.Count > 0
                ? (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id)
                : [];

            List<PackedItemDto> packedItems;
            if (request.PackedItems is { Count: > 0 })
            {
                packedItems = [];
                var packedSumByLine = new Dictionary<long, decimal>();
                foreach (var item in request.PackedItems)
                {
                    if (item.Qty <= 0m)
                    {
                        throw new BizException("打包复核数量必须大于 0", 422, 422);
                    }
                    if (!linesById.TryGetValue(item.PickListLineId, out var targetLine))
                    {
                        throw new BizException($"打包明细行 {item.PickListLineId} 不属于当前拣货单", 422, 422);
                    }
                    if (item.MaterialId > 0 && item.MaterialId != targetLine.MaterialId)
                    {
                        throw new BizException("打包明细物料与拣货行不符", 422, 422);
                    }

                    var nextSum = packedSumByLine.GetValueOrDefault(targetLine.Id) + item.Qty;
                    if (nextSum > targetLine.PickedQty)
                    {
                        throw new BizException(
                            $"第 {targetLine.PickSeq} 行复核数量 {FormatQty(nextSum)} 超出已拣数量 {FormatQty(targetLine.PickedQty)}",
                            422,
                            422);
                    }
                    packedSumByLine[targetLine.Id] = nextSum;
                    matMap.TryGetValue(targetLine.MaterialId, out var mat);
                    packedItems.Add(new PackedItemDto
                    {
                        PickListLineId = targetLine.Id,
                        MaterialId = targetLine.MaterialId,
                        MaterialCode = item.MaterialCode ?? mat?.Code,
                        MaterialName = item.MaterialName ?? mat?.Name,
                        Qty = item.Qty
                    });
                }

                var totalReqPacked = packedItems.Sum(x => x.Qty);
                if (totalReqPacked != totalPicked)
                {
                    throw new BizException(
                        $"复核打包总量 {FormatQty(totalReqPacked)} 必须与已拣总量 {FormatQty(totalPicked)} 一致",
                        422,
                        422);
                }
            }
            else
            {
                packedItems = lines
                    .Where(l => l.PickedQty > 0m)
                    .Select(l =>
                    {
                        matMap.TryGetValue(l.MaterialId, out var mat);
                        return new PackedItemDto
                        {
                            PickListLineId = l.Id,
                            MaterialId = l.MaterialId,
                            MaterialCode = mat?.Code,
                            MaterialName = mat?.Name,
                            Qty = l.PickedQty
                        };
                    })
                    .ToList();
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var packageNo = string.IsNullOrWhiteSpace(request.PackageNo)
                ? await serialNumberGenerator.NextAsync(
                    tenantId,
                    PickingNumberRules.PackRecord,
                    (no, c) => db.Queryable<WmsPackRecord>().Where(p => p.PackageNo == no).AnyAsync(c),
                    PickingNumberRules.DefaultPackPattern,
                    ct)
                : request.PackageNo.Trim();

            var packRecord = new WmsPackRecord
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                PickListId = header.Id,
                PackageNo = packageNo,
                Carrier = string.IsNullOrWhiteSpace(request.Carrier) ? null : request.Carrier.Trim(),
                TrackingNo = string.IsNullOrWhiteSpace(request.TrackingNo) ? null : request.TrackingNo.Trim(),
                WeightKg = request.WeightKg,
                BoxCount = request.BoxCount,
                PackedItemsJson = JsonSerializer.Serialize(packedItems, AdminJsonOptions.Default),
                PackedBy = userId,
                PackedAt = now,
                Remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim()
            };

            await db.Insertable(packRecord).ExecuteCommandAsync(ct);

            header.Status = PickListStatuses.Packed;
            header.PickedAt ??= now;
            header.PackedAt = now;
            header.TotalPickedQty = totalPicked;
            header.TotalShortQty = lines.Sum(l => l.ShortQty);
            header.UpdatedBy = userId;
            header.UpdatedAt = now;

            await db.Updateable(header)
                .UpdateColumns(x => new
                {
                    x.Status,
                    x.PickedAt,
                    x.PackedAt,
                    x.TotalPickedQty,
                    x.TotalShortQty,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            await SyncWaveStatusFromPickListsAsync(header.WaveId, userId, now, ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<IReadOnlyList<PickShortageDto>> GetShortagesAsync(
        long? pickListId = null,
        CancellationToken ct = default)
    {
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        var rows = await db.Queryable<WmsPickShortage>()
            .WhereIF(hasWhScope, s => allowedWhIds.Contains(s.WarehouseId))
            .WhereIF(pickListId is > 0, s => s.PickListId == pickListId!.Value)
            .OrderByDescending(s => s.ReportedAt)
            .OrderByDescending(s => s.Id)
            .ToListAsync(ct);

        return await MapShortagesAsync(rows, ct);
    }

    private async Task<PickListDetailDto> CreateFromReservationIdsInternalAsync(
        IReadOnlyList<long> reservationIds,
        long? assigneeUserId,
        bool autoRelease,
        string? remark,
        CancellationToken ct)
    {
        var ids = reservationIds.Where(x => x > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            throw new BizException("必须指定有效的预留记录 ID", 422, 422);
        }

        var reservations = await db.Queryable<InvReservation>()
            .Where(r => ids.Contains(r.Id) && r.Status == InventoryReservationStatuses.Active)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        if (reservations.Count == 0)
        {
            throw new BizException("未找到有效的库存预留记录", 422, 422);
        }

        var whIds = reservations.Select(r => r.WarehouseId).Distinct().ToList();
        if (whIds.Count > 1)
        {
            throw new BizException("同一张拣货单仅支持单个仓库，请按仓库分别生成", 422, 422);
        }

        var warehouseId = whIds[0];
        EnsureWarehouseAccess(warehouseId);

        var allocatedByRes = await LoadAllocatedQtyByReservationAsync(ids, ct);
        var drafts = new List<PendingLineDraft>();

        foreach (var res in reservations)
        {
            var unallocated = Math.Max(0m, res.RemainingQty - allocatedByRes.GetValueOrDefault(res.Id, 0m));
            if (unallocated <= 0m) continue;

            drafts.Add(new PendingLineDraft
            {
                SourcePage = res.SourcePage,
                SourceId = res.SourceId,
                SourceLineId = res.SourceLineId,
                SourceNo = res.SourceNo,
                MaterialId = res.MaterialId,
                WarehouseId = res.WarehouseId,
                LocationId = res.LocationId,
                LotNo = InventoryLotHelper.NormalizeLotNo(res.LotNo),
                PlanQty = unallocated,
                ReservationId = res.Id,
                ReservationOwnedByPick = false,
                NeedsNewReservation = false
            });
        }

        if (drafts.Count == 0)
        {
            throw new BizException("所选预留记录均已分配至拣货单或可用余额为 0", 422, 422);
        }

        var firstSrc = reservations[0];
        var distinctSourceNos = reservations.Select(r => r.SourceNo).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();

        return await PersistPickListDraftsAsync(
            waveId: null,
            warehouseId: warehouseId,
            sourcePage: "inv_reservation",
            sourceId: reservations.Count == 1 ? firstSrc.SourceId : null,
            sourceNo: distinctSourceNos.Count == 1 ? distinctSourceNos[0] : string.Join(",", distinctSourceNos.Take(3)),
            drafts,
            assigneeUserId,
            autoRelease,
            remark,
            ct);
    }

    private async Task<PickListDetailDto> CreateFromSourcesInternalAsync(
        long? waveId,
        long? explicitWarehouseId,
        IReadOnlyList<(string SourcePage, long SourceId)> sources,
        long? assigneeUserId,
        bool autoRelease,
        string? remark,
        CancellationToken ct)
    {
        if (sources.Count == 0)
        {
            throw new BizException("必须至少指定一张来源单据", 422, 422);
        }

        var sourceCandidates = new List<SourceLineCandidate>();
        long? resolvedWhId = explicitWarehouseId is > 0 ? explicitWarehouseId : null;
        var sourceNos = new List<string>();

        foreach (var (rawPage, sourceId) in sources)
        {
            var srcPage = rawPage.Trim().ToLowerInvariant();
            if (srcPage == SalesDocTypes.Order)
            {
                var header = await db.Queryable<WmsSalOrderHeader>()
                    .Where(h => h.Id == sourceId)
                    .FirstAsync(ct)
                    ?? throw new BizException($"销售订单 {sourceId} 不存在", 404, 404);

                if (header.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"销售订单 {header.DocNo} 未处于已审核状态，无法生成拣货单", 422, 422);
                }

                var lines = await db.Queryable<WmsSalOrderLine>()
                    .Where(l => l.HeaderId == header.Id)
                    .OrderBy(l => l.Sort)
                    .ToListAsync(ct);

                var orderAlreadyPlanned = await LoadAlreadyPlannedQtyBySourceLinesAsync(
                    SalesDocTypes.Order,
                    header.Id,
                    lines.Select(l => l.Id).ToList(),
                    ct);

                foreach (var line in lines)
                {
                    var whId = line.WarehouseId ?? header.WarehouseId ?? 0;
                    if (whId <= 0)
                    {
                        throw new BizException($"销售订单 {header.DocNo} 第 {line.Sort} 行未指定仓库", 422, 422);
                    }
                    resolvedWhId ??= whId;
                    if (resolvedWhId.Value != whId)
                    {
                        throw new BizException("同一拣货单不允许跨仓库合并，请按仓库分开生单", 422, 422);
                    }

                    var unshipped = Math.Max(0m, line.Qty - line.ExecutedQty);
                    var planned = orderAlreadyPlanned.GetValueOrDefault(line.Id, 0m);
                    var need = Math.Max(0m, unshipped - planned);
                    if (need <= 0m) continue;

                    sourceCandidates.Add(new SourceLineCandidate(
                        SalesDocTypes.Order,
                        header.Id,
                        header.DocNo,
                        line.Id,
                        line.MaterialId,
                        line.UomId,
                        whId,
                        line.LocationId,
                        line.LotNo,
                        need));
                }

                sourceNos.Add(header.DocNo);
            }
            else if (srcPage == SalesDocTypes.Delivery)
            {
                var header = await db.Queryable<WmsSalDeliveryHeader>()
                    .Where(h => h.Id == sourceId)
                    .FirstAsync(ct)
                    ?? throw new BizException($"销售发货单 {sourceId} 不存在", 404, 404);

                if (header.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"销售发货单 {header.DocNo} 未处于已审核状态，无法生成拣货单", 422, 422);
                }

                var lines = await db.Queryable<WmsSalDeliveryLine>()
                    .Where(l => l.HeaderId == header.Id)
                    .OrderBy(l => l.Sort)
                    .ToListAsync(ct);

                var dlvAlreadyPlanned = await LoadAlreadyPlannedQtyBySourceLinesAsync(
                    SalesDocTypes.Delivery,
                    header.Id,
                    lines.Select(l => l.Id).ToList(),
                    ct);

                foreach (var line in lines)
                {
                    var whId = line.WarehouseId ?? header.WarehouseId ?? 0;
                    if (whId <= 0)
                    {
                        throw new BizException($"销售发货单 {header.DocNo} 第 {line.Sort} 行未指定仓库", 422, 422);
                    }
                    resolvedWhId ??= whId;
                    if (resolvedWhId.Value != whId)
                    {
                        throw new BizException("同一拣货单不允许跨仓库合并，请按仓库分开生单", 422, 422);
                    }

                    var planned = dlvAlreadyPlanned.GetValueOrDefault(line.Id, 0m);
                    var need = Math.Max(0m, line.Qty - planned);
                    if (need <= 0m) continue;

                    sourceCandidates.Add(new SourceLineCandidate(
                        SalesDocTypes.Delivery,
                        header.Id,
                        header.DocNo,
                        line.Id,
                        line.MaterialId,
                        line.UomId,
                        whId,
                        line.LocationId,
                        line.LotNo,
                        need));
                }

                sourceNos.Add(header.DocNo);
            }
            else
            {
                throw new BizException($"不支持从单据类型 '{rawPage}' 生成拣货单", 422, 422);
            }
        }

        if (resolvedWhId is not > 0 || sourceCandidates.Count == 0)
        {
            throw new BizException("来源单据没有可分配的待拣货数量", 422, 422);
        }

        var warehouseId = resolvedWhId.Value;
        EnsureWarehouseAccess(warehouseId);

        var (tenantId, _) = ResolveActor();
        var enableReservation = await reservationService.IsReservationEnabledAsync(tenantId, warehouseId, ct);

        var matIds = sourceCandidates.Select(c => c.MaterialId).Distinct().ToList();
        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var fallbackLoc = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouseId && l.Status == MasterDataStatus.Enabled)
            .OrderByDescending(l => l.IsDefault)
            .OrderBy(l => l.Code)
            .FirstAsync(ct);

        var drafts = new List<PendingLineDraft>();
        // 同一事务内跟踪本单尚未落库的 FIFO 消耗，防止多条订单行争抢同一条可用候选
        var pendingConsumedByDim = new Dictionary<(long MaterialId, long WarehouseId, long LocationId, string LotNo), decimal>();

        foreach (var cand in sourceCandidates)
        {
            if (!matMap.TryGetValue(cand.MaterialId, out var mat))
            {
                throw new BizException($"物料 {cand.MaterialId} 不存在", 404, 404);
            }

            var stockQty = cand.UomId is > 0 && cand.UomId.Value != mat.StockUomId
                ? await uomConversionService.ConvertQtyAsync(mat.Id, cand.UomId.Value, mat.StockUomId, cand.NeededQty, ct)
                : cand.NeededQty;

            var need = stockQty;

            // 1. 优先复用来源单据已有的有效库存预留（如销售订单审核时已创建的预留）
            var existingRes = await db.Queryable<InvReservation>()
                .Where(r => r.SourcePage == cand.SourcePage
                         && r.SourceId == cand.SourceId
                         && r.Status == InventoryReservationStatuses.Active
                         && r.MaterialId == cand.MaterialId
                         && r.WarehouseId == cand.WarehouseId)
                .WhereIF(cand.SourceLineId > 0, r => r.SourceLineId == cand.SourceLineId)
                .OrderBy(r => r.ReservedAt)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            if (existingRes.Count > 0)
            {
                var resIds = existingRes.Select(r => r.Id).ToList();
                var alreadyAllocated = await LoadAllocatedQtyByReservationAsync(resIds, ct);

                foreach (var res in existingRes)
                {
                    if (need <= 0m) break;
                    var alloc = alreadyAllocated.GetValueOrDefault(res.Id, 0m);
                    var availRes = Math.Max(0m, res.RemainingQty - alloc);
                    if (availRes <= 0m) continue;

                    var take = Math.Min(need, availRes);
                    drafts.Add(new PendingLineDraft
                    {
                        SourcePage = cand.SourcePage,
                        SourceId = cand.SourceId,
                        SourceLineId = cand.SourceLineId,
                        SourceNo = cand.SourceNo,
                        MaterialId = cand.MaterialId,
                        UomId = mat.StockUomId,
                        WarehouseId = res.WarehouseId,
                        LocationId = res.LocationId,
                        LotNo = InventoryLotHelper.NormalizeLotNo(res.LotNo),
                        PlanQty = take,
                        ReservationId = res.Id,
                        ReservationOwnedByPick = false,
                        NeedsNewReservation = false
                    });
                    need -= take;
                }
            }

            if (need <= 0m)
            {
                continue;
            }

            // 2. 无现成预留（或不足），调用 IFifoService 按 FIFO/FEFO 推荐批次库位
            var recommend = await fifoService.RecommendAsync(
                new FifoRecommendQuery
                {
                    MaterialId = cand.MaterialId,
                    WarehouseId = cand.WarehouseId,
                    LocationId = cand.LocationId,
                    LotNo = cand.LotNo,
                    RequiredQty = null,
                    IncludeBarcodes = false
                },
                ct);

            foreach (var fc in recommend.Candidates)
            {
                if (need <= 0m) break;
                var dimKey = (fc.MaterialId, fc.WarehouseId, fc.LocationId, InventoryLotHelper.NormalizeLotNo(fc.LotNo));
                var alreadyUsed = pendingConsumedByDim.GetValueOrDefault(dimKey, 0m);
                var usable = Math.Max(0m, fc.Available - alreadyUsed);
                if (usable <= 0m) continue;

                var take = Math.Min(need, usable);
                pendingConsumedByDim[dimKey] = alreadyUsed + take;

                drafts.Add(new PendingLineDraft
                {
                    SourcePage = cand.SourcePage,
                    SourceId = cand.SourceId,
                    SourceLineId = cand.SourceLineId,
                    SourceNo = cand.SourceNo,
                    MaterialId = fc.MaterialId,
                    UomId = mat.StockUomId,
                    WarehouseId = fc.WarehouseId,
                    LocationId = fc.LocationId,
                    LocationCode = fc.LocationCode,
                    LotNo = InventoryLotHelper.NormalizeLotNo(fc.LotNo),
                    ExpireDate = fc.ExpireDate,
                    PlanQty = take,
                    ReservationOwnedByPick = enableReservation,
                    NeedsNewReservation = enableReservation
                });
                need -= take;
            }

            if (need > 0m)
            {
                if (enableReservation)
                {
                    throw new BizException(
                        $"物料「{mat.Code} - {mat.Name}」可用库存不足，尚缺 {FormatQty(need)}，无法生成拣货单并预留",
                        422,
                        422);
                }

                // 未启用预留（一期直入直出兼容路径）：允许按来源指定库位或默认库位生成待拣行
                var targetLocId = cand.LocationId ?? fallbackLoc?.Id ?? 0;
                if (targetLocId <= 0)
                {
                    throw new BizException($"仓库 {cand.WarehouseId} 缺少可用库位，无法生成拣货单", 422, 422);
                }

                drafts.Add(new PendingLineDraft
                {
                    SourcePage = cand.SourcePage,
                    SourceId = cand.SourceId,
                    SourceLineId = cand.SourceLineId,
                    SourceNo = cand.SourceNo,
                    MaterialId = cand.MaterialId,
                    UomId = mat.StockUomId,
                    WarehouseId = cand.WarehouseId,
                    LocationId = targetLocId,
                    LotNo = InventoryLotHelper.NormalizeLotNo(cand.LotNo),
                    PlanQty = need,
                    ReservationOwnedByPick = false,
                    NeedsNewReservation = false
                });
            }
        }

        if (drafts.Count == 0)
        {
            throw new BizException("没有需要生成的拣货明细行", 422, 422);
        }

        var distinctPages = sources.Select(s => s.SourcePage.Trim().ToLowerInvariant()).Distinct().ToList();
        var headerSourcePage = waveId is > 0 && sources.Count > 1
            ? PickingTables.Wave
            : distinctPages[0];
        var headerSourceId = waveId is > 0 && sources.Count > 1
            ? waveId
            : sources[0].SourceId;
        var headerSourceNo = string.Join(",", sourceNos.Distinct().Take(3));
        if (headerSourceNo.Length > 64) headerSourceNo = headerSourceNo[..64];

        return await PersistPickListDraftsAsync(
            waveId,
            warehouseId,
            headerSourcePage,
            headerSourceId,
            headerSourceNo,
            drafts,
            assigneeUserId,
            autoRelease,
            remark,
            ct);
    }

    private async Task<PickListDetailDto> PersistPickListDraftsAsync(
        long? waveId,
        long warehouseId,
        string? sourcePage,
        long? sourceId,
        string? sourceNo,
        List<PendingLineDraft> drafts,
        long? assigneeUserId,
        bool autoRelease,
        string? remark,
        CancellationToken ct)
    {
        var (tenantId, userId) = ResolveActor();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // 补齐 LocationCode 与 ExpireDate
        var locIds = drafts.Select(d => d.LocationId).Distinct().ToList();
        var locMap = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var matIds = drafts.Select(d => d.MaterialId).Distinct().ToList();
        var missingExpDrafts = drafts.Where(d => !d.ExpireDate.HasValue).ToList();
        if (missingExpDrafts.Count > 0)
        {
            var balances = await db.Queryable<InvBalance>()
                .Where(b => b.WarehouseId == warehouseId && matIds.Contains(b.MaterialId))
                .ToListAsync(ct);
            var expByDim = balances
                .Where(b => b.ExpireDate.HasValue)
                .ToDictionary(
                    b => (b.MaterialId, b.WarehouseId, b.LocationId, InventoryLotHelper.NormalizeLotNo(b.LotNo)),
                    b => b.ExpireDate);

            foreach (var d in missingExpDrafts)
            {
                if (expByDim.TryGetValue((d.MaterialId, d.WarehouseId, d.LocationId, d.LotNo), out var exp))
                {
                    d.ExpireDate = exp;
                }
            }
        }

        foreach (var d in drafts)
        {
            if (string.IsNullOrWhiteSpace(d.LocationCode) && locMap.TryGetValue(d.LocationId, out var loc))
            {
                d.LocationCode = loc.Code;
            }
        }

        // 严格按动线库位编码升序 -> 效期升序(FEFO) -> 批号升序 -> 物料 ID 排序并赋 PickSeq
        var sortedDrafts = drafts
            .OrderBy(d => d.LocationCode, StringComparer.Ordinal)
            .ThenBy(d => d.ExpireDate ?? DateTime.MaxValue)
            .ThenBy(d => d.LotNo, StringComparer.Ordinal)
            .ThenBy(d => d.MaterialId)
            .ToList();

        var pickNo = await serialNumberGenerator.NextAsync(
            tenantId,
            PickingNumberRules.PickList,
            (no, c) => db.Queryable<WmsPickList>().Where(p => p.PickNo == no).AnyAsync(c),
            PickingNumberRules.DefaultPickPattern,
            ct);

        var pickListId = SnowFlakeSingle.Instance.NextId();
        var lineEntities = new List<WmsPickListLine>(sortedDrafts.Count);
        var reserveRequests = new List<(int LineIndex, ReserveStockRequest Req)>();

        for (var i = 0; i < sortedDrafts.Count; i++)
        {
            var d = sortedDrafts[i];
            var lineId = SnowFlakeSingle.Instance.NextId();

            var line = new WmsPickListLine
            {
                Id = lineId,
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                PickListId = pickListId,
                SourcePage = d.SourcePage,
                SourceId = d.SourceId,
                SourceLineId = d.SourceLineId,
                SourceNo = d.SourceNo,
                MaterialId = d.MaterialId,
                UomId = d.UomId,
                WarehouseId = d.WarehouseId,
                LocationId = d.LocationId,
                LocationCode = d.LocationCode,
                LotNo = d.LotNo,
                ExpireDate = d.ExpireDate,
                PlanQty = d.PlanQty,
                PickedQty = 0m,
                ShortQty = 0m,
                ReservationId = d.ReservationId,
                ReservationOwnedByPick = d.ReservationOwnedByPick,
                PickSeq = i + 1,
                Status = PickListLineStatuses.Pending
            };

            lineEntities.Add(line);

            if (d.NeedsNewReservation)
            {
                reserveRequests.Add((i, new ReserveStockRequest
                {
                    MaterialId = d.MaterialId,
                    WarehouseId = d.WarehouseId,
                    LocationId = d.LocationId,
                    LotNo = d.LotNo,
                    Qty = d.PlanQty,
                    SourcePage = PickingTables.PickList,
                    SourceId = pickListId,
                    SourceLineId = lineId,
                    SourceNo = pickNo,
                    Remark = $"拣货单 {pickNo} 分配预留"
                }));
            }
        }

        if (reserveRequests.Count > 0)
        {
            var createdRes = await reservationService.ReserveBatchAsync(
                reserveRequests.Select(x => x.Req).ToList(),
                ct);
            for (var j = 0; j < reserveRequests.Count; j++)
            {
                lineEntities[reserveRequests[j].LineIndex].ReservationId = createdRes[j].Id;
            }
        }

        var wh = await db.Queryable<MdWarehouse>().Where(w => w.Id == warehouseId).FirstAsync(ct);

        var header = new WmsPickList
        {
            Id = pickListId,
            TenantId = tenantId,
            OrgId = wh?.OrgId ?? 0,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            PickNo = pickNo,
            WaveId = waveId,
            WarehouseId = warehouseId,
            SourcePage = sourcePage,
            SourceId = sourceId,
            SourceNo = sourceNo,
            Status = autoRelease ? PickListStatuses.Released : PickListStatuses.Draft,
            AssigneeUserId = assigneeUserId,
            TotalPlanQty = lineEntities.Sum(l => l.PlanQty),
            TotalPickedQty = 0m,
            TotalShortQty = 0m,
            ReleasedAt = autoRelease ? now : null,
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim()
        };

        await db.Insertable(header).ExecuteCommandAsync(ct);
        foreach (var chunk in lineEntities.Chunk(50))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        return await BuildDetailDtoAsync(header, ct);
    }

    private async Task RecalculateHeaderProgressAsync(
        WmsPickList header,
        List<WmsPickListLine> lines,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        header.TotalPickedQty = lines.Sum(l => l.PickedQty);
        header.TotalShortQty = lines.Sum(l => l.ShortQty);

        var allDone = lines.Count > 0 && lines.All(l => l.PickedQty + l.ShortQty >= l.PlanQty);
        if (allDone)
        {
            header.Status = PickListStatuses.Picked;
            header.PickedAt ??= now;
        }
        else if (header.TotalPickedQty > 0m || header.TotalShortQty > 0m)
        {
            header.Status = PickListStatuses.Picking;
        }

        header.UpdatedBy = userId;
        header.UpdatedAt = now;

        await db.Updateable(header)
            .UpdateColumns(x => new { x.Status, x.TotalPickedQty, x.TotalShortQty, x.PickedAt, x.UpdatedBy, x.UpdatedAt })
            .ExecuteCommandAsync(ct);

        await SyncWaveStatusFromPickListsAsync(header.WaveId, userId, now, ct);
    }

    private async Task SyncWaveStatusFromPickListsAsync(
        long? waveId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (waveId is not > 0) return;

        var wave = await db.Queryable<WmsWave>().Where(w => w.Id == waveId.Value).FirstAsync(ct);
        if (wave is null || string.Equals(wave.Status, WaveStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var wavePicks = await db.Queryable<WmsPickList>()
            .Where(p => p.WaveId == waveId.Value)
            .ToListAsync(ct);

        var activePicks = wavePicks
            .Where(p => !string.Equals(p.Status, PickListStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (activePicks.Count == 0)
        {
            return;
        }

        var nextStatus = wave.Status;
        DateTime? completedAt = wave.CompletedAt;

        if (activePicks.All(p => string.Equals(p.Status, PickListStatuses.Packed, StringComparison.OrdinalIgnoreCase)))
        {
            nextStatus = WaveStatuses.Completed;
            completedAt ??= now;
        }
        else if (activePicks.Any(p => p.Status is PickListStatuses.Picking or PickListStatuses.Picked or PickListStatuses.Packed))
        {
            nextStatus = WaveStatuses.Picking;
        }

        if (!string.Equals(nextStatus, wave.Status, StringComparison.Ordinal) || completedAt != wave.CompletedAt)
        {
            wave.Status = nextStatus;
            wave.CompletedAt = completedAt;
            wave.UpdatedBy = userId;
            wave.UpdatedAt = now;
            await db.Updateable(wave)
                .UpdateColumns(x => new { x.Status, x.CompletedAt, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task<Dictionary<long, decimal>> LoadAllocatedQtyByReservationAsync(
        IReadOnlyList<long> reservationIds,
        CancellationToken ct)
    {
        if (reservationIds.Count == 0) return [];

        var activePickLines = await db.Queryable<WmsPickListLine>()
            .Where(l => l.ReservationId != null
                     && reservationIds.Contains(l.ReservationId.Value)
                     && l.Status != PickListLineStatuses.Cancelled)
            .ToListAsync(ct);

        return activePickLines
            .GroupBy(l => l.ReservationId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => Math.Max(0m, x.PlanQty - x.ShortQty)));
    }

    private async Task<Dictionary<long, decimal>> LoadAlreadyPlannedQtyBySourceLinesAsync(
        string sourcePage,
        long sourceId,
        IReadOnlyList<long> sourceLineIds,
        CancellationToken ct)
    {
        if (sourceLineIds.Count == 0) return [];

        var existingLines = await db.Queryable<WmsPickListLine>()
            .Where(l => l.SourcePage == sourcePage
                     && l.SourceId == sourceId
                     && l.SourceLineId != null
                     && sourceLineIds.Contains(l.SourceLineId.Value)
                     && l.Status != PickListLineStatuses.Cancelled)
            .ToListAsync(ct);

        return existingLines
            .GroupBy(l => l.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => Math.Max(0m, x.PlanQty - x.ShortQty)));
    }

    private async Task<IReadOnlyList<PickListSummaryDto>> MapPickListSummariesAsync(
        IReadOnlyList<WmsPickList> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var waveIds = rows.Where(r => r.WaveId is > 0).Select(r => r.WaveId!.Value).Distinct().ToList();
        var userIds = rows.Where(r => r.AssigneeUserId is > 0).Select(r => r.AssigneeUserId!.Value).Distinct().ToList();
        var pickIds = rows.Select(r => r.Id).ToList();

        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id);
        var waveNoMap = waveIds.Count > 0
            ? (await db.Queryable<WmsWave>().Where(w => waveIds.Contains(w.Id)).Select(w => new { w.Id, w.WaveNo }).ToListAsync(ct))
                .ToDictionary(w => w.Id, w => w.WaveNo)
            : [];
        var userNames = await LoadUserNamesAsync(userIds, ct);

        var lineCounts = (await db.Queryable<WmsPickListLine>()
                .Where(l => pickIds.Contains(l.PickListId))
                .Select(l => new { l.PickListId })
                .ToListAsync(ct))
            .GroupBy(l => l.PickListId)
            .ToDictionary(g => g.Key, g => g.Count());

        return rows.Select(r =>
        {
            whMap.TryGetValue(r.WarehouseId, out var wh);
            return new PickListSummaryDto
            {
                Id = r.Id,
                PickNo = r.PickNo,
                WaveId = r.WaveId,
                WaveNo = r.WaveId.HasValue && waveNoMap.TryGetValue(r.WaveId.Value, out var wn) ? wn : null,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                SourcePage = r.SourcePage,
                SourceId = r.SourceId,
                SourceNo = r.SourceNo,
                Status = r.Status,
                AssigneeUserId = r.AssigneeUserId,
                AssigneeUserName = r.AssigneeUserId.HasValue && userNames.TryGetValue(r.AssigneeUserId.Value, out var un) ? un : null,
                TotalPlanQty = r.TotalPlanQty,
                TotalPickedQty = r.TotalPickedQty,
                TotalShortQty = r.TotalShortQty,
                LineCount = lineCounts.GetValueOrDefault(r.Id, 0),
                ReleasedAt = r.ReleasedAt,
                PickedAt = r.PickedAt,
                PackedAt = r.PackedAt,
                CancelledAt = r.CancelledAt,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt
            };
        }).ToList();
    }

    private async Task<PickListDetailDto> BuildDetailDtoAsync(WmsPickList header, CancellationToken ct)
    {
        var summary = (await MapPickListSummariesAsync([header], ct))[0];

        var lines = await db.Queryable<WmsPickListLine>()
            .Where(l => l.PickListId == header.Id)
            .OrderBy(l => l.PickSeq)
            .ToListAsync(ct);

        var shortages = await db.Queryable<WmsPickShortage>()
            .Where(s => s.PickListId == header.Id)
            .OrderByDescending(s => s.ReportedAt)
            .ToListAsync(ct);

        var packRecords = await db.Queryable<WmsPackRecord>()
            .Where(p => p.PickListId == header.Id)
            .OrderByDescending(p => p.PackedAt)
            .ToListAsync(ct);

        var matIds = lines.Select(l => l.MaterialId).Distinct().ToList();
        var uomIds = lines.Where(l => l.UomId is > 0).Select(l => l.UomId!.Value).Distinct().ToList();
        var locIds = lines.Select(l => l.LocationId).Distinct().ToList();
        var whIds = lines.Select(l => l.WarehouseId).Distinct().ToList();
        var packUserIds = packRecords.Select(p => p.PackedBy).Where(x => x > 0).Distinct().ToList();

        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id)
            : [];
        foreach (var m in matMap.Values)
        {
            if (m.StockUomId > 0 && !uomIds.Contains(m.StockUomId))
            {
                uomIds.Add(m.StockUomId);
            }
        }
        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id)
            : [];
        var locMap = locIds.Count > 0
            ? (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id)
            : [];
        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id)
            : [];
        var packUserNames = await LoadUserNamesAsync(packUserIds, ct);

        var lineDtos = lines.Select(l =>
        {
            matMap.TryGetValue(l.MaterialId, out var mat);
            var effUomId = l.UomId ?? mat?.StockUomId;
            MdUom? uom = effUomId.HasValue && uomMap.TryGetValue(effUomId.Value, out var u) ? u : null;
            locMap.TryGetValue(l.LocationId, out var loc);
            whMap.TryGetValue(l.WarehouseId, out var wh);

            return new PickListLineDto
            {
                Id = l.Id,
                PickListId = l.PickListId,
                PickSeq = l.PickSeq,
                SourcePage = l.SourcePage,
                SourceId = l.SourceId,
                SourceLineId = l.SourceLineId,
                SourceNo = l.SourceNo,
                MaterialId = l.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                ControlType = mat?.ControlType ?? MaterialControlTypes.Item,
                UomId = effUomId,
                UomName = uom?.Name,
                WarehouseId = l.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = l.LocationId,
                LocationCode = !string.IsNullOrWhiteSpace(l.LocationCode) ? l.LocationCode : loc?.Code ?? string.Empty,
                LocationName = loc?.Name ?? string.Empty,
                LotNo = l.LotNo,
                ExpireDate = l.ExpireDate,
                PlanQty = l.PlanQty,
                PickedQty = l.PickedQty,
                ShortQty = l.ShortQty,
                RemainingQty = Math.Max(0m, l.PlanQty - l.PickedQty - l.ShortQty),
                ReservationId = l.ReservationId,
                ReservationOwnedByPick = l.ReservationOwnedByPick,
                Status = l.Status,
                PickedBarcodes = DeserializePickedBarcodes(l.PickedBarcodesJson)
            };
        }).ToList();

        var shortageDtos = await MapShortagesAsync(shortages, ct);
        var packDtos = packRecords.Select(p => new PackRecordDto
        {
            Id = p.Id,
            PickListId = p.PickListId,
            PackageNo = p.PackageNo,
            Carrier = p.Carrier,
            TrackingNo = p.TrackingNo,
            WeightKg = p.WeightKg,
            BoxCount = p.BoxCount,
            PackedItems = DeserializePackedItems(p.PackedItemsJson),
            PackedBy = p.PackedBy,
            PackedByName = packUserNames.TryGetValue(p.PackedBy, out var pn) ? pn : null,
            PackedAt = p.PackedAt,
            Remark = p.Remark
        }).ToList();

        return new PickListDetailDto
        {
            Id = summary.Id,
            PickNo = summary.PickNo,
            WaveId = summary.WaveId,
            WaveNo = summary.WaveNo,
            WarehouseId = summary.WarehouseId,
            WarehouseCode = summary.WarehouseCode,
            WarehouseName = summary.WarehouseName,
            SourcePage = summary.SourcePage,
            SourceId = summary.SourceId,
            SourceNo = summary.SourceNo,
            Status = summary.Status,
            AssigneeUserId = summary.AssigneeUserId,
            AssigneeUserName = summary.AssigneeUserName,
            TotalPlanQty = summary.TotalPlanQty,
            TotalPickedQty = summary.TotalPickedQty,
            TotalShortQty = summary.TotalShortQty,
            LineCount = lineDtos.Count,
            ReleasedAt = summary.ReleasedAt,
            PickedAt = summary.PickedAt,
            PackedAt = summary.PackedAt,
            CancelledAt = summary.CancelledAt,
            Remark = summary.Remark,
            CreatedAt = summary.CreatedAt,
            Lines = lineDtos,
            Shortages = shortageDtos,
            PackRecords = packDtos
        };
    }

    private async Task<IReadOnlyList<PickShortageDto>> MapShortagesAsync(
        IReadOnlyList<WmsPickShortage> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var pickIds = rows.Select(s => s.PickListId).Distinct().ToList();
        var matIds = rows.Select(s => s.MaterialId).Distinct().ToList();
        var whIds = rows.Select(s => s.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(s => s.LocationId).Distinct().ToList();
        var userIds = rows.Select(s => s.ReportedBy).Where(x => x > 0).Distinct().ToList();

        var pickNoMap = (await db.Queryable<WmsPickList>().Where(p => pickIds.Contains(p.Id)).Select(p => new { p.Id, p.PickNo }).ToListAsync(ct))
            .ToDictionary(p => p.Id, p => p.PickNo);
        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id);
        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id);
        var locMap = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id);
        var userNames = await LoadUserNamesAsync(userIds, ct);

        return rows.Select(s =>
        {
            matMap.TryGetValue(s.MaterialId, out var mat);
            whMap.TryGetValue(s.WarehouseId, out var wh);
            locMap.TryGetValue(s.LocationId, out var loc);
            return new PickShortageDto
            {
                Id = s.Id,
                PickListId = s.PickListId,
                PickNo = pickNoMap.TryGetValue(s.PickListId, out var pn) ? pn : null,
                PickListLineId = s.PickListLineId,
                MaterialId = s.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WarehouseId = s.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = s.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                ShortQty = s.ShortQty,
                Reason = s.Reason,
                Status = s.Status,
                TaskId = s.TaskId,
                ReportedBy = s.ReportedBy,
                ReportedByName = userNames.TryGetValue(s.ReportedBy, out var un) ? un : null,
                ReportedAt = s.ReportedAt
            };
        }).ToList();
    }

    private async Task<Dictionary<long, string>> LoadUserNamesAsync(IReadOnlyList<long> userIds, CancellationToken ct)
    {
        if (userIds.Count == 0 || !db.DbMaintenance.IsAnyTable("sys_user", false))
        {
            return [];
        }

        using (db.WithoutDataScopeFilter())
        {
            var users = await db.Queryable<SysUser>()
                .Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Account })
                .ToListAsync(ct);
            return users.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }
    }

    private static List<PickedBarcodeItemDto> DeserializePickedBarcodes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<PickedBarcodeItemDto>>(json, AdminJsonOptions.Default) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static List<PackedItemDto> DeserializePackedItems(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<PackedItemDto>>(json, AdminJsonOptions.Default) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private bool TryGetRestrictedWarehouses(out IReadOnlyList<long> allowedWarehouseIds)
    {
        if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses)
        {
            allowedWarehouseIds = dataScopeContext.Current.AllowedWarehouseIds;
            return true;
        }

        allowedWarehouseIds = [];
        return false;
    }

    private void EnsureWarehouseAccess(long warehouseId)
    {
        if (TryGetRestrictedWarehouses(out _) && !dataScopeContext!.Current.HasWarehouseAccess(warehouseId))
        {
            throw new BizException("当前用户无权操作所选仓库的拣货单", 403, 403);
        }
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);

    private static string FormatQty(decimal value)
        => value.ToString("0.######", CultureInfo.InvariantCulture);
}
