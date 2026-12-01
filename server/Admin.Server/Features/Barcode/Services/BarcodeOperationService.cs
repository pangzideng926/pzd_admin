using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Print;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Services;

/// <summary>
/// 条码查询与操作服务接口（批次查询、条码查询、详情、补打、作废、拆分、合并、换码）。
/// </summary>
public interface IBarcodeOperationService
{
    Task<PagedResult<BcGenerateBatchDto>> GetBatchesAsync(BarcodeBatchPageQuery query, CancellationToken ct = default);
    Task<PagedResult<BcBarcodeDto>> GetBarcodesAsync(BarcodePageQuery query, CancellationToken ct = default);
    Task<BarcodeDetailDto> GetDetailAsync(string code, CancellationToken ct = default);
    Task<BarcodeOperationResultDto> ReprintAsync(string code, BarcodeReprintRequest request, CancellationToken ct = default);
    Task RecordPrintAsync(BarcodeBatchPrintRecordRequest request, CancellationToken ct = default);
    Task<BarcodeOperationResultDto> VoidAsync(string code, BarcodeVoidRequest request, CancellationToken ct = default);
    Task<BarcodeOperationResultDto> SplitAsync(string code, BarcodeSplitRequest request, CancellationToken ct = default);
    Task<BarcodeOperationResultDto> MergeAsync(string? primaryCode, BarcodeMergeRequest request, CancellationToken ct = default);
    Task<BarcodeOperationResultDto> ReplaceAsync(string code, BarcodeReplaceRequest request, CancellationToken ct = default);
}

