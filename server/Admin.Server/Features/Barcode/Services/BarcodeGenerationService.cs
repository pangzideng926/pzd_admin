using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.SerialRules;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Services;

/// <summary>
/// 条码生成与预览服务接口（Spec §10.2）。
/// </summary>
public interface IBarcodeGenerationService
{
    Task<BarcodeGenerateResultDto> GenerateOrPreviewAsync(
        BarcodeGenerateRequest request,
        CancellationToken ct = default);

    Task<BarcodeGenerateResultDto> BindInStockAsync(
        BarcodeBindInStockRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// 条码生成与预览服务实现（Web 条码生成页与 PDA 现场生码共用）。
/// </summary>
public sealed class BarcodeGenerationService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ISerialNumberGenerator serialGenerator,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IBarcodeGenerationService
{
    private const int MaxBatchPackCount = 5000;
    private const int MaxBindInStockUnitCount = 500;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<BarcodeGenerateResultDto> GenerateOrPreviewAsync(
        BarcodeGenerateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var userId = currentUser.UserId ?? 0;

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        if (material.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"物料「{material.Name}」已停用，不能生成条码", 422, 422);
        }

        var controlType = MaterialControlTypes.Normalize(material.ControlType);
        if (string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException($"物料「{material.Name}」为品号管控，不需要且不能生成条码", 422, 422);
        }

        var kind = BarcodeKinds.Normalize(request.Kind);
        if (kind is not (BarcodeKinds.Unit or BarcodeKinds.Lot))
        {
            throw new BizException("条码生成仅支持单品码(unit)或批号码(lot)", 422, 422);
        }

        if (string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
            && kind != BarcodeKinds.Unit)
        {
            throw new BizException($"物料「{material.Name}」为单品管控，只能生成单品码", 422, 422);
        }

        if (string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
            && kind != BarcodeKinds.Lot)
        {
            throw new BizException($"物料「{material.Name}」为批号管控，只能生成批号码", 422, 422);
        }

        var uom = await db.Queryable<MdUom>()
            .Where(u => u.Id == material.StockUomId)
            .FirstAsync(ct)
            ?? throw new BizException("物料库存计量单位不存在", 422, 422);

        var precision = Math.Clamp(uom.Precision, 0, 6);
        if (request.TotalQty <= 0m)
        {
            throw new BizException("生成总数量必须大于 0", 422, 422);
        }

        BarcodeServiceHelper.EnsureQuantityPrecision(request.TotalQty, precision, "总数量");

        var (effectivePerPackQty, packQuantities) = await BuildPackQuantitiesAsync(
            material, kind, request.TotalQty, request.PerPackQty, precision, MaxBatchPackCount, ct);

        var packCount = packQuantities.Count;
        DateTime? expireDate = request.ProduceDate.HasValue && material.ShelfLifeDays is > 0
            ? request.ProduceDate.Value.AddDays(material.ShelfLifeDays.Value)
            : null;

        var inspectMode = MaterialInspectModes.Normalize(material.InspectMode);
        var qualityStatus = string.Equals(inspectMode, MaterialInspectModes.Exempt, StringComparison.OrdinalIgnoreCase)
            ? BarcodeQualityStatuses.Qualified
            : BarcodeQualityStatuses.Uninspected;

        var barcodeRuleCode = kind == BarcodeKinds.Unit
            ? BarcodeSerialRuleCodes.UnitBarcode
            : BarcodeSerialRuleCodes.LotBarcode;
        var barcodeFallbackPattern = kind == BarcodeKinds.Unit
            ? BarcodeSerialRuleCodes.DefaultUnitPattern
            : BarcodeSerialRuleCodes.DefaultLotPattern;

        var explicitLotNo = string.IsNullOrWhiteSpace(request.LotNo) ? null : request.LotNo.Trim();

        if (request.PreviewOnly)
        {
            var previewLotNo = explicitLotNo;
            if (kind == BarcodeKinds.Lot && string.IsNullOrEmpty(previewLotNo))
            {
                previewLotNo = (await serialGenerator.PreviewBatchAsync(
                    tenantId,
                    BarcodeSerialRuleCodes.LotNo,
                    1,
                    BarcodeSerialRuleCodes.DefaultLotNoPattern,
                    ct))[0];
            }

            var previewCodes = await serialGenerator.PreviewBatchAsync(
                tenantId,
                barcodeRuleCode,
                packCount,
                barcodeFallbackPattern,
                ct);

            return new BarcodeGenerateResultDto
            {
                Batch = null,
                Barcodes = [],
                PreviewCodes = previewCodes,
                LotNo = previewLotNo,
                PerPackQty = effectivePerPackQty,
                PackCount = packCount,
                ExpireDate = expireDate,
                QualityStatus = qualityStatus,
                Duplicated = false
            };
        }

        var preReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<BarcodeGenerateResultDto>(
            db,
            tenantId,
            userId,
            BarcodePageCodes.Generate,
            "generate",
            request.IdempotencyKey,
            request.BizDedupKey,
            _timeProvider.GetUtcNow().UtcDateTime,
            ct);
        if (preReplay is not null)
        {
            return new BarcodeGenerateResultDto
            {
                Batch = preReplay.Batch,
                Barcodes = preReplay.Barcodes,
                PreviewCodes = preReplay.PreviewCodes,
                LotNo = preReplay.LotNo,
                PerPackQty = preReplay.PerPackQty,
                PackCount = preReplay.PackCount,
                ExpireDate = preReplay.ExpireDate,
                QualityStatus = preReplay.QualityStatus,
                Duplicated = true
            };
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<BarcodeGenerateResultDto>(
                db,
                tenantId,
                userId,
                BarcodePageCodes.Generate,
                "generate",
                request.IdempotencyKey,
                request.BizDedupKey,
                _timeProvider.GetUtcNow().UtcDateTime,
                ct);
            if (lockedReplay is not null)
            {
                return new BarcodeGenerateResultDto
                {
                    Batch = lockedReplay.Batch,
                    Barcodes = lockedReplay.Barcodes,
                    PreviewCodes = lockedReplay.PreviewCodes,
                    LotNo = lockedReplay.LotNo,
                    PerPackQty = lockedReplay.PerPackQty,
                    PackCount = lockedReplay.PackCount,
                    ExpireDate = lockedReplay.ExpireDate,
                    QualityStatus = lockedReplay.QualityStatus,
                    Duplicated = true
                };
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;

            var lotNo = explicitLotNo;
            if (kind == BarcodeKinds.Lot && string.IsNullOrEmpty(lotNo))
            {
                lotNo = await serialGenerator.NextAsync(
                    tenantId,
                    BarcodeSerialRuleCodes.LotNo,
                    fallbackPattern: BarcodeSerialRuleCodes.DefaultLotNoPattern,
                    ct: ct);
            }

            string batchNo;
            if (!string.IsNullOrWhiteSpace(request.BatchNo))
            {
                batchNo = request.BatchNo.Trim();
                var batchExists = await db.Queryable<BcGenerateBatch>()
                    .Where(b => b.BatchNo == batchNo)
                    .AnyAsync(ct);
                if (batchExists)
                {
                    throw new BizException($"生成批次号 '{batchNo}' 已存在", 422, 422);
                }
            }
            else
            {
                batchNo = await serialGenerator.NextAsync(
                    tenantId,
                    BarcodeSerialRuleCodes.GenerateBatchNo,
                    fallbackPattern: BarcodeSerialRuleCodes.DefaultBatchNoPattern,
                    ct: ct);
            }

            var codes = await serialGenerator.NextBatchAsync(
                tenantId,
                barcodeRuleCode,
                packCount,
                barcodeFallbackPattern,
                ct);

            var batchId = SnowFlakeSingle.Instance.NextId();
            var sourcePage = string.IsNullOrWhiteSpace(request.SourcePage) ? null : request.SourcePage.Trim();
            var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

            var batchEntity = new BcGenerateBatch
            {
                Id = batchId,
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                BatchNo = batchNo,
                MaterialId = material.Id,
                Kind = kind,
                LotNo = lotNo,
                TotalQty = request.TotalQty,
                PerPackQty = effectivePerPackQty,
                PackCount = packCount,
                UomId = uom.Id,
                ProduceDate = request.ProduceDate,
                ExpireDate = expireDate,
                SourcePage = sourcePage,
                SourceId = request.SourceId,
                SourceLineId = request.SourceLineId,
                GeneratedBy = userId,
                GeneratedAt = now,
                TraceId = traceId,
                Remark = remark
            };

            var barcodeEntities = new List<BcBarcode>(packCount);
            var logEntities = new List<BcBarcodeLog>(packCount);

            for (var i = 0; i < packCount; i++)
            {
                var barcodeId = SnowFlakeSingle.Instance.NextId();
                var qty = packQuantities[i];

                barcodeEntities.Add(new BcBarcode
                {
                    Id = barcodeId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = codes[i],
                    Kind = kind,
                    MaterialId = material.Id,
                    LotNo = lotNo,
                    Qty = qty,
                    UomId = uom.Id,
                    FlowStatus = BarcodeFlowStatuses.Created,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = qualityStatus,
                    WarehouseId = null,
                    LocationId = null,
                    ContainerId = null,
                    ProduceDate = request.ProduceDate,
                    ExpireDate = expireDate,
                    InDate = null,
                    GenerateBatchId = batchId,
                    SourcePage = sourcePage,
                    SourceId = request.SourceId,
                    SourceLineId = request.SourceLineId,
                    PrintCount = 0,
                    LastPrintedAt = null
                });

                logEntities.Add(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcodeId,
                    Action = BarcodeActions.Generate,
                    DocPage = sourcePage,
                    DocId = request.SourceId,
                    DocNo = batchNo,
                    QtyBefore = 0m,
                    QtyDelta = qty,
                    QtyAfter = qty,
                    FromQualityStatus = null,
                    ToQualityStatus = qualityStatus,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = remark
                });
            }

            await db.Insertable(batchEntity).ExecuteCommandAsync(ct);

            // 按 30 行分批插入（30 * ~26 列 = 780 参数 < SQLite 999 参数上限）
            foreach (var chunk in barcodeEntities.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            foreach (var chunk in logEntities.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            var mappedBatches = await BarcodeServiceHelper.MapBatchesAsync(db, [batchEntity], ct);
            var mappedBarcodes = await BarcodeServiceHelper.MapBarcodesAsync(db, barcodeEntities, ct);

            var result = new BarcodeGenerateResultDto
            {
                Batch = mappedBatches[0],
                Barcodes = mappedBarcodes,
                PreviewCodes = codes,
                LotNo = lotNo,
                PerPackQty = effectivePerPackQty,
                PackCount = packCount,
                ExpireDate = expireDate,
                QualityStatus = qualityStatus,
                Duplicated = false
            };

            await BarcodeServiceHelper.SaveIdempotentSnapshotAsync(
                db,
                tenantId,
                userId,
                BarcodePageCodes.Generate,
                "generate",
                request.IdempotencyKey,
                request.BizDedupKey,
                result,
                now,
                ct);

            return result;
        }, ct);
    }

    public async Task<BarcodeGenerateResultDto> BindInStockAsync(
        BarcodeBindInStockRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var userId = currentUser.UserId ?? 0;

        if (request.TotalQty <= 0m)
        {
            throw new BizException("补码数量必须大于 0", 422, 422);
        }

        if (request.WarehouseId <= 0 || request.LocationId <= 0)
        {
            throw new BizException("补码必须指定有效的仓库和库位", 422, 422);
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var warehouse = await db.Queryable<MdWarehouse>()
                .Where(w => w.Id == request.WarehouseId)
                .FirstAsync(ct)
                ?? throw new BizException("仓库不存在", 404, 404);

            if (warehouse.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"仓库「{warehouse.Name}」已停用，不能补码", 422, 422);
            }

            var location = await db.Queryable<MdLocation>()
                .Where(l => l.Id == request.LocationId)
                .FirstAsync(ct)
                ?? throw new BizException("库位不存在", 404, 404);

            if (location.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"库位「{location.Code}」已停用，不能补码", 422, 422);
            }

            if (location.WarehouseId != warehouse.Id)
            {
                throw new BizException($"库位「{location.Code}」不属于所选仓库「{warehouse.Name}」", 422, 422);
            }

            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == request.MaterialId)
                .FirstAsync(ct)
                ?? throw new BizException("物料不存在", 404, 404);

            if (material.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"物料「{material.Name}」已停用，不能补码", 422, 422);
            }

