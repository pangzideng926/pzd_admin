using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Users.Entities;
using MiniExcelLibs;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存中心查询、手动加解锁、越序导出与正反向追溯服务实现（Spec §11.6 / §11.10）。
/// </summary>
public sealed partial class InventoryQueryService(
    ISqlSugarClient db,
    IInventoryPostingKernel postingKernel,
    ICurrentTenant currentTenant,
    IDataScopeContext? dataScopeContext = null) : IInventoryQueryService
{
    private const int MaxExportRows = 10_000;

    private static readonly IReadOnlyDictionary<string, string> DefaultChangeTypeNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [InventoryChangeTypes.PurchaseInbound] = "采购入库",
            [InventoryChangeTypes.TempReceiveInbound] = "暂收入库",
            [InventoryChangeTypes.InspectInbound] = "检验入库",
            [InventoryChangeTypes.PurchaseReturnOutbound] = "采购退货出库",
            [InventoryChangeTypes.SalesOutbound] = "销售出库",
            [InventoryChangeTypes.SalesReturnInbound] = "销售退货入库",
            [InventoryChangeTypes.OtherInbound] = "其他入库",
            [InventoryChangeTypes.OtherOutbound] = "其他出库",
            [InventoryChangeTypes.ScrapOutbound] = "报废出库",
            [InventoryChangeTypes.ScrapTransferIn] = "报废转入",
            [InventoryChangeTypes.MoveOut] = "移库移出",
            [InventoryChangeTypes.MoveIn] = "移库移入",
            [InventoryChangeTypes.TransferOut] = "调拨出库",
            [InventoryChangeTypes.TransferIn] = "调拨入库",
            [InventoryChangeTypes.StocktakeGain] = "盘盈",
            [InventoryChangeTypes.StocktakeLoss] = "盘亏",
            [InventoryChangeTypes.OpeningInbound] = "期初入库"
        };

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
            throw new BizException("当前用户无权操作所选仓库的库存", 403, 403);
        }
    }

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex SafeTableNameRegex();

    public async Task<PagedResult<InvBalanceDto>> GetBalancesAsync(
        InventoryBalancePageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var lotNoFilter = string.IsNullOrWhiteSpace(query.LotNo) ? null : query.LotNo.Trim();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        List<long>? keywordWhIds = null;
        List<long>? keywordLocIds = null;

        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);

            keywordWhIds = await db.Queryable<MdWarehouse>()
                .Where(w => w.Code.Contains(keyword) || w.Name.Contains(keyword))
                .Select(w => w.Id)
                .ToListAsync(ct);

            keywordLocIds = await db.Queryable<MdLocation>()
                .Where(l => l.Code.Contains(keyword) || l.Name.Contains(keyword))
                .Select(l => l.Id)
                .ToListAsync(ct);
        }

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var sugarQuery = db.Queryable<InvBalance>()
            .WhereIF(hasWhScope, b => allowedWhIds.Contains(b.WarehouseId))
            .WhereIF(query.MaterialId.HasValue, b => b.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.WarehouseId.HasValue, b => b.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue, b => b.LocationId == query.LocationId!.Value)
            .WhereIF(lotNoFilter is not null, b => b.LotNo.Contains(lotNoFilter!))
            .WhereIF(query.NeedsCheckOnly, b => b.NeedsCheck)
            .WhereIF(!string.IsNullOrEmpty(keyword), b =>
                b.LotNo.Contains(keyword!)
                || (keywordMatIds != null && keywordMatIds.Contains(b.MaterialId))
                || (keywordWhIds != null && keywordWhIds.Contains(b.WarehouseId))
                || (keywordLocIds != null && keywordLocIds.Contains(b.LocationId)))
            .OrderByDescending(b => b.NeedsCheck)
            .OrderByDescending(b => b.UpdatedAt)
            .OrderBy(b => b.Id);

        if (query.BelowSafetyOnly)
        {
            var allRows = await sugarQuery.ToListAsync(ct);
            var mappedAll = await MapBalancesAsync(allRows, ct);
            var filtered = mappedAll.Where(x => x.IsBelowSafety).ToList();
            var skip = (query.Page - 1) * query.PageSize;
            var paged = filtered.Skip(skip).Take(query.PageSize).ToList();
            return new PagedResult<InvBalanceDto>
            {
                Items = paged,
                Total = filtered.Count,
                Page = query.Page,
                PageSize = query.PageSize
            };
        }

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapBalancesAsync(items, ct);

        return new PagedResult<InvBalanceDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<InvBalanceDrilldownDto> GetBalanceDrilldownAsync(long balanceId, CancellationToken ct = default)
    {
        var balance = await db.Queryable<InvBalance>()
            .Where(b => b.Id == balanceId)
            .FirstAsync(ct)
            ?? throw new BizException($"现存量记录 {balanceId} 不存在", 404, 404);

        EnsureWarehouseAccess(balance.WarehouseId);

        var balanceDto = (await MapBalancesAsync([balance], ct))[0];

        var barcodes = db.DbMaintenance.IsAnyTable("bc_barcode", false)
            ? await db.Queryable<BcBarcode>()
                .Where(b => b.MaterialId == balance.MaterialId
                         && b.WarehouseId == balance.WarehouseId
                         && b.LocationId == balance.LocationId
                         && b.ValidStatus == BarcodeValidStatuses.Normal
                         && b.FlowStatus == BarcodeFlowStatuses.InStock)
                .OrderBy(b => b.InDate)
                .OrderBy(b => b.Id)
                .ToListAsync(ct)
            : [];

        var matchedBarcodes = string.Equals(balanceDto.ControlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
            ? barcodes.Where(b => string.Equals(InventoryLotHelper.NormalizeLotNo(b.LotNo), balance.LotNo, StringComparison.Ordinal)).ToList()
            : string.IsNullOrEmpty(balance.LotNo)
                ? barcodes
                : barcodes.Where(b => string.Equals(InventoryLotHelper.NormalizeLotNo(b.LotNo), balance.LotNo, StringComparison.Ordinal)).ToList();

        var barcodeDtos = await BarcodeServiceHelper.MapBarcodesAsync(db, matchedBarcodes, ct);

        var locks = await db.Queryable<InvLock>()
            .Where(l => l.MaterialId == balance.MaterialId
                     && l.WarehouseId == balance.WarehouseId
                     && l.LocationId == balance.LocationId
                     && l.LotNo == balance.LotNo)
            .OrderByDescending(l => l.LockedAt)
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        var lockDtos = await MapLocksAsync(locks, ct);

        IReadOnlyList<InvReservationDto> reservationDtos = [];
        if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
        {
            var resRows = await db.Queryable<InvReservation>()
                .Where(r => r.MaterialId == balance.MaterialId
                         && r.WarehouseId == balance.WarehouseId
                         && r.LocationId == balance.LocationId
                         && r.LotNo == balance.LotNo)
                .OrderByDescending(r => r.ReservedAt)
                .OrderByDescending(r => r.Id)
                .ToListAsync(ct);

            if (resRows.Count > 0)
            {
                var mat = await db.Queryable<MdMaterial>().Where(m => m.Id == balance.MaterialId).FirstAsync(ct);
                var wh = await db.Queryable<MdWarehouse>().Where(w => w.Id == balance.WarehouseId).FirstAsync(ct);
                var loc = await db.Queryable<MdLocation>().Where(l => l.Id == balance.LocationId).FirstAsync(ct);
                var resUserIds = resRows.Select(r => r.ReservedBy)
                    .Concat(resRows.Where(r => r.ReleasedBy.HasValue).Select(r => r.ReleasedBy!.Value))
                    .Where(id => id > 0)
                    .Distinct()
                    .ToList();
                var resUserNames = await LoadUserNamesAsync(resUserIds, ct);

                reservationDtos = resRows.Select(r =>
                {
                    resUserNames.TryGetValue(r.ReservedBy, out var resBy);
                    string? relBy = null;
                    if (r.ReleasedBy.HasValue)
                    {
                        resUserNames.TryGetValue(r.ReleasedBy.Value, out relBy);
                    }
                    return new InvReservationDto
                    {
                        Id = r.Id,
                        MaterialId = r.MaterialId,
                        MaterialCode = mat?.Code ?? string.Empty,
                        MaterialName = mat?.Name ?? string.Empty,
                        WarehouseId = r.WarehouseId,
                        WarehouseName = wh?.Name ?? string.Empty,
                        LocationId = r.LocationId,
                        LocationCode = loc?.Code ?? string.Empty,
                        LotNo = r.LotNo,
                        ReservedQty = r.ReservedQty,
                        ConsumedQty = r.ConsumedQty,
                        ReleasedQty = r.ReleasedQty,
                        RemainingQty = r.RemainingQty,
                        Status = r.Status,
                        SourcePage = r.SourcePage,
                        SourceId = r.SourceId,
                        SourceLineId = r.SourceLineId,
                        SourceNo = r.SourceNo,
                        ExpiresAt = r.ExpiresAt,
                        ReservedByName = resBy,
                        ReservedAt = r.ReservedAt,
                        ReleasedByName = relBy,
                        ReleasedAt = r.ReleasedAt,
                        Remark = r.Remark
                    };
                }).ToList();
            }
        }

        return new InvBalanceDrilldownDto
        {
            Balance = balanceDto,
            Barcodes = barcodeDtos,
            Locks = lockDtos,
            Reservations = reservationDtos
        };
    }

    public async Task<PagedResult<InvLedgerDto>> GetLedgerAsync(
        InventoryLedgerPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var lotNo = string.IsNullOrWhiteSpace(query.LotNo) ? null : query.LotNo.Trim();
        var changeType = string.IsNullOrWhiteSpace(query.ChangeType) ? null : query.ChangeType.Trim().ToLowerInvariant();
        var direction = string.IsNullOrWhiteSpace(query.Direction) ? null : query.Direction.Trim().ToLowerInvariant();
        var sourcePage = string.IsNullOrWhiteSpace(query.SourcePage) ? null : query.SourcePage.Trim();
        var sourceNo = string.IsNullOrWhiteSpace(query.SourceNo) ? null : query.SourceNo.Trim();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var sugarQuery = db.Queryable<InvLedger>()
            .WhereIF(hasWhScope, l => allowedWhIds.Contains(l.WarehouseId))
            .WhereIF(query.MaterialId.HasValue, l => l.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.WarehouseId.HasValue, l => l.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue, l => l.LocationId == query.LocationId!.Value)
            .WhereIF(lotNo is not null, l => l.LotNo.Contains(lotNo!))
            .WhereIF(changeType is not null, l => l.ChangeType == changeType!)
            .WhereIF(direction is not null, l => l.Direction == direction!)
            .WhereIF(sourcePage is not null, l => l.SourcePage == sourcePage!)
            .WhereIF(sourceNo is not null, l => l.SourceNo != null && l.SourceNo.Contains(sourceNo!))
            .WhereIF(query.DateFrom.HasValue, l => l.OccurredAt >= query.DateFrom!.Value.Date)
            .WhereIF(query.DateTo.HasValue, l => l.OccurredAt < query.DateTo!.Value.Date.AddDays(1))
            .WhereIF(!string.IsNullOrEmpty(keyword), l =>
                (l.SourceNo != null && l.SourceNo.Contains(keyword!))
                || l.LotNo.Contains(keyword!)
                || (l.TraceId != null && l.TraceId.Contains(keyword!))
                || (keywordMatIds != null && keywordMatIds.Contains(l.MaterialId)))
            .OrderByDescending(l => l.OccurredAt)
            .OrderByDescending(l => l.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapLedgersAsync(items, ct);

        return new PagedResult<InvLedgerDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<PagedResult<InvLockDto>> GetLocksAsync(
        InventoryLockPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var lotNo = string.IsNullOrWhiteSpace(query.LotNo) ? null : query.LotNo.Trim();
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        var reason = string.IsNullOrWhiteSpace(query.Reason) ? null : query.Reason.Trim().ToLowerInvariant();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var sugarQuery = db.Queryable<InvLock>()
            .WhereIF(hasWhScope, l => allowedWhIds.Contains(l.WarehouseId))
            .WhereIF(query.MaterialId.HasValue, l => l.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.WarehouseId.HasValue, l => l.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue, l => l.LocationId == query.LocationId!.Value)
            .WhereIF(lotNo is not null, l => l.LotNo.Contains(lotNo!))
            .WhereIF(status is not null, l => l.Status == status!)
            .WhereIF(reason is not null, l => l.Reason == reason!)
            .WhereIF(!string.IsNullOrEmpty(keyword), l =>
                l.LotNo.Contains(keyword!)
                || (l.DetailReason != null && l.DetailReason.Contains(keyword!))
                || (l.SourceNo != null && l.SourceNo.Contains(keyword!))
                || (keywordMatIds != null && keywordMatIds.Contains(l.MaterialId)))
            .OrderByDescending(l => l.LockedAt)
            .OrderByDescending(l => l.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapLocksAsync(items, ct);

        return new PagedResult<InvLockDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<InvLockDto> CreateManualLockAsync(
        CreateInventoryLockRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.MaterialId <= 0 || request.WarehouseId <= 0 || request.LocationId <= 0)
        {
            throw new BizException("物料、仓库和库位 ID 必须有效", 422, 422);
        }

        EnsureWarehouseAccess(request.WarehouseId);

        if (request.Qty <= 0m)
        {
            throw new BizException("锁定数量必须大于 0", 422, 422);
        }

        if (!InventoryLockReasons.IsValid(request.Reason))
        {
            throw new BizException($"不支持的锁定原因 '{request.Reason}'", 422, 422);
        }

        var reason = InventoryLockReasons.Normalize(request.Reason);
        if (string.IsNullOrWhiteSpace(request.DetailReason))
        {
            throw new BizException("手动锁定必须填写锁定原因说明", 422, 422);
        }

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        var lotNo = string.Equals(material.ControlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : InventoryLotHelper.NormalizeLotNo(request.LotNo);

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"inv-lock:{Guid.NewGuid():N}"
            : request.IdempotencyKey.Trim();

        var sourceId = SnowFlakeSingle.Instance.NextId();
        var key = new InventoryDimensionKey(request.MaterialId, request.WarehouseId, request.LocationId, lotNo);

        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = idempotencyKey,
            SourcePage = "inv_locks",
            SourceId = sourceId,
            SourceNo = $"LOCK-{sourceId}",
            Action = "lock",
            Remark = request.DetailReason.Trim(),
            Commands =
            [
                PostingCommand.Lock(key, request.Qty, reason, request.DetailReason.Trim(), remark: request.DetailReason.Trim())
            ]
        }, ct);

        var lockId = batchResult.CommandResults.FirstOrDefault()?.LockId
                     ?? throw new InvalidOperationException("加锁过账未返回锁定记录 ID");

        var lk = await db.Queryable<InvLock>()
            .Where(l => l.Id == lockId)
            .FirstAsync(ct)
            ?? throw new BizException($"锁定记录 {lockId} 不存在", 404, 404);

        return (await MapLocksAsync([lk], ct))[0];
    }

    public async Task<InvLockDto> UnlockAsync(
        long lockId,
        UnlockInventoryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (lockId <= 0)
        {
            throw new BizException("锁定记录 ID 无效", 422, 422);
        }

        if (request.Qty <= 0m)
        {
            throw new BizException("解锁数量必须大于 0", 422, 422);
        }

        var reasonText = !string.IsNullOrWhiteSpace(request.Reason)
            ? request.Reason.Trim()
            : request.Remark?.Trim();

        if (string.IsNullOrWhiteSpace(reasonText))
        {
            throw new BizException("手动解锁必须填写解锁原因", 422, 422);
        }

        var existing = await db.Queryable<InvLock>()
            .Where(l => l.Id == lockId)
            .FirstAsync(ct)
            ?? throw new BizException($"锁定记录 {lockId} 不存在", 404, 404);

        EnsureWarehouseAccess(existing.WarehouseId);

        if (string.Equals(existing.Reason, InventoryLockReasons.QcUnqualified, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException(
                "质量不合格冻结库存（qc_unqualified）必须通过不合格品评审处置（退货/让步接收/报废），禁止直接手动解锁",
                422,
                422);
        }

        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"inv-unlock:{lockId}:{Guid.NewGuid():N}"
            : request.IdempotencyKey.Trim();

        var key = new InventoryDimensionKey(existing.MaterialId, existing.WarehouseId, existing.LocationId, existing.LotNo);

        await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = idempotencyKey,
            SourcePage = "inv_locks",
            SourceId = lockId,
            SourceNo = existing.SourceNo ?? $"LOCK-{lockId}",
            Action = "unlock",
            Remark = reasonText,
            Commands =
            [
                PostingCommand.Unlock(key, request.Qty, lockId: lockId, detailReason: reasonText, remark: reasonText)
            ]
        }, ct);

        var updated = await db.Queryable<InvLock>()
            .Where(l => l.Id == lockId)
            .FirstAsync(ct)!;

        return (await MapLocksAsync([updated], ct))[0];
    }

    public async Task<PagedResult<InvFifoViolationDto>> GetFifoViolationsAsync(
        InventoryFifoViolationPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (sugarQuery, _) = await BuildFifoViolationQueryAsync(query, ct);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapFifoViolationsAsync(items, ct);

        return new PagedResult<InvFifoViolationDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<(byte[] Content, string FileName)> ExportFifoViolationsAsync(
        InventoryFifoViolationPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (sugarQuery, _) = await BuildFifoViolationQueryAsync(query, ct);
        var rows = await sugarQuery.Take(MaxExportRows).ToListAsync(ct);
        var dtos = await MapFifoViolationsAsync(rows, ct);

        using var table = new DataTable();
        table.Columns.Add("单据页面", typeof(string));
        table.Columns.Add("单据号", typeof(string));
        table.Columns.Add("物料编码", typeof(string));
        table.Columns.Add("物料名称", typeof(string));
        table.Columns.Add("仓库", typeof(string));
        table.Columns.Add("库位", typeof(string));
        table.Columns.Add("被跳过批次", typeof(string));
        table.Columns.Add("实发批次", typeof(string));
        table.Columns.Add("实发数量", typeof(decimal));
        table.Columns.Add("FIFO级别", typeof(string));
        table.Columns.Add("越序原因", typeof(string));
        table.Columns.Add("操作人", typeof(string));
        table.Columns.Add("授权人", typeof(string));
        table.Columns.Add("发生时间", typeof(string));
        table.Columns.Add("TraceId", typeof(string));

        foreach (var dto in dtos)
        {
            var r = table.NewRow();
            r["单据页面"] = dto.DocPage;
            r["单据号"] = dto.DocNo ?? string.Empty;
            r["物料编码"] = dto.MaterialCode;
            r["物料名称"] = dto.MaterialName;
            r["仓库"] = dto.WarehouseName;
            r["库位"] = dto.LocationCode;
            r["被跳过批次"] = dto.SkippedLotsJson;
            r["实发批次"] = dto.ActualLotNo;
            r["实发数量"] = dto.ActualQty;
            r["FIFO级别"] = dto.FifoLevel;
            r["越序原因"] = dto.Reason ?? string.Empty;
            r["操作人"] = dto.OperatorName ?? string.Empty;
            r["授权人"] = dto.AuthorizedByName ?? string.Empty;
            r["发生时间"] = dto.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            r["TraceId"] = dto.TraceId ?? string.Empty;
            table.Rows.Add(r);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, table);
        var fileName = $"inv-fifo-violations-{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx";
        return (ms.ToArray(), fileName);
    }

    public async Task<PagedResult<InvCheckResultDto>> GetCheckResultsAsync(
        InventoryCheckPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var runId = string.IsNullOrWhiteSpace(query.RunId) ? null : query.RunId.Trim();
        var ruleCode = string.IsNullOrWhiteSpace(query.RuleCode) ? null : query.RuleCode.Trim().ToUpperInvariant();
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var sugarQuery = db.Queryable<InvCheckResult>()
            .WhereIF(runId is not null, r => r.RunId == runId!)
            .WhereIF(ruleCode is not null, r => r.RuleCode == ruleCode!)
            .WhereIF(status is not null, r => r.Status == status!)
            .WhereIF(query.MaterialId.HasValue, r => r.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.DateFrom.HasValue, r => r.CheckDate >= query.DateFrom!.Value.Date)
            .WhereIF(query.DateTo.HasValue, r => r.CheckDate < query.DateTo!.Value.Date.AddDays(1))
            .WhereIF(!string.IsNullOrEmpty(keyword), r =>
                r.RunId.Contains(keyword!)
                || (r.LotNo != null && r.LotNo.Contains(keyword!))
                || (r.DetailMessage != null && r.DetailMessage.Contains(keyword!))
                || (keywordMatIds != null && r.MaterialId.HasValue && keywordMatIds.Contains(r.MaterialId.Value)))
            .OrderByDescending(r => r.CheckedAt)
            .OrderBy(r => r.RuleCode)
            .OrderByDescending(r => r.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapCheckResultsAsync(items, ct);

        return new PagedResult<InvCheckResultDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<InvTraceResultDto> TraceAsync(
        InventoryTraceQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var direction = string.Equals(query.Direction?.Trim(), "forward", StringComparison.OrdinalIgnoreCase)
            ? "forward"
            : "backward";

        var barcodeCode = string.IsNullOrWhiteSpace(query.BarcodeCode) ? null : query.BarcodeCode.Trim();
        var docPage = string.IsNullOrWhiteSpace(query.DocPage) ? null : query.DocPage.Trim();
        var docNo = string.IsNullOrWhiteSpace(query.DocNo) ? null : query.DocNo.Trim();
        var lotNo = string.IsNullOrWhiteSpace(query.LotNo) ? null : InventoryLotHelper.NormalizeLotNo(query.LotNo);

        if (barcodeCode is null && docNo is null && query.MaterialId is not > 0)
        {
            throw new BizException("请至少指定物料、条码号或单据号进行追溯", 422, 422);
        }

        var builder = new TraceGraphBuilder(direction);

        // 1. 收集种子流水与条码
        var seedBarcodes = new Dictionary<long, BcBarcode>();
        var seedLedgers = new Dictionary<long, InvLedger>();
        var seedDocs = new HashSet<(string DocPage, long DocId)>();

        if (barcodeCode is not null && db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            var bc = await db.Queryable<BcBarcode>().Where(b => b.Code == barcodeCode).FirstAsync(ct);
            if (bc is not null)
            {
                seedBarcodes[bc.Id] = bc;
            }
        }

        if (docNo is not null || docPage is not null)
        {
            var matchedLedgers = await db.Queryable<InvLedger>()
                .WhereIF(docPage is not null, l => l.SourcePage == docPage!)
                .WhereIF(docNo is not null, l => l.SourceNo == docNo!)
                .OrderBy(l => l.OccurredAt)
                .OrderBy(l => l.Id)
                .Take(200)
                .ToListAsync(ct);

            foreach (var l in matchedLedgers)
            {
                seedLedgers[l.Id] = l;
                seedDocs.Add((l.SourcePage, l.SourceId));
            }

            if (seedLedgers.Count == 0 && docNo is not null)
            {
                var foundDoc = await TryFindPublishedDocumentByNoAsync(docPage, docNo, ct);
                if (foundDoc is not null)
                {
                    seedDocs.Add((foundDoc.Value.PageCode, foundDoc.Value.DocId));
                }
            }
        }

        if (query.MaterialId is > 0)
        {
            var matLedgers = await db.Queryable<InvLedger>()
                .Where(l => l.MaterialId == query.MaterialId.Value)
                .WhereIF(lotNo is not null, l => l.LotNo == lotNo!)
                .OrderBy(l => l.OccurredAt)
                .OrderBy(l => l.Id)
                .Take(200)
                .ToListAsync(ct);

            foreach (var l in matLedgers)
            {
                seedLedgers[l.Id] = l;
                seedDocs.Add((l.SourcePage, l.SourceId));
            }

            if (db.DbMaintenance.IsAnyTable("bc_barcode", false))
            {
                var matBarcodes = await db.Queryable<BcBarcode>()
                    .Where(b => b.MaterialId == query.MaterialId.Value)
                    .WhereIF(lotNo is not null, b => b.LotNo == lotNo!)
                    .Take(100)
                    .ToListAsync(ct);

                foreach (var b in matBarcodes)
                {
                    seedBarcodes[b.Id] = b;
                }
            }
        }

        // 2. 由种子流水先补充直接关联条码（以便后续从条码关系链继续向上/下游展开）
        if (seedLedgers.Count > 0 && db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            var initialLedgerIds = seedLedgers.Keys.ToList();
            var initialLbRows = await db.Queryable<InvLedgerBarcode>()
                .Where(lb => initialLedgerIds.Contains(lb.LedgerId))
                .ToListAsync(ct);

            var initialMissingBcIds = initialLbRows
                .Select(lb => lb.BarcodeId)
                .Where(id => !seedBarcodes.ContainsKey(id))
                .Distinct()
                .ToList();

            if (initialMissingBcIds.Count > 0)
            {
                foreach (var bc in await db.Queryable<BcBarcode>().Where(b => initialMissingBcIds.Contains(b.Id)).ToListAsync(ct))
                {
                    seedBarcodes[bc.Id] = bc;
                }
            }
        }

        // 3. 由种子条码扩展条码关系链（拆分/合并/换码）与关联流水
        if (seedBarcodes.Count > 0)
        {
            if (db.DbMaintenance.IsAnyTable("bc_barcode_relation", false))
            {
                var queue = new Queue<long>(seedBarcodes.Keys);
                var visitedBc = new HashSet<long>(seedBarcodes.Keys);
                while (queue.Count > 0 && visitedBc.Count < 100)
                {
                    var currId = queue.Dequeue();
                    var rels = await db.Queryable<BcBarcodeRelation>()
                        .Where(r => r.ParentId == currId || r.ChildId == currId)
                        .ToListAsync(ct);

                    var relatedIds = rels
                        .SelectMany(r => new[] { r.ParentId, r.ChildId })
                        .Where(id => !visitedBc.Contains(id))
                        .Distinct()
                        .ToList();

                    if (relatedIds.Count > 0)
                    {
                        var relatedBcs = await db.Queryable<BcBarcode>()
                            .Where(b => relatedIds.Contains(b.Id))
                            .ToListAsync(ct);
                        foreach (var rbc in relatedBcs)
                        {
                            if (visitedBc.Add(rbc.Id))
                            {
                                seedBarcodes[rbc.Id] = rbc;
                                queue.Enqueue(rbc.Id);
                            }
                        }
                    }
                }
            }

            var bcIds = seedBarcodes.Keys.ToList();
            var ledgerLinks = await db.Queryable<InvLedgerBarcode>()
                .Where(lb => bcIds.Contains(lb.BarcodeId))
                .ToListAsync(ct);

            var linkedLedgerIds = ledgerLinks.Select(lb => lb.LedgerId).Distinct().ToList();
            if (linkedLedgerIds.Count > 0)
            {
                var linkedLedgers = await db.Queryable<InvLedger>()
                    .Where(l => linkedLedgerIds.Contains(l.Id))
                    .ToListAsync(ct);
                foreach (var l in linkedLedgers)
                {
                    seedLedgers[l.Id] = l;
                    seedDocs.Add((l.SourcePage, l.SourceId));
                }
            }
        }

        // 4. 收集全部流水关联条码并构建追溯图
        if (seedLedgers.Count > 0)
        {
            var ledgerIds = seedLedgers.Keys.ToList();
            var lbRows = await db.Queryable<InvLedgerBarcode>()
                .Where(lb => ledgerIds.Contains(lb.LedgerId))
                .ToListAsync(ct);

            var missingBcIds = lbRows
                .Select(lb => lb.BarcodeId)
                .Where(id => !seedBarcodes.ContainsKey(id))
                .Distinct()
                .ToList();

            if (missingBcIds.Count > 0 && db.DbMaintenance.IsAnyTable("bc_barcode", false))
            {
                foreach (var bc in await db.Queryable<BcBarcode>().Where(b => missingBcIds.Contains(b.Id)).ToListAsync(ct))
                {
                    seedBarcodes[bc.Id] = bc;
                }
            }

            await PopulateTraceGraphAsync(builder, seedBarcodes, seedLedgers, seedDocs, lbRows, ct);
        }
        else if (seedBarcodes.Count > 0 || seedDocs.Count > 0)
        {
            await PopulateTraceGraphAsync(builder, seedBarcodes, seedLedgers, seedDocs, [], ct);
        }

        if (builder.Nodes.Count == 0)
        {
            builder.MarkBroken(null, "未找到匹配的库存流水、条码或单据追溯数据");
        }

        return builder.Build();
    }

    private async Task PopulateTraceGraphAsync(
        TraceGraphBuilder builder,
        Dictionary<long, BcBarcode> barcodesById,
        Dictionary<long, InvLedger> ledgersById,
        HashSet<(string DocPage, long DocId)> seedDocs,
        IReadOnlyList<InvLedgerBarcode> ledgerBarcodes,
        CancellationToken ct)
    {
        var materialIds = ledgersById.Values.Select(l => l.MaterialId)
            .Concat(barcodesById.Values.Where(b => b.MaterialId.HasValue).Select(b => b.MaterialId!.Value))
            .Distinct()
            .ToList();

        var materialMap = materialIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>().Where(m => materialIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        foreach (var mat in materialMap.Values)
        {
            builder.EnsureNode(new InvTraceNodeDto
            {
                NodeId = $"mat:{mat.Id}",
                NodeType = "material",
                Title = $"{mat.Code} {mat.Name}",
                Subtitle = $"管控：{mat.ControlType}"
            });
        }

        var whIds = ledgersById.Values.Select(l => l.WarehouseId).Distinct().ToList();
        var whMap = whIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        // 条码节点及条码关系边
        foreach (var bc in barcodesById.Values.OrderBy(b => b.CreatedAt).ThenBy(b => b.Id))
        {
            var bcNodeId = $"bc:{bc.Id}";
            builder.EnsureNode(new InvTraceNodeDto
            {
                NodeId = bcNodeId,
                NodeType = "barcode",
                Title = bc.Code,
                Subtitle = $"数量 {bc.Qty:0.######} | 批号 {InventoryLotHelper.NormalizeLotNo(bc.LotNo)}",
                Status = $"{bc.FlowStatus}/{bc.QualityStatus}",
                Timestamp = bc.CreatedAt
            });

            if (bc.MaterialId.HasValue && materialMap.ContainsKey(bc.MaterialId.Value))
            {
                builder.AddDirectedEdge($"mat:{bc.MaterialId.Value}", bcNodeId, "条码生成");
            }
        }

        if (barcodesById.Count > 0 && db.DbMaintenance.IsAnyTable("bc_barcode_relation", false))
        {
            var bcIds = barcodesById.Keys.ToList();
            var rels = await db.Queryable<BcBarcodeRelation>()
                .Where(r => bcIds.Contains(r.ParentId) || bcIds.Contains(r.ChildId))
                .ToListAsync(ct);

            foreach (var rel in rels)
            {
                if (barcodesById.ContainsKey(rel.ParentId) && barcodesById.ContainsKey(rel.ChildId))
                {
                    var label = rel.Type switch
                    {
                        BarcodeRelationTypes.Split => $"拆分 {rel.Qty:0.######}",
                        BarcodeRelationTypes.Merge => $"合并 {rel.Qty:0.######}",
                        BarcodeRelationTypes.Replace => "换码",
                        _ => rel.Type
                    };
                    builder.AddDirectedEdge($"bc:{rel.ParentId}", $"bc:{rel.ChildId}", label);
                }
            }
        }

        // 加载 LcDocLink 构建上下游单据链路
        var allLinks = db.DbMaintenance.IsAnyTable("lc_doc_link", false)
            ? await db.Queryable<LcDocLink>()
                .Where(l => l.IsActive && !l.IsSuperseded)
                .ToListAsync(ct)
            : [];

        var incomingLinksByTarget = allLinks
            .GroupBy(l => (Page: l.ToPage, Id: l.ToId))
            .ToDictionary(g => g.Key, g => g.ToList());
        var outgoingLinksBySource = allLinks
            .GroupBy(l => (Page: l.FromPage, Id: l.FromId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var discoveredDocs = new HashSet<(string DocPage, long DocId)>(seedDocs);
        var docQueue = new Queue<(string DocPage, long DocId)>(seedDocs);
        var traversedUpstreamDocs = new HashSet<(string DocPage, long DocId)>();
        var originSourceDocs = new HashSet<(string DocPage, long DocId)>();

        while (docQueue.Count > 0 && discoveredDocs.Count < 200)
        {
            var curr = docQueue.Dequeue();
            if (traversedUpstreamDocs.Add(curr))
            {
                if (incomingLinksByTarget.TryGetValue(curr, out var upLinks))
                {
                    foreach (var lk in upLinks)
                    {
                        var fromKey = (lk.FromPage, lk.FromId);
                        originSourceDocs.Add(fromKey);
                        if (discoveredDocs.Add(fromKey))
                        {
                            docQueue.Enqueue(fromKey);
                        }
                    }
                }

                if (outgoingLinksBySource.TryGetValue(curr, out var downLinks))
                {
                    foreach (var lk in downLinks)
                    {
                        var toKey = (lk.ToPage, lk.ToId);
                        if (discoveredDocs.Add(toKey))
                        {
                            docQueue.Enqueue(toKey);
                        }
                    }
                }
            }
        }

        var docMetaMap = await LoadPublishedDocMetadataAsync(discoveredDocs, ct);
        var partnerIds = docMetaMap.Values
            .Where(m => m.PartnerId.HasValue)
            .Select(m => m.PartnerId!.Value)
            .Distinct()
            .ToList();
        var partnerMap = partnerIds.Count > 0 && db.DbMaintenance.IsAnyTable("md_partner", false)
            ? (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id)).ToListAsync(ct))
                .ToDictionary(p => p.Id)
            : [];

        var lbByLedger = ledgerBarcodes
            .GroupBy(x => x.LedgerId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var ledgerByDoc = ledgersById.Values
            .GroupBy(l => (l.SourcePage, l.SourceId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var hasInboundLedger = ledgersById.Values.Any(l => string.Equals(l.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase));

        // 为每个单据节点生成 TraceNode，并校验上游断链
        foreach (var docKey in discoveredDocs.OrderBy(d => d.DocPage, StringComparer.Ordinal).ThenBy(d => d.DocId))
        {
            var docNodeId = $"doc:{docKey.DocPage}:{docKey.DocId}";
            docMetaMap.TryGetValue(docKey, out var docMeta);
            ledgerByDoc.TryGetValue(docKey, out var docLedgers);

            var sampleLedger = docLedgers?.OrderBy(l => l.OccurredAt).FirstOrDefault();
            var resolvedDocNo = docMeta?.DocNo ?? sampleLedger?.SourceNo ?? $"{docKey.DocPage}#{docKey.DocId}";
            var resolvedStatus = docMeta?.DocStatusText ?? (sampleLedger is not null ? "已过账" : null);

            string? brokenReason = null;
            var hasUpstreamLink = incomingLinksByTarget.ContainsKey(docKey);
            var isRootOrderDoc = IsRootOrderPage(docKey.DocPage);

            if (!hasUpstreamLink && !isRootOrderDoc && docLedgers is { Count: > 0 })
            {
                brokenReason = "未关联上游来源单据（断链）";
                builder.MarkBroken(docNodeId, brokenReason);
            }

            if (sampleLedger is not null
                && string.Equals(sampleLedger.Direction, InventoryDirections.Out, StringComparison.OrdinalIgnoreCase)
                && !hasInboundLedger)
            {
                brokenReason = brokenReason is null
                    ? "缺少上游入库流水（断链）"
                    : $"{brokenReason}；缺少上游入库流水";
                builder.MarkBroken(docNodeId, brokenReason);
            }

            builder.EnsureNode(new InvTraceNodeDto
            {
                NodeId = docNodeId,
                NodeType = "document",
                Title = resolvedDocNo,
                Subtitle = docMeta?.PageName ?? docKey.DocPage,
                DocPage = docKey.DocPage,
                DocId = docKey.DocId,
                DocNo = resolvedDocNo,
                Status = resolvedStatus,
                Timestamp = sampleLedger?.OccurredAt ?? docMeta?.CreatedAt,
                TraceId = sampleLedger?.TraceId,
                BrokenReason = brokenReason
            });

            if (docMeta?.PartnerId is > 0 && partnerMap.TryGetValue(docMeta.PartnerId.Value, out var partner))
            {
                var partnerNodeId = $"partner:{partner.Id}";
                builder.EnsureNode(new InvTraceNodeDto
                {
                    NodeId = partnerNodeId,
                    NodeType = "partner",
                    Title = $"{partner.Code} {partner.Name}",
                    Subtitle = partner.IsSupplier && partner.IsCustomer
                        ? "往来单位（供应商/客户）"
                        : partner.IsSupplier
                            ? "供应商"
                            : "客户"
                });

                builder.AddDirectedEdge(partnerNodeId, docNodeId, partner.IsSupplier ? "供货来源" : "往来关联");
            }
        }

        // LcDocLink 单据流转边
        foreach (var link in allLinks)
        {
            var fromKey = (link.FromPage, link.FromId);
            var toKey = (link.ToPage, link.ToId);
            if (discoveredDocs.Contains(fromKey) && discoveredDocs.Contains(toKey))
            {
                builder.AddDirectedEdge(
                    $"doc:{fromKey.FromPage}:{fromKey.FromId}",
                    $"doc:{toKey.ToPage}:{toKey.ToId}",
                    $"单据流转({link.Qty:0.######})");
            }
        }

        // 库存流水与条码/单据/物料连接边
        foreach (var ledger in ledgersById.Values.OrderBy(l => l.OccurredAt).ThenBy(l => l.Id))
        {
            var docNodeId = $"doc:{ledger.SourcePage}:{ledger.SourceId}";
            var changeName = DefaultChangeTypeNames.TryGetValue(ledger.ChangeType, out var cn) ? cn : ledger.ChangeType;
            whMap.TryGetValue(ledger.WarehouseId, out var wh);
            var whLabel = wh?.Name ?? $"仓库#{ledger.WarehouseId}";

            if (lbByLedger.TryGetValue(ledger.Id, out var lbs) && lbs.Count > 0)
            {
                foreach (var lb in lbs)
                {
                    var bcNodeId = $"bc:{lb.BarcodeId}";
                    if (string.Equals(ledger.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase))
                    {
                        builder.AddDirectedEdge(docNodeId, bcNodeId, $"{changeName} +{lb.Qty:0.######} ({whLabel})");
                    }
                    else
                    {
                        builder.AddDirectedEdge(bcNodeId, docNodeId, $"{changeName} -{lb.Qty:0.######} ({whLabel})");
                    }
                }
            }
            else
            {
                var matNodeId = $"mat:{ledger.MaterialId}";
                if (string.Equals(ledger.Direction, InventoryDirections.In, StringComparison.OrdinalIgnoreCase))
                {
                    builder.AddDirectedEdge(matNodeId, docNodeId, $"{changeName} +{ledger.Qty:0.######} ({whLabel})");
                }
                else
                {
                    builder.AddDirectedEdge(docNodeId, matNodeId, $"{changeName} -{ledger.Qty:0.######} ({whLabel})");
                }
            }
        }
    }

    private async Task<IReadOnlyList<InvBalanceDto>> MapBalancesAsync(
        IReadOnlyList<InvBalance> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();

        var materials = (await db.Queryable<MdMaterial>()
                .Where(m => matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomIds = materials.Values.Select(m => m.StockUomId).Where(id => id > 0).Distinct().ToList();
        var uoms = uomIds.Count == 0
            ? []
            : (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id)).ToListAsync(ct))
                .ToDictionary(u => u.Id);

        var warehouses = (await db.Queryable<MdWarehouse>()
                .Where(w => whIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var locations = (await db.Queryable<MdLocation>()
                .Where(l => locIds.Contains(l.Id))
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var openTransits = await db.Queryable<InvInTransit>()
            .Where(t => matIds.Contains(t.MaterialId)
                     && (t.Status == InventoryInTransitStatuses.Open || t.Status == InventoryInTransitStatuses.Partial))
            .ToListAsync(ct);

        var transitByDim = openTransits
            .GroupBy(t => (t.MaterialId, t.FromWarehouseId, t.FromLocationId, t.LotNo))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty - x.ConfirmedQty));

        return rows.Select(b =>
        {
            materials.TryGetValue(b.MaterialId, out var mat);
            var uom = mat is not null && uoms.TryGetValue(mat.StockUomId, out var u) ? u : null;
            warehouses.TryGetValue(b.WarehouseId, out var wh);
            locations.TryGetValue(b.LocationId, out var loc);
            transitByDim.TryGetValue((b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo), out var inTransit);

            var available = b.NeedsCheck ? 0m : Math.Max(0m, b.Available);
            var safetyStock = mat?.SafetyStock ?? 0m;
            var isBelowSafety = safetyStock > 0m && available < safetyStock;

            return new InvBalanceDto
            {
                Id = b.Id,
                MaterialId = b.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                ControlType = mat?.ControlType ?? string.Empty,
                UomId = mat?.StockUomId ?? 0,
                UomName = uom?.Name,
                SafetyStock = safetyStock,
                IsBelowSafety = isBelowSafety,
                WarehouseId = b.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = b.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LocationName = loc?.Name ?? string.Empty,
                LotNo = b.LotNo,
                OnHand = b.OnHand,
                Locked = b.Locked,
                Reserved = b.Reserved,
                Available = available,
                InTransitQty = inTransit,
                NeedsCheck = b.NeedsCheck,
                FirstInDate = b.FirstInDate,
                ExpireDate = b.ExpireDate,
                UpdatedAt = b.UpdatedAt
            };
        }).ToList();
    }

    private async Task<IReadOnlyList<InvLedgerDto>> MapLedgersAsync(
        IReadOnlyList<InvLedger> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var ledgerIds = rows.Select(r => r.Id).ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var opIds = rows.Select(r => r.OperatorId).Where(id => id > 0).Distinct().ToList();

        var materials = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);
        var warehouses = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id);
        var locations = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
            .ToDictionary(l => l.Id);
        var userNames = await LoadUserNamesAsync(opIds, ct);
        var dictNames = await LoadChangeTypeDictLabelsAsync(ct);

        var reversals = await db.Queryable<InvLedger>()
            .Where(l => l.ReversalOfId.HasValue && ledgerIds.Contains(l.ReversalOfId.Value))
            .Select(l => new { l.Id, ReversalOfId = l.ReversalOfId!.Value })
            .ToListAsync(ct);
        var reversedByMap = reversals
            .GroupBy(r => r.ReversalOfId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<long>)g.Select(x => x.Id).OrderBy(id => id).ToList());

        var lbRows = await db.Queryable<InvLedgerBarcode>()
            .Where(lb => ledgerIds.Contains(lb.LedgerId))
            .OrderBy(lb => lb.Id)
            .ToListAsync(ct);

        var containerIds = lbRows.Where(lb => lb.ContainerId.HasValue).Select(lb => lb.ContainerId!.Value).Distinct().ToList();
        var containerMap = containerIds.Count > 0 && db.DbMaintenance.IsAnyTable("bc_container", false)
            ? (await db.Queryable<BcContainer>().Where(c => containerIds.Contains(c.Id)).Select(c => new { c.Id, c.Code }).ToListAsync(ct))
                .ToDictionary(c => c.Id, c => c.Code)
            : [];

        var lbByLedger = lbRows
            .GroupBy(lb => lb.LedgerId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<InvLedgerBarcodeDto>)g.Select(lb => new InvLedgerBarcodeDto
            {
                Id = lb.Id,
                BarcodeId = lb.BarcodeId,
                BarcodeCode = lb.BarcodeCode,
                MaterialId = lb.MaterialId,
                LotNo = lb.LotNo,
                Qty = lb.Qty,
                ContainerId = lb.ContainerId,
                ContainerCode = lb.ContainerId.HasValue && containerMap.TryGetValue(lb.ContainerId.Value, out var cc) ? cc : null
            }).ToList());

        return rows.Select(l =>
        {
            materials.TryGetValue(l.MaterialId, out var mat);
            warehouses.TryGetValue(l.WarehouseId, out var wh);
            locations.TryGetValue(l.LocationId, out var loc);
            userNames.TryGetValue(l.OperatorId, out var opName);

            var changeTypeName = dictNames.TryGetValue(l.ChangeType, out var dl)
                ? dl
                : DefaultChangeTypeNames.TryGetValue(l.ChangeType, out var fallback)
                    ? fallback
                    : l.ChangeType;

            return new InvLedgerDto
            {
                Id = l.Id,
                MaterialId = l.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WarehouseId = l.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = l.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LotNo = l.LotNo,
                ChangeType = l.ChangeType,
                ChangeTypeName = changeTypeName,
                Direction = l.Direction,
                Qty = l.Qty,
                BalanceAfter = l.BalanceAfter,
                LockedAfter = l.LockedAfter,
                SourcePage = l.SourcePage,
                SourceId = l.SourceId,
                SourceNo = l.SourceNo,
                PostingId = l.PostingId,
                ReversalOfId = l.ReversalOfId,
                ReversedByLedgerIds = reversedByMap.TryGetValue(l.Id, out var revIds) ? revIds : [],
                OperatorId = l.OperatorId,
                OperatorName = opName,
                OccurredAt = l.OccurredAt,
                TraceId = l.TraceId,
                Remark = l.Remark,
                Barcodes = lbByLedger.TryGetValue(l.Id, out var bcs) ? bcs : []
            };
        }).ToList();
    }

    private async Task<IReadOnlyList<InvLockDto>> MapLocksAsync(IReadOnlyList<InvLock> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var userIds = rows.Select(r => r.LockedBy)
            .Concat(rows.Where(r => r.ReleasedBy.HasValue).Select(r => r.ReleasedBy!.Value))
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var materials = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);
        var warehouses = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id);
        var locations = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
            .ToDictionary(l => l.Id);
        var userNames = await LoadUserNamesAsync(userIds, ct);

        return rows.Select(l =>
        {
            materials.TryGetValue(l.MaterialId, out var mat);
            warehouses.TryGetValue(l.WarehouseId, out var wh);
            locations.TryGetValue(l.LocationId, out var loc);
            userNames.TryGetValue(l.LockedBy, out var lockedByName);
            string? releasedByName = null;
            if (l.ReleasedBy.HasValue)
            {
                userNames.TryGetValue(l.ReleasedBy.Value, out releasedByName);
            }

            return new InvLockDto
            {
                Id = l.Id,
                MaterialId = l.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WarehouseId = l.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = l.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LotNo = l.LotNo,
                Qty = l.Qty,
                ReleasedQty = l.ReleasedQty,
                RemainingQty = Math.Max(0m, l.Qty - l.ReleasedQty),
                Reason = l.Reason,
                DetailReason = l.DetailReason,
                SourcePage = l.SourcePage,
                SourceId = l.SourceId,
                SourceNo = l.SourceNo,
                LockedByName = lockedByName,
                LockedAt = l.LockedAt,
                ReleasedByName = releasedByName,
                ReleasedAt = l.ReleasedAt,
                Status = l.Status
            };
        }).ToList();
    }

    private async Task<(ISugarQueryable<InvFifoViolation> Query, string? Keyword)> BuildFifoViolationQueryAsync(
        InventoryFifoViolationPageQuery query,
        CancellationToken ct)
    {
        var docPage = string.IsNullOrWhiteSpace(query.DocPage) ? null : query.DocPage.Trim();
        var docNo = string.IsNullOrWhiteSpace(query.DocNo) ? null : query.DocNo.Trim();
        var fifoLevel = string.IsNullOrWhiteSpace(query.FifoLevel) ? null : query.FifoLevel.Trim().ToLowerInvariant();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var sugarQuery = db.Queryable<InvFifoViolation>()
            .WhereIF(hasWhScope, v => allowedWhIds.Contains(v.WarehouseId))
            .WhereIF(query.MaterialId.HasValue, v => v.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.WarehouseId.HasValue, v => v.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(docPage is not null, v => v.DocPage == docPage!)
            .WhereIF(docNo is not null, v => v.DocNo != null && v.DocNo.Contains(docNo!))
            .WhereIF(fifoLevel is not null, v => v.FifoLevel == fifoLevel!)
            .WhereIF(query.DateFrom.HasValue, v => v.OccurredAt >= query.DateFrom!.Value.Date)
            .WhereIF(query.DateTo.HasValue, v => v.OccurredAt < query.DateTo!.Value.Date.AddDays(1))
            .WhereIF(!string.IsNullOrEmpty(keyword), v =>
                (v.DocNo != null && v.DocNo.Contains(keyword!))
                || v.ActualLotNo.Contains(keyword!)
                || (v.Reason != null && v.Reason.Contains(keyword!))
                || (keywordMatIds != null && keywordMatIds.Contains(v.MaterialId)))
            .OrderByDescending(v => v.OccurredAt)
            .OrderByDescending(v => v.Id);

        return (sugarQuery, keyword);
    }

    private async Task<IReadOnlyList<InvFifoViolationDto>> MapFifoViolationsAsync(
        IReadOnlyList<InvFifoViolation> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var userIds = rows.Select(r => r.OperatorId)
            .Concat(rows.Where(r => r.AuthorizedBy.HasValue).Select(r => r.AuthorizedBy!.Value))
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var materials = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);
        var warehouses = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id);
        var locations = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
            .ToDictionary(l => l.Id);
        var userNames = await LoadUserNamesAsync(userIds, ct);

        return rows.Select(v =>
        {
            materials.TryGetValue(v.MaterialId, out var mat);
            warehouses.TryGetValue(v.WarehouseId, out var wh);
            locations.TryGetValue(v.LocationId, out var loc);
            userNames.TryGetValue(v.OperatorId, out var opName);
            string? authName = null;
            if (v.AuthorizedBy.HasValue)
            {
                userNames.TryGetValue(v.AuthorizedBy.Value, out authName);
            }

            return new InvFifoViolationDto
            {
                Id = v.Id,
                DocPage = v.DocPage,
                DocId = v.DocId,
                DocNo = v.DocNo,
                DocLineId = v.DocLineId,
                MaterialId = v.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WarehouseId = v.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = v.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                SkippedLotsJson = v.SkippedLotsJson,
                ActualLotNo = v.ActualLotNo,
                ActualQty = v.ActualQty,
                FifoLevel = v.FifoLevel,
                Reason = v.Reason,
                OperatorId = v.OperatorId,
                OperatorName = opName,
                AuthorizedBy = v.AuthorizedBy,
                AuthorizedByName = authName,
                OccurredAt = v.OccurredAt,
                TraceId = v.TraceId
            };
        }).ToList();
    }

    private async Task<IReadOnlyList<InvCheckResultDto>> MapCheckResultsAsync(
        IReadOnlyList<InvCheckResult> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Where(r => r.MaterialId.HasValue).Select(r => r.MaterialId!.Value).Distinct().ToList();
        var whIds = rows.Where(r => r.WarehouseId.HasValue).Select(r => r.WarehouseId!.Value).Distinct().ToList();
        var locIds = rows.Where(r => r.LocationId.HasValue).Select(r => r.LocationId!.Value).Distinct().ToList();

        var materials = matIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);
        var warehouses = whIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);
        var locations = locIds.Count == 0
            ? []
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        return rows.Select(r =>
        {
            var mat = r.MaterialId.HasValue && materials.TryGetValue(r.MaterialId.Value, out var m) ? m : null;
            var wh = r.WarehouseId.HasValue && warehouses.TryGetValue(r.WarehouseId.Value, out var w) ? w : null;
            var loc = r.LocationId.HasValue && locations.TryGetValue(r.LocationId.Value, out var l) ? l : null;

            return new InvCheckResultDto
            {
                Id = r.Id,
                RunId = r.RunId,
                CheckDate = r.CheckDate,
                RuleCode = r.RuleCode,
                Status = r.Status,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                WarehouseId = r.WarehouseId,
                WarehouseName = wh?.Name,
                LocationId = r.LocationId,
                LocationCode = loc?.Code,
                LotNo = r.LotNo,
                BalanceQty = r.BalanceQty,
                ActualQty = r.ActualQty,
                DiffQty = r.DiffQty,
                DiffType = r.DiffType,
                MarkedNeedsCheck = r.MarkedNeedsCheck,
                CheckedAt = r.CheckedAt,
                TraceId = r.TraceId,
                DetailMessage = r.DetailMessage
            };
        }).ToList();
    }

    private async Task<Dictionary<string, string>> LoadChangeTypeDictLabelsAsync(CancellationToken ct)
    {
        var tenantId = currentTenant.TenantId ?? 0;
        if (!db.DbMaintenance.IsAnyTable("sys_dict_type", false))
        {
            return [];
        }

        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.TenantId == tenantId && t.Code == "inv_change_type" && !t.IsDeleted)
            .FirstAsync(ct);

        if (dictType is null)
        {
            return [];
        }

        var items = await db.Queryable<SysDictData>()
            .Where(d => d.TenantId == tenantId && d.DictTypeId == dictType.Id && !d.IsDeleted)
            .ToListAsync(ct);

        return items.ToDictionary(i => i.Value, i => i.Label, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<Dictionary<long, string>> LoadUserNamesAsync(
        IReadOnlyCollection<long> userIds,
        CancellationToken ct)
    {
        var validIds = userIds.Where(id => id > 0).Distinct().ToList();
        if (validIds.Count == 0 || !db.DbMaintenance.IsAnyTable("sys_user", false))
        {
            return [];
        }

        using (db.WithoutDataScopeFilter())
        {
            var users = await db.Queryable<SysUser>()
                .Where(u => validIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Account })
                .ToListAsync(ct);

            return users.ToDictionary(
                u => u.Id,
                u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }
    }

    private async Task<(string PageCode, long DocId)?> TryFindPublishedDocumentByNoAsync(
        string? pageCodeFilter,
        string docNo,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_page", false))
        {
            return null;
        }

        var pages = await db.Queryable<LcPage>()
            .Where(p => p.Status == LcPageStatus.Published)
            .WhereIF(!string.IsNullOrWhiteSpace(pageCodeFilter), p => p.Code == pageCodeFilter!)
            .ToListAsync(ct);

        if (pages.Count == 0)
        {
            return null;
        }

        var headerTables = await ResolveHeaderPhysicalTablesAsync(pages.Select(p => p.Id).ToList(), ct);
        var tenantId = currentTenant.TenantId ?? 0;
        foreach (var page in pages)
        {
            var tableName = headerTables.GetValueOrDefault(page.Id) ?? $"lc_{page.Code}";
            if (!SafeTableNameRegex().IsMatch(tableName) || !db.DbMaintenance.IsAnyTable(tableName, false))
            {
                continue;
            }

            var cols = db.DbMaintenance.GetColumnInfosByTableName(tableName, false)
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!cols.Contains("doc_no") || !cols.Contains("id"))
            {
                continue;
            }

            var sql = $"SELECT \"id\" FROM \"{tableName}\" WHERE \"doc_no\" = @docNo"
                      + (cols.Contains("tenant_id") ? " AND \"tenant_id\" = @tenantId" : string.Empty)
                      + (cols.Contains("is_deleted") ? " AND \"is_deleted\" = 0" : string.Empty)
                      + " LIMIT 1";

            var dt = await db.Ado.GetDataTableAsync(sql, new[]
            {
                new SugarParameter("@docNo", docNo),
                new SugarParameter("@tenantId", tenantId)
            });

            if (dt.Rows.Count > 0)
            {
                return (page.Code, Convert.ToInt64(dt.Rows[0]["id"], CultureInfo.InvariantCulture));
            }
        }

        return null;
    }

    private async Task<Dictionary<(string DocPage, long DocId), PublishedDocMeta>> LoadPublishedDocMetadataAsync(
        IReadOnlyCollection<(string DocPage, long DocId)> docKeys,
        CancellationToken ct)
    {
        var result = new Dictionary<(string DocPage, long DocId), PublishedDocMeta>();
        if (docKeys.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_page", false))
        {
            return result;
        }

        var pageCodes = docKeys.Select(d => d.DocPage).Distinct().ToList();
        var pages = (await db.Queryable<LcPage>()
                .Where(p => pageCodes.Contains(p.Code))
                .ToListAsync(ct))
            .ToDictionary(p => p.Code, StringComparer.OrdinalIgnoreCase);
        var headerTables = await ResolveHeaderPhysicalTablesAsync(pages.Values.Select(p => p.Id).ToList(), ct);

        var tenantId = currentTenant.TenantId ?? 0;
        foreach (var group in docKeys.GroupBy(d => d.DocPage, StringComparer.OrdinalIgnoreCase))
        {
            var pageCode = group.Key;
            var tableName = pages.TryGetValue(pageCode, out var matchedPage)
                && headerTables.TryGetValue(matchedPage.Id, out var resolvedTable)
                ? resolvedTable
                : $"lc_{pageCode}";
            if (!SafeTableNameRegex().IsMatch(tableName) || !db.DbMaintenance.IsAnyTable(tableName, false))
            {
                continue;
            }

            var cols = db.DbMaintenance.GetColumnInfosByTableName(tableName, false)
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!cols.Contains("id"))
            {
                continue;
            }

            var selectCols = new List<string> { "\"id\"" };
            var hasDocNo = cols.Contains("doc_no");
            var hasStatus = cols.Contains("doc_status");
            var hasPartner = cols.Contains("partner_id");
            var hasCreatedAt = cols.Contains("created_at");
            if (hasDocNo) selectCols.Add("\"doc_no\"");
            if (hasStatus) selectCols.Add("\"doc_status\"");
            if (hasPartner) selectCols.Add("\"partner_id\"");
            if (hasCreatedAt) selectCols.Add("\"created_at\"");

            var ids = group.Select(x => x.DocId).Distinct().ToList();
            var parameters = new List<SugarParameter> { new("@tenantId", tenantId) };
            var placeholders = new List<string>(ids.Count);
            for (var i = 0; i < ids.Count; i++)
            {
                var pName = $"@did_{i}";
                placeholders.Add(pName);
                parameters.Add(new SugarParameter(pName, ids[i]));
            }

            var sql = $"SELECT {string.Join(", ", selectCols)} FROM \"{tableName}\" WHERE \"id\" IN ({string.Join(", ", placeholders)})"
                      + (cols.Contains("tenant_id") ? " AND \"tenant_id\" = @tenantId" : string.Empty)
                      + (cols.Contains("is_deleted") ? " AND \"is_deleted\" = 0" : string.Empty);

            var dt = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
            pages.TryGetValue(pageCode, out var page);

            foreach (DataRow row in dt.Rows)
            {
                var id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                var docNo = hasDocNo && row["doc_no"] is not null and not DBNull
                    ? Convert.ToString(row["doc_no"], CultureInfo.InvariantCulture)
                    : null;
                var docStatusText = hasStatus && row["doc_status"] is not null and not DBNull
                    ? Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture) switch
                    {
                        0 => "待确认",
                        1 => "已确认",
                        2 => "已审核",
                        3 => "已关闭",
                        _ => null
                    }
                    : null;
                long? partnerId = hasPartner && row["partner_id"] is not null and not DBNull
                    ? Convert.ToInt64(row["partner_id"], CultureInfo.InvariantCulture)
                    : null;
                DateTime? createdAt = hasCreatedAt && row["created_at"] is not null and not DBNull
                    ? Convert.ToDateTime(row["created_at"], CultureInfo.InvariantCulture)
                    : null;

                result[(pageCode, id)] = new PublishedDocMeta(page?.Name ?? pageCode, docNo, docStatusText, partnerId, createdAt);
            }
        }

        return result;
    }

    private async Task<Dictionary<long, string>> ResolveHeaderPhysicalTablesAsync(
        IReadOnlyCollection<long> pageIds,
        CancellationToken ct)
    {
        if (pageIds.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_table", false))
        {
            return [];
        }

        var tables = await db.Queryable<LcTable>()
            .Where(t => pageIds.Contains(t.PageId) && t.Role == LcTableRole.Header && !t.IsDeleted)
            .ToListAsync(ct);

        return tables
            .Where(t => !string.IsNullOrWhiteSpace(t.PhysicalName))
            .GroupBy(t => t.PageId)
            .ToDictionary(g => g.Key, g => g.First().PhysicalName);
    }

    private static bool IsRootOrderPage(string docPage)
        => docPage.Trim().ToLowerInvariant() is
            "purchase_order" or "sales_order" or "opening_stock" or "inv_opening" or "stocktake_adjust" or "inv_locks"
            or "pur_order" or "sal_order" or "oth_in_apply" or "oth_out_apply" or "stk_adjust";

    private sealed record PublishedDocMeta(
        string PageName,
        string? DocNo,
        string? DocStatusText,
        long? PartnerId,
        DateTime? CreatedAt);

    private sealed class TraceGraphBuilder(string direction)
    {
        private readonly Dictionary<string, InvTraceNodeDto> _nodes = new(StringComparer.Ordinal);
        private readonly HashSet<(string From, string To, string Label)> _edgeKeys = [];
        private readonly List<InvTraceEdgeDto> _edges = [];
        private readonly List<string> _brokenReasons = [];

        public IReadOnlyCollection<InvTraceNodeDto> Nodes => _nodes.Values;

        public void EnsureNode(InvTraceNodeDto node)
        {
            if (!_nodes.TryGetValue(node.NodeId, out var existing))
            {
                _nodes[node.NodeId] = node;
                return;
            }

            if (string.IsNullOrEmpty(existing.BrokenReason) && !string.IsNullOrEmpty(node.BrokenReason))
            {
                _nodes[node.NodeId] = new InvTraceNodeDto
                {
                    NodeId = existing.NodeId,
                    NodeType = existing.NodeType,
                    Title = existing.Title,
                    Subtitle = existing.Subtitle,
                    DocPage = existing.DocPage,
                    DocId = existing.DocId,
                    DocNo = existing.DocNo,
                    Status = existing.Status,
                    Timestamp = existing.Timestamp ?? node.Timestamp,
                    TraceId = existing.TraceId ?? node.TraceId,
                    BrokenReason = node.BrokenReason
                };
            }
        }

        public void AddDirectedEdge(string forwardFrom, string forwardTo, string label)
        {
            var (from, to) = string.Equals(direction, "backward", StringComparison.OrdinalIgnoreCase)
                ? (forwardTo, forwardFrom)
                : (forwardFrom, forwardTo);

            if (_edgeKeys.Add((from, to, label)))
            {
                _edges.Add(new InvTraceEdgeDto
                {
                    FromNodeId = from,
                    ToNodeId = to,
                    Label = label
                });
            }
        }

        public void MarkBroken(string? nodeId, string reason)
        {
            if (!string.IsNullOrWhiteSpace(reason) && !_brokenReasons.Contains(reason, StringComparer.Ordinal))
            {
                _brokenReasons.Add(reason);
            }

            if (!string.IsNullOrWhiteSpace(nodeId) && _nodes.TryGetValue(nodeId, out var existing))
            {
                _nodes[nodeId] = new InvTraceNodeDto
                {
                    NodeId = existing.NodeId,
                    NodeType = existing.NodeType,
                    Title = existing.Title,
                    Subtitle = existing.Subtitle,
                    DocPage = existing.DocPage,
                    DocId = existing.DocId,
                    DocNo = existing.DocNo,
                    Status = existing.Status,
                    Timestamp = existing.Timestamp,
                    TraceId = existing.TraceId,
                    BrokenReason = string.IsNullOrWhiteSpace(existing.BrokenReason)
                        ? reason
                        : $"{existing.BrokenReason}；{reason}"
                };
            }
        }

        public InvTraceResultDto Build()
        {
            var hasBroken = _brokenReasons.Count > 0 || _nodes.Values.Any(n => !string.IsNullOrWhiteSpace(n.BrokenReason));
            return new InvTraceResultDto
            {
                Direction = direction,
                HasBrokenLink = hasBroken,
                BrokenSummary = _brokenReasons.Count > 0 ? string.Join("；", _brokenReasons) : null,
                Nodes = _nodes.Values.ToList(),
                Edges = _edges
            };
        }
    }
}
