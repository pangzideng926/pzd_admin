using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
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

        decimal effectivePerPackQty;
        List<decimal> packQuantities;
        if (kind == BarcodeKinds.Unit)
        {
            effectivePerPackQty = 1m;
            if (request.TotalQty != decimal.Truncate(request.TotalQty))
            {
                throw new BizException("单品码总数量必须为正整数", 422, 422);
            }

            if (request.TotalQty > MaxBatchPackCount)
            {
                throw new BizException($"单次生成条码张数必须在 1 到 {MaxBatchPackCount} 之间", 422, 422);
            }

            var unitCount = (int)request.TotalQty;
            if (unitCount < 1)
            {
                throw new BizException($"单次生成条码张数必须在 1 到 {MaxBatchPackCount} 之间", 422, 422);
            }

            packQuantities = Enumerable.Repeat(1m, unitCount).ToList();
        }
        else
        {
            effectivePerPackQty = await ResolveLotPerPackQtyAsync(material, request.PerPackQty, request.TotalQty, precision, ct);
            var fullPacksDecimal = decimal.Floor(request.TotalQty / effectivePerPackQty);
            var remainder = request.TotalQty - fullPacksDecimal * effectivePerPackQty;
            var totalCountDecimal = fullPacksDecimal + (remainder > 0m ? 1m : 0m);
            if (totalCountDecimal < 1m || totalCountDecimal > MaxBatchPackCount)
            {
                throw new BizException($"单次生成条码张数必须在 1 到 {MaxBatchPackCount} 之间", 422, 422);
            }

            var fullPacks = (int)fullPacksDecimal;
            packQuantities = new List<decimal>(fullPacks + (remainder > 0m ? 1 : 0));
            for (var i = 0; i < fullPacks; i++)
            {
                packQuantities.Add(effectivePerPackQty);
            }

            if (remainder > 0m)
            {
                packQuantities.Add(remainder);
            }
        }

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