            var controlType = MaterialControlTypes.Normalize(material.ControlType);
            var kind = BarcodeKinds.Normalize(request.Kind);
            if (kind is not (BarcodeKinds.Unit or BarcodeKinds.Lot))
            {
                throw new BizException("在库补码仅支持单品码(unit)或批号码(lot)", 422, 422);
            }

            if (string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
                && kind != BarcodeKinds.Unit)
            {
                throw new BizException($"物料「{material.Name}」为单品管控，只能补充单品码", 422, 422);
            }

            if (string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
                && kind != BarcodeKinds.Lot)
            {
                throw new BizException($"物料「{material.Name}」为批号管控，只能补充批号码", 422, 422);
            }

            var uom = await db.Queryable<MdUom>()
                .Where(u => u.Id == material.StockUomId)
                .FirstAsync(ct)
                ?? throw new BizException("物料库存计量单位不存在", 422, 422);

            var precision = Math.Clamp(uom.Precision, 0, 6);
            BarcodeServiceHelper.EnsureQuantityPrecision(request.TotalQty, precision, "补码数量");

            var (effectivePerPackQty, packQuantities) = await BuildPackQuantitiesAsync(
                material, kind, request.TotalQty, request.PerPackQty, precision, MaxBindInStockUnitCount, ct);