/// <summary>
/// 条码查询与操作服务实现。
/// </summary>
public sealed class BarcodeOperationService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ISerialNumberGenerator serialGenerator,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IEnumerable<IBarcodeReplaceStockHook>? replaceHooks = null,
    IPrintRequestService? printRequestService = null,
    TimeProvider? timeProvider = null) : IBarcodeOperationService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<BcGenerateBatchDto>> GetBatchesAsync(
        BarcodeBatchPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var batchNo = query.BatchNo?.Trim();
        var kind = string.IsNullOrWhiteSpace(query.Kind) ? null : BarcodeKinds.Normalize(query.Kind);
        var lotNo = query.LotNo?.Trim();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMaterialIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMaterialIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var sugarQuery = db.Queryable<BcGenerateBatch>()
            .WhereIF(!string.IsNullOrEmpty(batchNo), b => b.BatchNo.Contains(batchNo!))
            .WhereIF(query.MaterialId.HasValue, b => b.MaterialId == query.MaterialId!.Value)
            .WhereIF(!string.IsNullOrEmpty(kind), b => b.Kind == kind!)
            .WhereIF(!string.IsNullOrEmpty(lotNo), b => b.LotNo != null && b.LotNo.Contains(lotNo!))
            .WhereIF(query.DateFrom.HasValue, b => b.GeneratedAt >= query.DateFrom!.Value)
            .WhereIF(query.DateTo.HasValue, b => b.GeneratedAt <= query.DateTo!.Value)
            .WhereIF(!string.IsNullOrEmpty(keyword), b =>
                b.BatchNo.Contains(keyword!)
                || (b.LotNo != null && b.LotNo.Contains(keyword!))
                || (keywordMaterialIds != null && keywordMaterialIds.Contains(b.MaterialId)))
            .OrderByDescending(b => b.GeneratedAt)
            .OrderByDescending(b => b.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await BarcodeServiceHelper.MapBatchesAsync(db, items, ct);

        return new PagedResult<BcGenerateBatchDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<PagedResult<BcBarcodeDto>> GetBarcodesAsync(
        BarcodePageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var code = query.Code?.Trim();
        var lotNo = query.LotNo?.Trim();
        var kind = string.IsNullOrWhiteSpace(query.Kind) ? null : BarcodeKinds.Normalize(query.Kind);
        var flowStatus = string.IsNullOrWhiteSpace(query.FlowStatus) ? null : BarcodeFlowStatuses.Normalize(query.FlowStatus);
        var validStatus = string.IsNullOrWhiteSpace(query.ValidStatus) ? null : BarcodeValidStatuses.Normalize(query.ValidStatus);
        var qualityStatus = string.IsNullOrWhiteSpace(query.QualityStatus) ? null : BarcodeQualityStatuses.Normalize(query.QualityStatus);
        var keyword = query.Keyword?.Trim();

        var sugarQuery = db.Queryable<BcBarcode>()
            .WhereIF(!string.IsNullOrEmpty(code), b => b.Code.Contains(code!))
            .WhereIF(query.MaterialId.HasValue, b => b.MaterialId == query.MaterialId!.Value)
            .WhereIF(!string.IsNullOrEmpty(lotNo), b => b.LotNo != null && b.LotNo.Contains(lotNo!))
            .WhereIF(!string.IsNullOrEmpty(kind), b => b.Kind == kind!)
            .WhereIF(!string.IsNullOrEmpty(flowStatus), b => b.FlowStatus == flowStatus!)
            .WhereIF(!string.IsNullOrEmpty(validStatus), b => b.ValidStatus == validStatus!)
            .WhereIF(!string.IsNullOrEmpty(qualityStatus), b => b.QualityStatus == qualityStatus!)
            .WhereIF(query.WarehouseId.HasValue, b => b.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue, b => b.LocationId == query.LocationId!.Value)
            .WhereIF(query.ContainerId.HasValue, b => b.ContainerId == query.ContainerId!.Value)
            .WhereIF(query.BatchId.HasValue, b => b.GenerateBatchId == query.BatchId!.Value)
            .WhereIF(query.DateFrom.HasValue, b => b.CreatedAt >= query.DateFrom!.Value)
            .WhereIF(query.DateTo.HasValue, b => b.CreatedAt <= query.DateTo!.Value)
            .WhereIF(!string.IsNullOrEmpty(keyword), b =>
                b.Code.Contains(keyword!)
                || (b.LotNo != null && b.LotNo.Contains(keyword!)))
            .OrderByDescending(b => b.CreatedAt)
            .OrderByDescending(b => b.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await BarcodeServiceHelper.MapBarcodesAsync(db, items, ct);

        return new PagedResult<BcBarcodeDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<BarcodeDetailDto> GetDetailAsync(string code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new BizException("条码号不能为空", 400, 400);
        }

        var normalizedCode = code.Trim();
        var entity = await db.Queryable<BcBarcode>()
            .Where(b => b.Code == normalizedCode)
            .FirstAsync(ct)
            ?? throw new BizException($"条码 '{normalizedCode}' 不存在", 404, 404);

        var mapped = (await BarcodeServiceHelper.MapBarcodesAsync(db, [entity], ct))[0];

        var logs = await db.Queryable<BcBarcodeLog>()
            .Where(l => l.BarcodeId == entity.Id)
            .OrderByDescending(l => l.OccurredAt)
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        var parentRelations = await db.Queryable<BcBarcodeRelation>()
            .Where(r => r.ChildId == entity.Id)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        var childRelations = await db.Queryable<BcBarcodeRelation>()
            .Where(r => r.ParentId == entity.Id)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        var relatedIds = parentRelations.Select(r => r.ParentId)
            .Concat(childRelations.Select(r => r.ChildId))
            .Distinct()
            .ToList();

        var relatedMap = relatedIds.Count == 0
            ? []
            : (await db.Queryable<BcBarcode>()
                    .Where(b => relatedIds.Contains(b.Id))
                    .ToListAsync(ct))
                .ToDictionary(b => b.Id);

        var operatorIds = logs.Select(l => l.OperatorId)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        BarcodeHoldDto? holdDto = null;
        if (db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            var activeHold = await db.Queryable<LcHold>()
                .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode
                         && h.RecordId == entity.Id
                         && h.IsActive)
                .FirstAsync(ct);

            if (activeHold is not null)
            {
                if (activeHold.HeldBy > 0)
                {
                    operatorIds.Add(activeHold.HeldBy);
                }

                var holdUserNames = await BarcodeServiceHelper.LoadUserNamesAsync(db, operatorIds, ct);
                holdUserNames.TryGetValue(activeHold.HeldBy, out var heldByName);
                holdDto = new BarcodeHoldDto
                {
                    Id = activeHold.Id,
                    Reason = activeHold.Reason,
                    HeldBy = activeHold.HeldBy,
                    HeldByName = heldByName,
                    HeldAt = activeHold.HeldAt
                };
            }
        }

        var userNames = await BarcodeServiceHelper.LoadUserNamesAsync(db, operatorIds, ct);

        var logDtos = logs.Select(l =>
        {
            userNames.TryGetValue(l.OperatorId, out var opName);
            return new BcBarcodeLogDto
            {
                Id = l.Id,
                BarcodeId = l.BarcodeId,
                Action = l.Action,
                DocPage = l.DocPage,
                DocId = l.DocId,
                DocNo = l.DocNo,
                QtyBefore = l.QtyBefore,
                QtyDelta = l.QtyDelta,
                QtyAfter = l.QtyAfter,
                FromWarehouseId = l.FromWarehouseId,
                FromLocationId = l.FromLocationId,
                ToWarehouseId = l.ToWarehouseId,
                ToLocationId = l.ToLocationId,
                FromContainerId = l.FromContainerId,
                ToContainerId = l.ToContainerId,
                FromQualityStatus = l.FromQualityStatus,
                ToQualityStatus = l.ToQualityStatus,
                OperatorId = l.OperatorId,
                OperatorName = opName,
                OccurredAt = l.OccurredAt,
                TraceId = l.TraceId,
                Remark = l.Remark
            };
        }).ToList();

        var parents = parentRelations.Select(r =>
        {
            relatedMap.TryGetValue(r.ParentId, out var rel);
            return new BcBarcodeRelationItemDto
            {
                Id = r.Id,
                RelatedBarcodeId = r.ParentId,
                RelatedCode = rel?.Code ?? string.Empty,
                RelatedKind = rel?.Kind ?? string.Empty,
                RelatedLotNo = rel?.LotNo,
                RelatedQty = rel?.Qty ?? 0m,
                RelatedFlowStatus = rel?.FlowStatus ?? string.Empty,
                RelatedValidStatus = rel?.ValidStatus ?? string.Empty,
                Type = r.Type,
                Qty = r.Qty,
                OperatorId = r.OperatorId,
                OccurredAt = r.OccurredAt,
                TraceId = r.TraceId
            };
        }).ToList();

        var children = childRelations.Select(r =>
        {
            relatedMap.TryGetValue(r.ChildId, out var rel);
            return new BcBarcodeRelationItemDto
            {
                Id = r.Id,
                RelatedBarcodeId = r.ChildId,
                RelatedCode = rel?.Code ?? string.Empty,
                RelatedKind = rel?.Kind ?? string.Empty,
                RelatedLotNo = rel?.LotNo,
                RelatedQty = rel?.Qty ?? 0m,
                RelatedFlowStatus = rel?.FlowStatus ?? string.Empty,
                RelatedValidStatus = rel?.ValidStatus ?? string.Empty,
                Type = r.Type,
                Qty = r.Qty,
                OperatorId = r.OperatorId,
                OccurredAt = r.OccurredAt,
                TraceId = r.TraceId
            };
        }).ToList();

        var docLinks = BuildDocLinks(entity, logs);

        return new BarcodeDetailDto
        {
            Barcode = mapped,
            Logs = logDtos,
            Parents = parents,
            Children = children,
            Hold = holdDto,
            DocLinks = docLinks
        };
    }

    public async Task<BarcodeOperationResultDto> ReprintAsync(
        string code,
        BarcodeReprintRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Copies < 1)
        {
            throw new BizException("补打份数不能小于 1", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();
        var normalizedCode = RequireCode(code);

        return await ExecuteWithIdempotencyAsync(
            tenantId,
            userId,
            "reprint",
            request.IdempotencyKey,
            request.BizDedupKey,
            async (now, traceId) =>
            {
                var barcode = await RequireAndLockBarcodeByCodeAsync(normalizedCode, ct);

                if (!string.Equals(barcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{barcode.Code}」已作废，不能补打", 422, 422);
                }

                // Spec §10.4：被挂起的条码允许补打，不改变条码号、流转状态与质量状态
                barcode.PrintCount += request.Copies;
                barcode.LastPrintedAt = now;
                barcode.UpdatedBy = userId;
                barcode.UpdatedAt = now;

                await db.Updateable(barcode)
                    .UpdateColumns(b => new { b.PrintCount, b.LastPrintedAt, b.UpdatedBy, b.UpdatedAt })
                    .ExecuteCommandAsync(ct);

                PrintRequestDto? printDto = null;
                if (!string.IsNullOrWhiteSpace(request.TemplateCode) && printRequestService is not null)
                {
                    printDto = await printRequestService.SubmitAsync(new PrintRequestSubmitRequest
                    {
                        RequestId = string.IsNullOrWhiteSpace(request.RequestId)
                            ? $"bc-reprint-{barcode.Id}-{Guid.NewGuid():N}"
                            : request.RequestId.Trim(),
                        TemplateCode = request.TemplateCode.Trim(),
                        BizType = BarcodePageCodes.PrintBizType,
                        BizIds = [barcode.Code],
                        Copies = request.Copies,
                        Terminal = string.IsNullOrWhiteSpace(request.Terminal) ? PrintTerminals.Browser : request.Terminal.Trim(),
                        Printer = request.Printer,
                        IsReprint = true
                    }, ct);
                }

                await db.Insertable(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcode.Id,
                    Action = BarcodeActions.Reprint,
                    QtyBefore = barcode.Qty,
                    QtyDelta = 0m,
                    QtyAfter = barcode.Qty,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim()
                }).ExecuteCommandAsync(ct);

                var mapped = (await BarcodeServiceHelper.MapBarcodesAsync(db, [barcode], ct))[0];
                return new BarcodeOperationResultDto
                {
                    Barcode = mapped,
                    AffectedBarcodes = [mapped],
                    PrintRequest = printDto,
                    Duplicated = false
                };
            },
            ct);
    }

    public async Task RecordPrintAsync(BarcodeBatchPrintRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Copies < 1)
        {
            throw new BizException("打印份数不能小于 1", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();
        var targetIds = request.BarcodeIds?.Where(id => id > 0).Distinct().ToList() ?? [];
        var targetCodes = request.Codes?.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList() ?? [];

        if (targetIds.Count == 0 && targetCodes.Count == 0)
        {
            return;
        }

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var barcodes = await db.Queryable<BcBarcode>()
                .WhereIF(targetIds.Count > 0 && targetCodes.Count == 0, b => targetIds.Contains(b.Id))
                .WhereIF(targetCodes.Count > 0 && targetIds.Count == 0, b => targetCodes.Contains(b.Code))
                .WhereIF(targetIds.Count > 0 && targetCodes.Count > 0, b => targetIds.Contains(b.Id) || targetCodes.Contains(b.Code))
                .OrderBy(b => b.Id)
                .ToListAsync(ct);

            if (barcodes.Count == 0)
            {
                return;
            }

            await dbLockManager.LockRowsAsync(db, "bc_barcode", barcodes.Select(b => b.Id), ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var logs = new List<BcBarcodeLog>(barcodes.Count);

            foreach (var barcode in barcodes)
            {
                if (!string.Equals(barcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{barcode.Code}」已作废，不能记录打印", 422, 422);
                }

                barcode.PrintCount += request.Copies;
                barcode.LastPrintedAt = now;
                barcode.UpdatedBy = userId;
                barcode.UpdatedAt = now;

                await db.Updateable(barcode)
                    .UpdateColumns(b => new { b.PrintCount, b.LastPrintedAt, b.UpdatedBy, b.UpdatedAt })
                    .ExecuteCommandAsync(ct);

                logs.Add(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcode.Id,
                    Action = BarcodeActions.Print,
                    DocPage = string.IsNullOrWhiteSpace(request.DocPage) ? null : request.DocPage.Trim(),
                    DocId = request.DocId,
                    DocNo = string.IsNullOrWhiteSpace(request.DocNo) ? null : request.DocNo.Trim(),
                    QtyBefore = barcode.Qty,
                    QtyDelta = 0m,
                    QtyAfter = barcode.Qty,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim()
                });
            }

            foreach (var chunk in logs.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }
        }, ct);
    }

    public async Task<BarcodeOperationResultDto> VoidAsync(
        string code,
        BarcodeVoidRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (tenantId, userId) = ResolveActor();
        var normalizedCode = RequireCode(code);

        return await ExecuteWithIdempotencyAsync(
            tenantId,
            userId,
            "void",
            request.IdempotencyKey,
            request.BizDedupKey,
            async (now, traceId) =>
            {
                var barcode = await RequireAndLockBarcodeByCodeAsync(normalizedCode, ct);
                await EnsureNotHeldAsync([barcode], ct);

                if (string.Equals(barcode.ValidStatus, BarcodeValidStatuses.Void, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{barcode.Code}」已作废，不能重复作废", 422, 422);
                }

                var flow = BarcodeFlowStatuses.Normalize(barcode.FlowStatus);
                if (flow is not (BarcodeFlowStatuses.Created or BarcodeFlowStatuses.Issued))
                {
                    throw new BizException("在库、暂收或途中的条码不能直接作废", 422, 422);
                }

                // Spec §10.1：作废不是流转状态，作废后保留最后的流转状态供追溯
                barcode.ValidStatus = BarcodeValidStatuses.Void;
                barcode.UpdatedBy = userId;
                barcode.UpdatedAt = now;

                await db.Updateable(barcode)
                    .UpdateColumns(b => new { b.ValidStatus, b.UpdatedBy, b.UpdatedAt })
                    .ExecuteCommandAsync(ct);

                var remark = string.IsNullOrWhiteSpace(request.Reason)
                    ? (string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim())
                    : request.Reason.Trim();

                await db.Insertable(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcode.Id,
                    Action = BarcodeActions.Void,
                    QtyBefore = barcode.Qty,
                    QtyDelta = 0m,
                    QtyAfter = barcode.Qty,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = remark
                }).ExecuteCommandAsync(ct);

                var mapped = (await BarcodeServiceHelper.MapBarcodesAsync(db, [barcode], ct))[0];
                return new BarcodeOperationResultDto
                {
                    Barcode = mapped,
                    AffectedBarcodes = [mapped],
                    Duplicated = false
                };
            },
            ct);
    }

    public async Task<BarcodeOperationResultDto> SplitAsync(
        string code,
        BarcodeSplitRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (tenantId, userId) = ResolveActor();
        var normalizedCode = RequireCode(code);

        return await ExecuteWithIdempotencyAsync(
            tenantId,
            userId,
            "split",
            request.IdempotencyKey,
            request.BizDedupKey,
            async (now, traceId) =>
            {
                var barcode = await RequireAndLockBarcodeByCodeAsync(normalizedCode, ct);
                await EnsureNotHeldAsync([barcode], ct);

                if (!string.Equals(barcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{barcode.Code}」已作废，不能拆分", 422, 422);
                }

                if (!string.Equals(barcode.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException("仅批号码支持拆分操作", 422, 422);
                }

                if (request.SplitQty <= 0m || request.SplitQty >= barcode.Qty)
                {
                    throw new BizException("拆分数量必须大于 0 且小于原条码数量", 422, 422);
                }

                if (barcode.UomId.HasValue)
                {
                    var uom = await db.Queryable<MdUom>()
                        .Where(u => u.Id == barcode.UomId.Value)
                        .FirstAsync(ct);
                    if (uom is not null)
                    {
                        BarcodeServiceHelper.EnsureQuantityPrecision(request.SplitQty, Math.Clamp(uom.Precision, 0, 6), "拆分数量");
                    }
                }

                var newCode = await serialGenerator.NextAsync(
                    tenantId,
                    BarcodeSerialRuleCodes.LotBarcode,
                    fallbackPattern: BarcodeSerialRuleCodes.DefaultLotPattern,
                    ct: ct);

                var oldQty = barcode.Qty;
                barcode.Qty = oldQty - request.SplitQty;
                barcode.UpdatedBy = userId;
                barcode.UpdatedAt = now;

                await db.Updateable(barcode)
                    .UpdateColumns(b => new { b.Qty, b.UpdatedBy, b.UpdatedAt })
                    .ExecuteCommandAsync(ct);

                var childId = SnowFlakeSingle.Instance.NextId();
                var child = new BcBarcode
                {
                    Id = childId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = newCode,
                    Kind = BarcodeKinds.Lot,
                    MaterialId = barcode.MaterialId,
                    LotNo = barcode.LotNo,
                    Qty = request.SplitQty,
                    UomId = barcode.UomId,
                    FlowStatus = barcode.FlowStatus,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = barcode.QualityStatus,
                    WarehouseId = barcode.WarehouseId,
                    LocationId = barcode.LocationId,
                    // Spec §10.4：拆分产生的新条码默认不在任何容器里
                    ContainerId = null,
                    ProduceDate = barcode.ProduceDate,
                    ExpireDate = barcode.ExpireDate,
                    InDate = barcode.InDate,
                    GenerateBatchId = barcode.GenerateBatchId,
                    SourcePage = barcode.SourcePage,
                    SourceId = barcode.SourceId,
                    SourceLineId = barcode.SourceLineId,
                    PrintCount = 0,
                    LastPrintedAt = null
                };

                await db.Insertable(child).ExecuteCommandAsync(ct);

                await db.Insertable(new BcBarcodeRelation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    ParentId = barcode.Id,
                    ChildId = childId,
                    Type = BarcodeRelationTypes.Split,
                    Qty = request.SplitQty,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId
                }).ExecuteCommandAsync(ct);

                var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();
                await db.Insertable(new List<BcBarcodeLog>
                {
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        BarcodeId = barcode.Id,
                        Action = BarcodeActions.Split,
                        QtyBefore = oldQty,
                        QtyDelta = -request.SplitQty,
                        QtyAfter = barcode.Qty,
                        FromWarehouseId = barcode.WarehouseId,
                        FromLocationId = barcode.LocationId,
                        ToWarehouseId = barcode.WarehouseId,
                        ToLocationId = barcode.LocationId,
                        FromContainerId = barcode.ContainerId,
                        ToContainerId = barcode.ContainerId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = remark
                    },
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        BarcodeId = childId,
                        Action = BarcodeActions.Split,
                        QtyBefore = 0m,
                        QtyDelta = request.SplitQty,
                        QtyAfter = child.Qty,
                        ToWarehouseId = child.WarehouseId,
                        ToLocationId = child.LocationId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = remark
                    }
                }).ExecuteCommandAsync(ct);

                var mappedList = await BarcodeServiceHelper.MapBarcodesAsync(db, [barcode, child], ct);
                return new BarcodeOperationResultDto
                {
                    Barcode = mappedList[1],
                    AffectedBarcodes = mappedList,
                    Duplicated = false
                };
            },
            ct);
    }

    public async Task<BarcodeOperationResultDto> MergeAsync(
        string? primaryCode,
        BarcodeMergeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (tenantId, userId) = ResolveActor();

        var distinctCodes = new List<string>();
        var codeSet = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(primaryCode) && codeSet.Add(primaryCode.Trim()))
        {
            distinctCodes.Add(primaryCode.Trim());
        }

        if (request.Codes is not null)
        {
            foreach (var c in request.Codes)
            {
                if (!string.IsNullOrWhiteSpace(c) && codeSet.Add(c.Trim()))
                {
                    distinctCodes.Add(c.Trim());
                }
            }
        }

        return await ExecuteWithIdempotencyAsync(
            tenantId,
            userId,
            "merge",
            request.IdempotencyKey,
            request.BizDedupKey,
            async (now, traceId) =>
            {
                List<BcBarcode> sources;
                if (distinctCodes.Count > 0)
                {
                    sources = await db.Queryable<BcBarcode>()
                        .Where(b => distinctCodes.Contains(b.Code))
                        .ToListAsync(ct);

                    var foundCodes = sources.Select(s => s.Code).ToHashSet(StringComparer.Ordinal);
                    var missingCode = distinctCodes.FirstOrDefault(c => !foundCodes.Contains(c));
                    if (missingCode is not null)
                    {
                        throw new BizException($"条码 '{missingCode}' 不存在", 404, 404);
                    }
                }
                else if (request.BarcodeIds is { Count: > 0 })
                {
                    var distinctIds = request.BarcodeIds.Distinct().ToList();
                    sources = await db.Queryable<BcBarcode>()
                        .Where(b => distinctIds.Contains(b.Id))
                        .ToListAsync(ct);

                    if (sources.Count != distinctIds.Count)
                    {
                        throw new BizException("部分待合并条码不存在", 404, 404);
                    }
                }
                else
                {
                    throw new BizException("合并至少需要 2 个不同的批号码", 422, 422);
                }

                if (sources.Count < 2)
                {
                    throw new BizException("合并至少需要 2 个不同的批号码", 422, 422);
                }

                sources = sources.OrderBy(s => s.Id).ToList();
                await dbLockManager.LockRowsAsync(db, "bc_barcode", sources.Select(s => s.Id), ct);
                await EnsureNotHeldAsync(sources, ct);

                foreach (var src in sources)
                {
                    if (!string.Equals(src.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new BizException($"条码「{src.Code}」已作废，不能合并", 422, 422);
                    }

                    if (!string.Equals(src.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new BizException($"条码「{src.Code}」不是批号码，不能合并", 422, 422);
                    }
                }

                var anchor = sources[0];
                foreach (var src in sources.Skip(1))
                {
                    if (src.MaterialId != anchor.MaterialId
                        || !string.Equals(src.LotNo, anchor.LotNo, StringComparison.Ordinal)
                        || !string.Equals(src.FlowStatus, anchor.FlowStatus, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(src.QualityStatus, anchor.QualityStatus, StringComparison.OrdinalIgnoreCase)
                        || src.WarehouseId != anchor.WarehouseId
                        || src.LocationId != anchor.LocationId
                        || src.UomId != anchor.UomId
                        || src.ContainerId != anchor.ContainerId)
                    {
                        throw new BizException(
                            "合并条码的物料、批号、流转状态、质量状态、仓位、单位及容器归属必须完全一致",
                            422,
                            422);
                    }
                }

                var newCode = await serialGenerator.NextAsync(
                    tenantId,
                    BarcodeSerialRuleCodes.LotBarcode,
                    fallbackPattern: BarcodeSerialRuleCodes.DefaultLotPattern,
                    ct: ct);

                var mergedId = SnowFlakeSingle.Instance.NextId();
                var totalQty = sources.Sum(s => s.Qty);
                var minInDate = sources.Where(s => s.InDate.HasValue).Select(s => s.InDate!.Value).DefaultIfEmpty().Min();
                var hasInDate = sources.Any(s => s.InDate.HasValue);

                var merged = new BcBarcode
                {
                    Id = mergedId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = newCode,
                    Kind = BarcodeKinds.Lot,
                    MaterialId = anchor.MaterialId,
                    LotNo = anchor.LotNo,
                    Qty = totalQty,
                    UomId = anchor.UomId,
                    FlowStatus = anchor.FlowStatus,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = anchor.QualityStatus,
                    WarehouseId = anchor.WarehouseId,
                    LocationId = anchor.LocationId,
                    ContainerId = anchor.ContainerId,
                    ProduceDate = sources.All(s => s.ProduceDate == anchor.ProduceDate) ? anchor.ProduceDate : null,
                    ExpireDate = sources.All(s => s.ExpireDate == anchor.ExpireDate) ? anchor.ExpireDate : null,
                    InDate = hasInDate ? minInDate : null,
                    GenerateBatchId = sources.All(s => s.GenerateBatchId == anchor.GenerateBatchId) ? anchor.GenerateBatchId : null,
                    SourcePage = anchor.SourcePage,
                    SourceId = anchor.SourceId,
                    SourceLineId = anchor.SourceLineId,
                    PrintCount = 0,
                    LastPrintedAt = null
                };

                await db.Insertable(merged).ExecuteCommandAsync(ct);

                var relations = new List<BcBarcodeRelation>(sources.Count);
                var logs = new List<BcBarcodeLog>(sources.Count + 1);
                var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

                foreach (var src in sources)
                {
                    src.ValidStatus = BarcodeValidStatuses.Void;
                    src.UpdatedBy = userId;
                    src.UpdatedAt = now;

                    await db.Updateable(src)
                        .UpdateColumns(b => new { b.ValidStatus, b.UpdatedBy, b.UpdatedAt })
                        .ExecuteCommandAsync(ct);

                    relations.Add(new BcBarcodeRelation
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        ParentId = src.Id,
                        ChildId = mergedId,
                        Type = BarcodeRelationTypes.Merge,
                        Qty = src.Qty,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId
                    });

                    logs.Add(new BcBarcodeLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        BarcodeId = src.Id,
                        Action = BarcodeActions.Merge,
                        QtyBefore = src.Qty,
                        QtyDelta = -src.Qty,
                        QtyAfter = 0m,
                        FromWarehouseId = src.WarehouseId,
                        FromLocationId = src.LocationId,
                        FromContainerId = src.ContainerId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = remark
                    });
                }

                logs.Add(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = mergedId,
                    Action = BarcodeActions.Merge,
                    QtyBefore = 0m,
                    QtyDelta = totalQty,
                    QtyAfter = totalQty,
                    ToWarehouseId = merged.WarehouseId,
                    ToLocationId = merged.LocationId,
                    ToContainerId = merged.ContainerId,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = remark
                });

                foreach (var chunk in relations.Chunk(50))
                {
                    await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
                }

                foreach (var chunk in logs.Chunk(30))
                {
                    await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
                }

                var affected = await BarcodeServiceHelper.MapBarcodesAsync(db, [.. sources, merged], ct);
                return new BarcodeOperationResultDto
                {
                    Barcode = affected[^1],
                    AffectedBarcodes = affected,
                    Duplicated = false
                };
            },
            ct);
    }

    public async Task<BarcodeOperationResultDto> ReplaceAsync(
        string code,
        BarcodeReplaceRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (tenantId, userId) = ResolveActor();
        var normalizedCode = RequireCode(code);

        return await ExecuteWithIdempotencyAsync(
            tenantId,
            userId,
            "replace",
            request.IdempotencyKey,
            request.BizDedupKey,
            async (now, traceId) =>
            {
                var oldBarcode = await RequireAndLockBarcodeByCodeAsync(normalizedCode, ct);
                await EnsureNotHeldAsync([oldBarcode], ct);

                if (!string.Equals(oldBarcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{oldBarcode.Code}」已作废，不能换码", 422, 422);
                }

                if (string.Equals(oldBarcode.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException("容器码不支持直接换码操作", 422, 422);
                }

                var isUnit = string.Equals(oldBarcode.Kind, BarcodeKinds.Unit, StringComparison.OrdinalIgnoreCase);
                var ruleCode = string.IsNullOrWhiteSpace(request.TargetRuleCode)
                    ? (isUnit ? BarcodeSerialRuleCodes.UnitBarcode : BarcodeSerialRuleCodes.LotBarcode)
                    : request.TargetRuleCode.Trim();
                var fallbackPattern = isUnit
                    ? BarcodeSerialRuleCodes.DefaultUnitPattern
                    : BarcodeSerialRuleCodes.DefaultLotPattern;

                var newCode = await serialGenerator.NextAsync(
                    tenantId,
                    ruleCode,
                    fallbackPattern: fallbackPattern,
                    ct: ct);

                var newBarcodeId = SnowFlakeSingle.Instance.NextId();
                var newBarcode = new BcBarcode
                {
                    Id = newBarcodeId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = newCode,
                    Kind = oldBarcode.Kind,
                    MaterialId = oldBarcode.MaterialId,
                    LotNo = oldBarcode.LotNo,
                    Qty = oldBarcode.Qty,
                    UomId = oldBarcode.UomId,
                    FlowStatus = oldBarcode.FlowStatus,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = oldBarcode.QualityStatus,
                    WarehouseId = oldBarcode.WarehouseId,
                    LocationId = oldBarcode.LocationId,
                    ContainerId = oldBarcode.ContainerId,
                    ProduceDate = oldBarcode.ProduceDate,
                    ExpireDate = oldBarcode.ExpireDate,
                    InDate = oldBarcode.InDate,
                    GenerateBatchId = oldBarcode.GenerateBatchId,
                    SourcePage = oldBarcode.SourcePage,
                    SourceId = oldBarcode.SourceId,
                    SourceLineId = oldBarcode.SourceLineId,
                    PrintCount = 0,
                    LastPrintedAt = null
                };

                await db.Insertable(newBarcode).ExecuteCommandAsync(ct);

                // 旧码置 void，保留原 FlowStatus 供追溯
                oldBarcode.ValidStatus = BarcodeValidStatuses.Void;
                oldBarcode.UpdatedBy = userId;
                oldBarcode.UpdatedAt = now;

                await db.Updateable(oldBarcode)
                    .UpdateColumns(b => new { b.ValidStatus, b.UpdatedBy, b.UpdatedAt })
                    .ExecuteCommandAsync(ct);

                await db.Insertable(new BcBarcodeRelation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    ParentId = oldBarcode.Id,
                    ChildId = newBarcodeId,
                    Type = BarcodeRelationTypes.Replace,
                    Qty = oldBarcode.Qty,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId
                }).ExecuteCommandAsync(ct);

                var remark = string.IsNullOrWhiteSpace(request.Reason)
                    ? (string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim())
                    : request.Reason.Trim();

                await db.Insertable(new List<BcBarcodeLog>
                {
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        BarcodeId = oldBarcode.Id,
                        Action = BarcodeActions.Replace,
                        QtyBefore = oldBarcode.Qty,
                        QtyDelta = 0m,
                        QtyAfter = oldBarcode.Qty,
                        FromWarehouseId = oldBarcode.WarehouseId,
                        FromLocationId = oldBarcode.LocationId,
                        FromContainerId = oldBarcode.ContainerId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = remark
                    },
                    new()
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        BarcodeId = newBarcodeId,
                        Action = BarcodeActions.Replace,
                        QtyBefore = oldBarcode.Qty,
                        QtyDelta = 0m,
                        QtyAfter = newBarcode.Qty,
                        ToWarehouseId = newBarcode.WarehouseId,
                        ToLocationId = newBarcode.LocationId,
                        ToContainerId = newBarcode.ContainerId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = remark
                    }
                }).ExecuteCommandAsync(ct);

                if (replaceHooks is not null)
                {
                    var hookCtx = new BarcodeReplaceContext(
                        tenantId,
                        oldBarcode.Id,
                        oldBarcode.Code,
                        newBarcodeId,
                        newBarcode.Code,
                        oldBarcode.MaterialId,
                        oldBarcode.LotNo,
                        oldBarcode.Qty,
                        oldBarcode.WarehouseId,
                        oldBarcode.LocationId,
                        oldBarcode.ContainerId,
                        userId,
                        now,
                        traceId);

                    foreach (var hook in replaceHooks)
                    {
                        await hook.OnBarcodeReplacedAsync(hookCtx, ct);
                    }
                }

                var affected = await BarcodeServiceHelper.MapBarcodesAsync(db, [oldBarcode, newBarcode], ct);
                return new BarcodeOperationResultDto
                {
                    Barcode = affected[1],
                    AffectedBarcodes = affected,
                    Duplicated = false
                };
            },
            ct);
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);

    private static string RequireCode(string code)
        => string.IsNullOrWhiteSpace(code)
            ? throw new BizException("条码号不能为空", 400, 400)
            : code.Trim();

    private async Task<BcBarcode> RequireAndLockBarcodeByCodeAsync(string normalizedCode, CancellationToken ct)
    {
        var barcode = await db.Queryable<BcBarcode>()
            .Where(b => b.Code == normalizedCode)
            .FirstAsync(ct)
            ?? throw new BizException($"条码 '{normalizedCode}' 不存在", 404, 404);

        await dbLockManager.LockRowsAsync(db, "bc_barcode", [barcode.Id], ct);

        return await db.Queryable<BcBarcode>()
            .Where(b => b.Id == barcode.Id)
            .FirstAsync(ct)
            ?? throw new BizException($"条码 '{normalizedCode}' 不存在", 404, 404);
    }

    private async Task EnsureNotHeldAsync(IReadOnlyCollection<BcBarcode> barcodes, CancellationToken ct)
    {
        if (barcodes.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            return;
        }

        var ids = barcodes.Select(b => b.Id).Distinct().ToList();
        var activeHold = await db.Queryable<LcHold>()
            .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode
                     && ids.Contains(h.RecordId)
                     && h.IsActive)
            .FirstAsync(ct);

        if (activeHold is not null)
        {
            var heldCode = barcodes.FirstOrDefault(b => b.Id == activeHold.RecordId)?.Code ?? activeHold.RecordId.ToString();
            throw new BizException($"条码「{heldCode}」已挂起，不允许执行当前操作（原因：{activeHold.Reason}）", 422, 422);
        }
    }

    private async Task<BarcodeOperationResultDto> ExecuteWithIdempotencyAsync(
        long tenantId,
        long userId,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        Func<DateTime, string?, Task<BarcodeOperationResultDto>> action,
        CancellationToken ct)
    {
        var preReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<BarcodeOperationResultDto>(
            db,
            tenantId,
            userId,
            BarcodePageCodes.Barcode,
            commandType,
            idempotencyKey,
            bizDedupKey,
            _timeProvider.GetUtcNow().UtcDateTime,
            ct);
        if (preReplay is not null)
        {
            return new BarcodeOperationResultDto
            {
                Barcode = preReplay.Barcode,
                AffectedBarcodes = preReplay.AffectedBarcodes,
                PrintRequest = preReplay.PrintRequest,
                Duplicated = true
            };
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<BarcodeOperationResultDto>(
                db,
                tenantId,
                userId,
                BarcodePageCodes.Barcode,
                commandType,
                idempotencyKey,
                bizDedupKey,
                _timeProvider.GetUtcNow().UtcDateTime,
                ct);
            if (lockedReplay is not null)
            {
                return new BarcodeOperationResultDto
                {
                    Barcode = lockedReplay.Barcode,
                    AffectedBarcodes = lockedReplay.AffectedBarcodes,
                    PrintRequest = lockedReplay.PrintRequest,
                    Duplicated = true
                };
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var result = await action(now, traceId);

            await BarcodeServiceHelper.SaveIdempotentSnapshotAsync(
                db,
                tenantId,
                userId,
                BarcodePageCodes.Barcode,
                commandType,
                idempotencyKey,
                bizDedupKey,
                result,
                now,
                ct);

            return result;
        }, ct);
    }

    private static List<BarcodeDocLinkDto> BuildDocLinks(BcBarcode barcode, IReadOnlyList<BcBarcodeLog> logs)
    {
        var seen = new HashSet<(string Page, long Id)>();
        var list = new List<BarcodeDocLinkDto>();

        if (!string.IsNullOrWhiteSpace(barcode.SourcePage) && barcode.SourceId is > 0)
        {
            var key = (barcode.SourcePage.Trim(), barcode.SourceId.Value);
            if (seen.Add(key))
            {
                list.Add(new BarcodeDocLinkDto
                {
                    DocPage = key.Item1,
                    DocId = key.Item2,
                    Action = BarcodeActions.Generate,
                    OccurredAt = barcode.CreatedAt
                });
            }
        }

        foreach (var log in logs)
        {
            if (string.IsNullOrWhiteSpace(log.DocPage) || log.DocId is not > 0)
            {
                continue;
            }

            var key = (log.DocPage.Trim(), log.DocId.Value);
            if (seen.Add(key))
            {
                list.Add(new BarcodeDocLinkDto
                {
                    DocPage = key.Item1,
                    DocId = key.Item2,
                    DocNo = log.DocNo,
                    Action = log.Action,
                    OccurredAt = log.OccurredAt
                });
            }
        }

        return list;
    }
}