            var lotNo = string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : InventoryLotHelper.NormalizeLotNo(request.LotNo);

            var balance = await db.Queryable<InvBalance>()
                .Where(b => b.TenantId == tenantId
                         && b.MaterialId == material.Id
                         && b.WarehouseId == warehouse.Id
                         && b.LocationId == location.Id
                         && b.LotNo == lotNo
                         && !b.IsDeleted)
                .FirstAsync(ct);

            if (balance is null || balance.OnHand <= 0m || balance.Available < request.TotalQty)
            {
                throw new BizException(
                    $"该仓位批次在库可用量不足（在库：{balance?.OnHand ?? 0m:0.######}，可用：{balance?.Available ?? 0m:0.######}，需补码：{request.TotalQty:0.######}）",
                    422,
                    422);
            }

            var existingInStockBarcodes = await db.Queryable<BcBarcode>()
                .Where(b => b.TenantId == tenantId
                         && b.MaterialId == material.Id
                         && b.WarehouseId == warehouse.Id
                         && b.LocationId == location.Id
                         && b.ValidStatus == BarcodeValidStatuses.Normal
                         && b.FlowStatus == BarcodeFlowStatuses.InStock
                         && !b.IsDeleted)
                .Select(b => new { b.LotNo, b.Qty })
                .ToListAsync(ct);

            var alreadyBoundQty = existingInStockBarcodes
                .Where(b => string.Equals(InventoryLotHelper.NormalizeLotNo(b.LotNo), lotNo, StringComparison.Ordinal))
                .Sum(b => b.Qty);

            var remainingBindableQty = Math.Max(0m, balance.OnHand - alreadyBoundQty);
            if (alreadyBoundQty + request.TotalQty > balance.OnHand)
            {
                throw new BizException(
                    $"补码超限：该仓位批次在库量 {balance.OnHand:0.######}，已绑码量 {alreadyBoundQty:0.######}，剩余可补码量 {remainingBindableQty:0.######}，本次补码 {request.TotalQty:0.######}",
                    422,
                    422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var packCount = packQuantities.Count;
            var storedLotNo = string.IsNullOrEmpty(lotNo) ? null : lotNo;
            DateTime? expireDate = request.ProduceDate.HasValue && material.ShelfLifeDays is > 0
                ? request.ProduceDate.Value.AddDays(material.ShelfLifeDays.Value)
                : balance.ExpireDate;

            const string sourcePage = "inv_bind_in_stock";
            var qualityStatus = BarcodeQualityStatuses.Qualified;
            var remark = string.IsNullOrWhiteSpace(request.Remark) ? "在库无码库存补码绑定" : request.Remark.Trim();

            var batchNo = await serialGenerator.NextAsync(
                tenantId,
                BarcodeSerialRuleCodes.GenerateBatchNo,
                fallbackPattern: BarcodeSerialRuleCodes.DefaultBatchNoPattern,
                ct: ct);

            var barcodeRuleCode = kind == BarcodeKinds.Unit
                ? BarcodeSerialRuleCodes.UnitBarcode
                : BarcodeSerialRuleCodes.LotBarcode;
            var barcodeFallbackPattern = kind == BarcodeKinds.Unit
                ? BarcodeSerialRuleCodes.DefaultUnitPattern
                : BarcodeSerialRuleCodes.DefaultLotPattern;

            var codes = await serialGenerator.NextBatchAsync(
                tenantId,
                barcodeRuleCode,
                packCount,
                barcodeFallbackPattern,
                ct);

            var batchId = SnowFlakeSingle.Instance.NextId();
            var batchEntity = new BcGenerateBatch
            {
                Id = batchId,
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                BatchNo = batchNo,
                MaterialId = material.Id,
                Kind = kind,
                LotNo = storedLotNo,
                TotalQty = request.TotalQty,
                PerPackQty = effectivePerPackQty,
                PackCount = packCount,
                UomId = uom.Id,
                ProduceDate = request.ProduceDate,
                ExpireDate = expireDate,
                SourcePage = sourcePage,
                SourceId = null,
                SourceLineId = null,
                GeneratedBy = userId,
                GeneratedAt = now,
                TraceId = traceId,
                Remark = remark
            };

            var barcodeEntities = new List<BcBarcode>(packCount);
            var logEntities = new List<BcBarcodeLog>(packCount);
            var inDate = balance.FirstInDate ?? now;

            for (var i = 0; i < packCount; i++)
            {
                var barcodeId = SnowFlakeSingle.Instance.NextId();
                var qty = packQuantities[i];

                barcodeEntities.Add(new BcBarcode
                {
                    Id = barcodeId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = codes[i],
                    Kind = kind,
                    MaterialId = material.Id,
                    LotNo = storedLotNo,
                    Qty = qty,
                    UomId = uom.Id,
                    FlowStatus = BarcodeFlowStatuses.InStock,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = qualityStatus,
                    WarehouseId = warehouse.Id,
                    LocationId = location.Id,
                    ContainerId = null,
                    ProduceDate = request.ProduceDate,
                    ExpireDate = expireDate,
                    InDate = inDate,
                    GenerateBatchId = batchId,
                    SourcePage = sourcePage,
                    SourceId = null,
                    SourceLineId = null,
                    PrintCount = 0,
                    LastPrintedAt = null
                });

                logEntities.Add(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcodeId,
                    Action = BarcodeActions.BindInStock,
                    DocPage = sourcePage,
                    DocId = null,
                    DocNo = batchNo,
                    QtyBefore = 0m,
                    QtyDelta = qty,
                    QtyAfter = qty,
                    ToWarehouseId = warehouse.Id,
                    ToLocationId = location.Id,
                    FromQualityStatus = null,
                    ToQualityStatus = qualityStatus,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = remark
                });
            }

            await db.Insertable(batchEntity).ExecuteCommandAsync(ct);

            foreach (var chunk in barcodeEntities.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            foreach (var chunk in logEntities.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            var mappedBatches = await BarcodeServiceHelper.MapBatchesAsync(db, [batchEntity], ct);
            var mappedBarcodes = await BarcodeServiceHelper.MapBarcodesAsync(db, barcodeEntities, ct);

            return new BarcodeGenerateResultDto
            {
                Batch = mappedBatches[0],
                Barcodes = mappedBarcodes,
                PreviewCodes = codes,
                LotNo = storedLotNo,
                PerPackQty = effectivePerPackQty,
                PackCount = packCount,
                ExpireDate = expireDate,
                QualityStatus = qualityStatus,
                Duplicated = false
            };
        }, ct);
    }