/// <summary>
/// 条码服务内部共享的精度校验、幂等重放与 DTO 装配辅助类。
/// </summary>
internal static class BarcodeServiceHelper
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public static void EnsureQuantityPrecision(decimal value, int precision, string fieldLabel)
    {
        if (Math.Round(value, precision, MidpointRounding.AwayFromZero) != value)
        {
            throw new BizException($"{fieldLabel}小数位数不能超过计量单位精度（{precision} 位）", 422, 422);
        }
    }

    public static async Task<T?> TryReplayIdempotentAsync<T>(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        string pageCode,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        DateTime now,
        CancellationToken ct)
        where T : class
    {
        var key = idempotencyKey?.Trim();
        var dedup = bizDedupKey?.Trim();
        if ((string.IsNullOrEmpty(key) && string.IsNullOrEmpty(dedup))
            || !db.DbMaintenance.IsAnyTable("lc_command_request", false))
        {
            return null;
        }

        LcCommandRequest? existing = null;
        if (!string.IsNullOrEmpty(key))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && r.UserId == userId && r.IdempotencyKey == key && r.ExpireAt > now)
                .FirstAsync(ct);
        }

        if (existing is null && !string.IsNullOrEmpty(dedup))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId && r.PageCode == pageCode
                         && r.CommandType == commandType && r.BizDedupKey == dedup && r.ExpireAt > now)
                .FirstAsync(ct);
        }

        if (existing is null || string.IsNullOrWhiteSpace(existing.ResultJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(existing.ResultJson, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task SaveIdempotentSnapshotAsync(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        string pageCode,
        string commandType,
        string? idempotencyKey,
        string? bizDedupKey,
        object resultObj,
        DateTime now,
        CancellationToken ct)
    {
        var key = idempotencyKey?.Trim();
        var dedup = bizDedupKey?.Trim();
        if ((string.IsNullOrEmpty(key) && string.IsNullOrEmpty(dedup))
            || !db.DbMaintenance.IsAnyTable("lc_command_request", false))
        {
            return;
        }

        var effectiveKey = string.IsNullOrEmpty(key) ? $"biz:{pageCode}:{commandType}:{dedup}" : key;

        await db.Deleteable<LcCommandRequest>()
            .Where(r => r.TenantId == tenantId && r.UserId == userId && r.IdempotencyKey == effectiveKey && r.ExpireAt <= now)
            .ExecuteCommandAsync(ct);

        await db.Insertable(new LcCommandRequest
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            IdempotencyKey = effectiveKey,
            UserId = userId,
            PageCode = pageCode,
            CommandType = commandType,
            BizDedupKey = dedup,
            ResultJson = JsonSerializer.Serialize(resultObj, JsonOptions),
            HttpStatusCode = 200,
            ExpireAt = now.AddHours(24)
        }).ExecuteCommandAsync(ct);
    }

    public static async Task<IReadOnlyList<BcGenerateBatchDto>> MapBatchesAsync(
        ISqlSugarClient db,
        IReadOnlyList<BcGenerateBatch> batches,
        CancellationToken ct)
    {
        if (batches.Count == 0)
        {
            return [];
        }

        var materialIds = batches.Select(b => b.MaterialId).Where(id => id > 0).Distinct().ToList();
        var uomIds = batches.Select(b => b.UomId).Where(id => id > 0).Distinct().ToList();
        var userIds = batches.Select(b => b.GeneratedBy).Where(id => id > 0).Distinct().ToList();
        var batchIds = batches.Select(b => b.Id).Distinct().ToList();

        var materials = materialIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>()
                    .Where(m => materialIds.Contains(m.Id))
                    .Select(m => new { m.Id, m.Code, m.Name })
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var uoms = uomIds.Count == 0
            ? []
            : (await db.Queryable<MdUom>()
                    .Where(u => uomIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Code, u.Name })
                    .ToListAsync(ct))
                .ToDictionary(u => u.Id);

        var userNames = await LoadUserNamesAsync(db, userIds, ct);

        var printedCounts = new Dictionary<long, int>();
        if (batchIds.Count > 0)
        {
            var printedBarcodes = await db.Queryable<BcBarcode>()
                .Where(b => b.GenerateBatchId.HasValue && batchIds.Contains(b.GenerateBatchId.Value) && b.PrintCount > 0)
                .Select(b => b.GenerateBatchId!.Value)
                .ToListAsync(ct);

            foreach (var bid in printedBarcodes)
            {
                printedCounts[bid] = printedCounts.TryGetValue(bid, out var cnt) ? cnt + 1 : 1;
            }
        }

        return batches.Select(b =>
        {
            materials.TryGetValue(b.MaterialId, out var mat);
            uoms.TryGetValue(b.UomId, out var uom);
            userNames.TryGetValue(b.GeneratedBy, out var genByName);

            return new BcGenerateBatchDto
            {
                Id = b.Id,
                BatchNo = b.BatchNo,
                MaterialId = b.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                Kind = b.Kind,
                LotNo = b.LotNo,
                TotalQty = b.TotalQty,
                PerPackQty = b.PerPackQty,
                PackCount = b.PackCount,
                UomId = b.UomId,
                UomCode = uom?.Code,
                UomName = uom?.Name,
                ProduceDate = b.ProduceDate,
                ExpireDate = b.ExpireDate,
                SourcePage = b.SourcePage,
                SourceId = b.SourceId,
                SourceLineId = b.SourceLineId,
                GeneratedBy = b.GeneratedBy,
                GeneratedByName = genByName,
                GeneratedAt = b.GeneratedAt,
                PrintedCount = printedCounts.TryGetValue(b.Id, out var printed) ? printed : 0,
                TraceId = b.TraceId,
                Remark = b.Remark
            };
        }).ToList();
    }

    public static async Task<IReadOnlyList<BcBarcodeDto>> MapBarcodesAsync(
        ISqlSugarClient db,
        IReadOnlyList<BcBarcode> barcodes,
        CancellationToken ct)
    {
        if (barcodes.Count == 0)
        {
            return [];
        }

        var barcodeIds = barcodes.Select(b => b.Id).Distinct().ToList();
        var materialIds = barcodes.Where(b => b.MaterialId.HasValue).Select(b => b.MaterialId!.Value).Distinct().ToList();
        var uomIds = barcodes.Where(b => b.UomId.HasValue).Select(b => b.UomId!.Value).Distinct().ToList();
        var warehouseIds = barcodes.Where(b => b.WarehouseId.HasValue).Select(b => b.WarehouseId!.Value).Distinct().ToList();
        var locationIds = barcodes.Where(b => b.LocationId.HasValue).Select(b => b.LocationId!.Value).Distinct().ToList();
        var containerIds = barcodes.Where(b => b.ContainerId.HasValue).Select(b => b.ContainerId!.Value).Distinct().ToList();
        var batchIds = barcodes.Where(b => b.GenerateBatchId.HasValue).Select(b => b.GenerateBatchId!.Value).Distinct().ToList();

        var materials = materialIds.Count == 0
            ? []
            : (await db.Queryable<MdMaterial>()
                    .Where(m => materialIds.Contains(m.Id))
                    .Select(m => new { m.Id, m.Code, m.Name, m.Spec })
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var uoms = uomIds.Count == 0
            ? []
            : (await db.Queryable<MdUom>()
                    .Where(u => uomIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Code, u.Name })
                    .ToListAsync(ct))
                .ToDictionary(u => u.Id);

        var warehouses = warehouseIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>()
                    .Where(w => warehouseIds.Contains(w.Id))
                    .Select(w => new { w.Id, w.Code, w.Name })
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var locations = locationIds.Count == 0
            ? []
            : (await db.Queryable<MdLocation>()
                    .Where(l => locationIds.Contains(l.Id))
                    .Select(l => new { l.Id, l.Code, l.Name })
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

        var containers = containerIds.Count == 0 || !db.DbMaintenance.IsAnyTable("bc_container", false)
            ? []
            : (await db.Queryable<BcContainer>()
                    .Where(c => containerIds.Contains(c.Id))
                    .Select(c => new { c.Id, c.Code })
                    .ToListAsync(ct))
                .ToDictionary(c => c.Id);

        var batches = batchIds.Count == 0
            ? []
            : (await db.Queryable<BcGenerateBatch>()
                    .Where(gb => batchIds.Contains(gb.Id))
                    .Select(gb => new { gb.Id, gb.BatchNo })
                    .ToListAsync(ct))
                .ToDictionary(gb => gb.Id);

        var holds = new Dictionary<long, string>();
        if (barcodeIds.Count > 0 && db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            var activeHolds = await db.Queryable<LcHold>()
                .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode
                         && barcodeIds.Contains(h.RecordId)
                         && h.IsActive)
                .Select(h => new { h.RecordId, h.Reason })
                .ToListAsync(ct);

            foreach (var hold in activeHolds)
            {
                holds.TryAdd(hold.RecordId, hold.Reason);
            }
        }

        return barcodes.Select(b =>
        {
            var mat = b.MaterialId.HasValue && materials.TryGetValue(b.MaterialId.Value, out var m) ? m : null;
            var uom = b.UomId.HasValue && uoms.TryGetValue(b.UomId.Value, out var u) ? u : null;
            var wh = b.WarehouseId.HasValue && warehouses.TryGetValue(b.WarehouseId.Value, out var w) ? w : null;
            var loc = b.LocationId.HasValue && locations.TryGetValue(b.LocationId.Value, out var l) ? l : null;
            var cont = b.ContainerId.HasValue && containers.TryGetValue(b.ContainerId.Value, out var c) ? c : null;
            var batch = b.GenerateBatchId.HasValue && batches.TryGetValue(b.GenerateBatchId.Value, out var gb) ? gb : null;
            var isHeld = holds.TryGetValue(b.Id, out var holdReason);

            return new BcBarcodeDto
            {
                Id = b.Id,
                Code = b.Code,
                Kind = b.Kind,
                MaterialId = b.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                MaterialSpec = mat?.Spec,
                LotNo = b.LotNo,
                Qty = b.Qty,
                UomId = b.UomId,
                UomCode = uom?.Code,
                UomName = uom?.Name,
                FlowStatus = b.FlowStatus,
                ValidStatus = b.ValidStatus,
                QualityStatus = b.QualityStatus,
                WarehouseId = b.WarehouseId,
                WarehouseCode = wh?.Code,
                WarehouseName = wh?.Name,
                LocationId = b.LocationId,
                LocationCode = loc?.Code,
                LocationName = loc?.Name,
                ContainerId = b.ContainerId,
                ContainerCode = cont?.Code,
                ProduceDate = b.ProduceDate,
                ExpireDate = b.ExpireDate,
                InDate = b.InDate,
                GenerateBatchId = b.GenerateBatchId,
                GenerateBatchNo = batch?.BatchNo,
                SourcePage = b.SourcePage,
                SourceId = b.SourceId,
                SourceLineId = b.SourceLineId,
                PrintCount = b.PrintCount,
                LastPrintedAt = b.LastPrintedAt,
                IsHeld = isHeld,
                HoldReason = isHeld ? holdReason : null,
                CreatedAt = b.CreatedAt,
                UpdatedAt = b.UpdatedAt
            };
        }).ToList();
    }

    public static async Task<Dictionary<long, string>> LoadUserNamesAsync(
        ISqlSugarClient db,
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
}