    private async Task<(decimal EffectivePerPackQty, List<decimal> PackQuantities)> BuildPackQuantitiesAsync(
        MdMaterial material,
        string kind,
        decimal totalQty,
        decimal? requestedPerPackQty,
        int precision,
        int maxUnitCount,
        CancellationToken ct)
    {
        if (kind == BarcodeKinds.Unit)
        {
            if (totalQty != decimal.Truncate(totalQty))
            {
                throw new BizException("单品码总数量必须为正整数", 422, 422);
            }

            if (totalQty < 1m || totalQty > maxUnitCount)
            {
                throw new BizException($"单次生成条码张数必须在 1 到 {maxUnitCount} 之间", 422, 422);
            }

            return (1m, Enumerable.Repeat(1m, (int)totalQty).ToList());
        }

        var effectivePerPackQty = await ResolveLotPerPackQtyAsync(material, requestedPerPackQty, totalQty, precision, ct);
        var fullPacksDecimal = decimal.Floor(totalQty / effectivePerPackQty);
        var remainder = totalQty - fullPacksDecimal * effectivePerPackQty;
        var totalCountDecimal = fullPacksDecimal + (remainder > 0m ? 1m : 0m);
        if (totalCountDecimal < 1m || totalCountDecimal > MaxBatchPackCount)
        {
            throw new BizException($"单次生成条码张数必须在 1 到 {MaxBatchPackCount} 之间", 422, 422);
        }

        var fullPacks = (int)fullPacksDecimal;
        var packQuantities = new List<decimal>(fullPacks + (remainder > 0m ? 1 : 0));
        for (var i = 0; i < fullPacks; i++)
        {
            packQuantities.Add(effectivePerPackQty);
        }

        if (remainder > 0m)
        {
            packQuantities.Add(remainder);
        }

        return (effectivePerPackQty, packQuantities);
    }

    private async Task<decimal> ResolveLotPerPackQtyAsync(
        MdMaterial material,
        decimal? requestedPerPackQty,
        decimal totalQty,
        int precision,
        CancellationToken ct)
    {
        if (requestedPerPackQty.HasValue)
        {
            if (requestedPerPackQty.Value <= 0m)
            {
                throw new BizException("每码数量必须大于 0", 422, 422);
            }

            BarcodeServiceHelper.EnsureQuantityPrecision(requestedPerPackQty.Value, precision, "每码数量");
            return requestedPerPackQty.Value;
        }

        long? specId = material.DefaultPackageSpecId;
        if (!specId.HasValue)
        {
            specId = await db.Queryable<MdMaterialPackage>()
                .Where(p => p.HeaderId == material.Id && p.IsDefault)
                .Select(p => (long?)p.PackageSpecId)
                .FirstAsync(ct);
        }

        if (specId.HasValue)
        {
            var spec = await db.Queryable<MdPackageSpec>()
                .Where(p => p.Id == specId.Value && p.Status == MasterDataStatus.Enabled)
                .FirstAsync(ct);
            if (spec is not null && spec.QtyPerPack > 0m)
            {
                return spec.QtyPerPack;
            }
        }

        return totalQty;
    }
}
