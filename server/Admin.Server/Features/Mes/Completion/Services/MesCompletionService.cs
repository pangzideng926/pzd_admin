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
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.Materials.Services;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Completion.Services;

/// <summary>
/// 生产完工入库单应用服务实现（S7 B7-01）：
/// FQC 门禁联动、超产授权校验、批号/条码自动生成、倒扣料结算、WIP 消减、入库过账与反审核完整回冲及谱系自动落库。
/// </summary>
public sealed class MesCompletionService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IInventoryPostingKernel postingKernel,
    IBarcodeGenerationService barcodeGenerationService,
    IQualityGate qualityGate,
    IMesBackflushService backflushService,
    IMesWipService wipService,
    IMesGenealogyService genealogyService,
    ISerialNumberGenerator serialNumberGenerator,
    IParamResolver paramResolver,
    IPermissionProvider permissionProvider,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null,
    IInventoryReservationService? reservationService = null) : IMesCompletionService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<CompletionReceiptDto>> GetReceiptsAsync(
        CompletionReceiptQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesCompletionReceipt>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (MesCompletionHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(x => allowedWhIds.Contains(x.WarehouseId));
        }

        if (query.DocStatus.HasValue)
        {
            var status = query.DocStatus.Value;
            q = q.Where(x => x.DocStatus == status);
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(x => x.WorkOrderId == woId);
        }

        if (query.MaterialId is > 0)
        {
            var matId = query.MaterialId.Value;
            q = q.Where(x => x.MaterialId == matId);
        }

        if (query.WarehouseId is > 0)
        {
            var whId = query.WarehouseId.Value;
            q = q.Where(x => x.WarehouseId == whId);
        }

        if (!string.IsNullOrWhiteSpace(query.LotNo))
        {
            var lot = query.LotNo.Trim();
            q = q.Where(x => x.LotNo.Contains(lot));
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x => x.ReceiptNo.Contains(kw) || x.WoNo.Contains(kw) || x.LotNo.Contains(kw));
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapReceiptDtosAsync(tenantId, rows, ct);
        return new PagedResult<CompletionReceiptDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<CompletionReceiptDto> GetReceiptByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireReceiptAsync(tenantId, id, ct);
        MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, entity.WarehouseId);
        return (await MapReceiptDtosAsync(tenantId, [entity], ct))[0];
    }

    public async Task<CompletionReceiptDto> CreateReceiptAsync(
        CreateCompletionReceiptRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var entity = await PrepareReceiptEntityAsync(tenantId, request, userId, now, ct);

        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return await GetReceiptByIdAsync(entity.Id, ct);
    }

    public async Task<CompletionReceiptDto> CreateAndAuditReceiptAsync(
        CreateAndAuditCompletionReceiptRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var entity = await PrepareReceiptEntityAsync(tenantId, request, userId, now, ct);

        var auditRequest = new AuditCompletionReceiptRequest
        {
            FqcInspectionId = request.FqcInspectionId,
            FqcConclusion = request.FqcConclusion,
            FqcPassed = request.FqcPassed,
            OverProduceAuthorizedBy = request.OverProduceAuthorizedBy,
            OverProduceReason = request.OverProduceReason,
            Remark = request.Remark
        };

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await db.Insertable(entity).ExecuteCommandAsync(ct);
            await AuditReceiptCoreAsync(tenantId, entity.Id, auditRequest, userId, now, ct);
        }, ct);

        return await GetReceiptByIdAsync(entity.Id, ct);
    }

    private async Task<MesCompletionReceipt> PrepareReceiptEntityAsync(
        long tenantId,
        CreateCompletionReceiptRequest request,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (request.WorkOrderId <= 0)
        {
            throw new BizException("生产工单不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.Qty <= 0m)
        {
            throw new BizException("完工入库数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var wo = await RequireWorkOrderAsync(tenantId, request.WorkOrderId, ct);
        ValidateWorkOrderAcceptsCompletion(wo);

        await MesCompletionHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId, "入库仓库", ct);
        MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, request.WarehouseId);

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == wo.MaterialId && m.TenantId == tenantId && !m.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("工单成品物料不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var locationId = await MesCompletionHelper.ResolveAndValidateLocationAsync(
            db, tenantId, request.WarehouseId, request.LocationId, material.DefaultLocationId, ct);

        var qty = Math.Round(request.Qty, 6, MidpointRounding.AwayFromZero);
        var controlType = MaterialControlTypes.Normalize(material.ControlType);
        if (string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase) && qty != decimal.Truncate(qty))
        {
            throw new BizException("单品管控物料的完工入库数量必须为正整数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var lotNo = string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : InventoryLotHelper.NormalizeLotNo(request.LotNo);

        var produceDate = request.ProduceDate?.Date;
        var expireDate = request.ExpireDate?.Date;
        if (!expireDate.HasValue && produceDate.HasValue && material.ShelfLifeDays is > 0)
        {
            expireDate = produceDate.Value.AddDays(material.ShelfLifeDays.Value);
        }

        string receiptNo;
        if (!string.IsNullOrWhiteSpace(request.ReceiptNo))
        {
            receiptNo = request.ReceiptNo.Trim();
            if (receiptNo.Length > 64)
            {
                throw new BizException("完工入库单号长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var dup = await db.Queryable<MesCompletionReceipt>()
                .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.ReceiptNo == receiptNo, ct);
            if (dup)
            {
                throw new BizException($"完工入库单号 '{receiptNo}' 已存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        else
        {
            receiptNo = await serialNumberGenerator.NextAsync(
                tenantId,
                MesCompletionNumberRules.CompletionReceipt,
                async (candidate, token) => await db.Queryable<MesCompletionReceipt>()
                    .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.ReceiptNo == candidate, token),
                MesCompletionNumberRules.DefaultReceiptPattern,
                ct);
        }

        var id = SnowFlakeSingle.Instance.NextId();
        var autoGenBarcodes = request.AutoGenerateBarcodes
            || string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase);
        var alreadyReceiptedQty = await GetAuditedReceiptedQtyAsync(tenantId, wo.Id, excludeReceiptId: null, ct);
        var normalCapQty = await ResolveNormalCompletionCapQtyAsync(tenantId, wo, ct);

        return new MesCompletionReceipt
        {
            Id = id,
            TenantId = tenantId,
            OrgId = wo.OrgId > 0 ? wo.OrgId : (currentUser.OrgId ?? 0),
            ReceiptNo = receiptNo,
            WorkOrderId = wo.Id,
            WoNo = wo.WoNo,
            MaterialId = wo.MaterialId,
            WarehouseId = request.WarehouseId,
            LocationId = locationId,
            LotNo = lotNo,
            ProduceDate = produceDate,
            ExpireDate = expireDate,
            Qty = qty,
            AutoGenerateBarcodes = autoGenBarcodes,
            GeneratedBarcodesJson = null,
            IsOverProduce = request.IsOverProduce || (alreadyReceiptedQty + qty > normalCapQty),
            OverProduceAuthorizedBy = request.OverProduceAuthorizedBy,
            OverProduceReason = MesCompletionHelper.NormalizeOptional(request.OverProduceReason),
            FqcInspectionId = request.FqcInspectionId is > 0 ? request.FqcInspectionId : null,
            FqcConclusion = MesCompletionHelper.NormalizeOptional(request.FqcConclusion),
            BackflushTriggered = false,
            DocStatus = MesCompletionDocStatuses.Draft,
            Remark = MesCompletionHelper.NormalizeOptional(request.Remark),
            Version = 1,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };
    }

    public async Task<CompletionReceiptDto> UpdateReceiptAsync(
        long id,
        UpdateCompletionReceiptRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.Qty <= 0m)
        {
            throw new BizException("完工入库数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var receipt = await RequireReceiptAsync(tenantId, id, ct);
        if (receipt.DocStatus != MesCompletionDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的完工入库单允许编辑", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        await MesCompletionHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId, "入库仓库", ct);
        MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, receipt.WarehouseId, request.WarehouseId);

        var wo = await RequireWorkOrderAsync(tenantId, receipt.WorkOrderId, ct);
        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == receipt.MaterialId && m.TenantId == tenantId && !m.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("工单成品物料不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var locationId = await MesCompletionHelper.ResolveAndValidateLocationAsync(
            db, tenantId, request.WarehouseId, request.LocationId, material.DefaultLocationId, ct);

        var qty = Math.Round(request.Qty, 6, MidpointRounding.AwayFromZero);
        var controlType = MaterialControlTypes.Normalize(material.ControlType);
        if (string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase) && qty != decimal.Truncate(qty))
        {
            throw new BizException("单品管控物料的完工入库数量必须为正整数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var lotNo = string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : InventoryLotHelper.NormalizeLotNo(request.LotNo);

        var produceDate = request.ProduceDate?.Date;
        var expireDate = request.ExpireDate?.Date;
        if (!expireDate.HasValue && produceDate.HasValue && material.ShelfLifeDays is > 0)
        {
            expireDate = produceDate.Value.AddDays(material.ShelfLifeDays.Value);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        if (receipt.Qty != qty || !string.Equals(receipt.LotNo, lotNo, StringComparison.Ordinal))
        {
            receipt.GeneratedBarcodesJson = null;
        }

        receipt.WarehouseId = request.WarehouseId;
        receipt.LocationId = locationId;
        receipt.LotNo = lotNo;
        receipt.ProduceDate = produceDate;
        receipt.ExpireDate = expireDate;
        receipt.Qty = qty;
        var alreadyReceiptedQty = await GetAuditedReceiptedQtyAsync(tenantId, wo.Id, excludeReceiptId: receipt.Id, ct);
        var normalCapQty = await ResolveNormalCompletionCapQtyAsync(tenantId, wo, ct);
        receipt.AutoGenerateBarcodes = request.AutoGenerateBarcodes
            || string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase);
        receipt.IsOverProduce = request.IsOverProduce || (alreadyReceiptedQty + qty > normalCapQty);
        receipt.OverProduceAuthorizedBy = request.OverProduceAuthorizedBy;
        receipt.OverProduceReason = MesCompletionHelper.NormalizeOptional(request.OverProduceReason);
        receipt.FqcInspectionId = request.FqcInspectionId is > 0 ? request.FqcInspectionId : null;
        receipt.FqcConclusion = MesCompletionHelper.NormalizeOptional(request.FqcConclusion);
        receipt.Remark = MesCompletionHelper.NormalizeOptional(request.Remark);
        receipt.Version += 1;
        receipt.UpdatedBy = userId;
        receipt.UpdatedAt = now;

        await db.Updateable(receipt)
            .UpdateColumns(x => new
            {
                x.WarehouseId,
                x.LocationId,
                x.LotNo,
                x.ProduceDate,
                x.ExpireDate,
                x.Qty,
                x.AutoGenerateBarcodes,
                x.GeneratedBarcodesJson,
                x.IsOverProduce,
                x.OverProduceAuthorizedBy,
                x.OverProduceReason,
                x.FqcInspectionId,
                x.FqcConclusion,
                x.Remark,
                x.Version,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .ExecuteCommandAsync(ct);

        return await GetReceiptByIdAsync(id, ct);
    }

    public async Task DeleteReceiptAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var receipt = await RequireReceiptAsync(tenantId, id, ct);
        MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, receipt.WarehouseId);

        if (receipt.DocStatus is not (MesCompletionDocStatuses.Draft or MesCompletionDocStatuses.Cancelled))
        {
            throw new BizException("仅草稿或已取消状态的完工入库单允许删除", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var userId = currentUser.UserId ?? 0;
        await db.SoftDeleteByIdAsync<MesCompletionReceipt>(receipt.Id, userId);
    }

    public async Task<CompletionReceiptDto> CancelReceiptAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var receipt = await RequireReceiptAsync(tenantId, id, ct);
        MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, receipt.WarehouseId);

        if (receipt.DocStatus != MesCompletionDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的完工入库单允许取消", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        receipt.DocStatus = MesCompletionDocStatuses.Cancelled;
        receipt.Version += 1;
        receipt.UpdatedBy = userId;
        receipt.UpdatedAt = now;

        await db.Updateable(receipt)
            .UpdateColumns(x => new { x.DocStatus, x.Version, x.UpdatedBy, x.UpdatedAt })
            .ExecuteCommandAsync(ct);

        return await GetReceiptByIdAsync(id, ct);
    }

    public async Task<CompletionReceiptDto> AuditReceiptAsync(
        long id,
        AuditCompletionReceiptRequest? request = null,
        CancellationToken ct = default)
    {
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await AuditReceiptCoreAsync(tenantId, id, request, userId, now, ct);
        }, ct);

        return await GetReceiptByIdAsync(id, ct);
    }

    private async Task AuditReceiptCoreAsync(
        long tenantId,
        long id,
        AuditCompletionReceiptRequest? request,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var receipt = await RequireReceiptAsync(tenantId, id, ct);
            MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, receipt.WarehouseId);

            if (receipt.DocStatus != MesCompletionDocStatuses.Draft)
            {
                throw new BizException("仅草稿状态的完工入库单允许审核入库", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            await MesCompletionHelper.EnsureSelfAuditAllowedAsync(paramResolver, receipt.CreatedBy, userId, receipt.WarehouseId, ct);

            var wo = await RequireWorkOrderAsync(tenantId, receipt.WorkOrderId, ct);
            ValidateWorkOrderAcceptsCompletion(wo);

            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == receipt.MaterialId && m.TenantId == tenantId && !m.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("工单成品物料不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            // 1. FQC 质量门禁联动
            var effectiveFqcId = request?.FqcInspectionId is > 0 ? request.FqcInspectionId : receipt.FqcInspectionId;
            var effectiveFqcConclusion = MesCompletionHelper.NormalizeOptional(request?.FqcConclusion) ?? receipt.FqcConclusion;
            var effectiveFqcPassed = request?.FqcPassed;
            QmStageInspection? explicitFqc = null;

            // 显式指定 FQC 检验单时的兜底校验（即使门禁开关关闭或同时传入结论，也禁止跨批号/跨工单/跨物料或超合格量放行）
            if (effectiveFqcId is > 0 && db.DbMaintenance.IsAnyTable("qm_stage_inspection", false))
            {
                explicitFqc = await db.Queryable<QmStageInspection>()
                    .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Stage == QmsStages.Fqc && x.Id == effectiveFqcId.Value)
                    .FirstAsync(ct);

                if (explicitFqc is not null)
                {
                    if (explicitFqc.MaterialId != wo.MaterialId)
                    {
                        throw new BizException(
                            $"指定的 FQC 检验单「{explicitFqc.InspectNo}」物料与工单成品物料不一致，质量门禁拦截放行",
                            StatusCodes.Status422UnprocessableEntity,
                            StatusCodes.Status422UnprocessableEntity);
                    }

                    if ((explicitFqc.WorkOrderId is > 0 && explicitFqc.WorkOrderId.Value != wo.Id)
                        || (explicitFqc.WorkOrderId is not > 0 && explicitFqc.SourceId is > 0 && explicitFqc.SourceId.Value != wo.Id))
                    {
                        throw new BizException(
                            $"指定的 FQC 检验单「{explicitFqc.InspectNo}」关联工单与当前完工入库工单不一致，质量门禁拦截放行",
                            StatusCodes.Status422UnprocessableEntity,
                            StatusCodes.Status422UnprocessableEntity);
                    }

                    var inspLot = string.IsNullOrWhiteSpace(explicitFqc.LotNo) ? null : explicitFqc.LotNo.Trim();
                    var receiptLot = string.IsNullOrWhiteSpace(receipt.LotNo) ? null : receipt.LotNo.Trim();
                    if (inspLot is not null
                        && (receiptLot is null || !string.Equals(inspLot, receiptLot, StringComparison.OrdinalIgnoreCase)))
                    {
                        var receiptLotDisplay = receiptLot ?? "空";
                        throw new BizException(
                            $"指定的 FQC 检验单「{explicitFqc.InspectNo}」批号「{inspLot}」与当前单据批号「{receiptLotDisplay}」不一致，质量门禁拦截放行",
                            StatusCodes.Status422UnprocessableEntity,
                            StatusCodes.Status422UnprocessableEntity);
                    }

                    if (!string.Equals(explicitFqc.Result, QmsStageInspectResults.Pass, StringComparison.OrdinalIgnoreCase)
                        || (explicitFqc.IsWipFrozen && !explicitFqc.WipFreezeReleased))
                    {
                        throw new BizException(
                            $"指定的 FQC 检验单「{explicitFqc.InspectNo}」未判定合格（结论={explicitFqc.Result}），质量门禁拦截放行",
                            StatusCodes.Status422UnprocessableEntity,
                            StatusCodes.Status422UnprocessableEntity);
                    }

                    await EnsureFqcQuotaSufficientAsync(tenantId, explicitFqc, receipt.Id, receipt.Qty, ct);
                }
            }

            if (!effectiveFqcPassed.HasValue && string.IsNullOrWhiteSpace(effectiveFqcConclusion) && effectiveFqcId is > 0)
            {
                if (db.DbMaintenance.IsAnyTable("qm_gate_log", false))
                {
                    var gateLog = await db.Queryable<QmGateLog>()
                        .Where(g => g.TenantId == tenantId && !g.IsDeleted && g.Id == effectiveFqcId.Value && g.Stage == QmsStages.Fqc)
                        .FirstAsync(ct);
                    if (gateLog is not null && string.Equals(gateLog.Decision, QmsGateDecisions.Pass, StringComparison.OrdinalIgnoreCase))
                    {
                        effectiveFqcPassed = true;
                    }
                }
            }

            var gateResult = await qualityGate.CheckAsync(new QualityGateCheckRequest
            {
                Stage = QmsStages.Fqc,
                SourcePage = "mes_work_order",
                SourceId = wo.Id,
                SourceNo = wo.WoNo,
                MaterialId = wo.MaterialId,
                LotNo = receipt.LotNo,
                InspectionId = effectiveFqcId,
                InspectionConclusion = effectiveFqcConclusion,
                InspectionPassed = effectiveFqcPassed
            }, ct);

            if (!gateResult.Allowed)
            {
                throw new BizException(
                    string.IsNullOrWhiteSpace(gateResult.Message) ? "未通过 FQC 终检门禁，禁止完工入库" : gateResult.Message,
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            var resolvedFqcId = effectiveFqcId ?? gateResult.InspectionId;
            if (effectiveFqcId is not > 0
                && !string.Equals(gateResult.Decision, QmsGateDecisions.Bypassed, StringComparison.OrdinalIgnoreCase)
                && db.DbMaintenance.IsAnyTable("qm_stage_inspection", false))
            {
                resolvedFqcId = await ResolveAndValidateAutoFqcQuotaAsync(
                    tenantId, wo, receipt, gateResult.InspectionId, ct);
            }

            // 2. 超产授权校验（按已审核完工入库单累计量口径判定，并受末道已报工良品数上限约束）
            var normalCapQty = await ResolveNormalCompletionCapQtyAsync(tenantId, wo, ct);
            var alreadyReceiptedQty = await GetAuditedReceiptedQtyAsync(tenantId, wo.Id, excludeReceiptId: receipt.Id, ct);
            var newReceiptedQty = Math.Round(alreadyReceiptedQty + receipt.Qty, 6, MidpointRounding.AwayFromZero);
            var isOverProduce = receipt.IsOverProduce || newReceiptedQty > normalCapQty;
            var effectiveOverReason = MesCompletionHelper.NormalizeOptional(request?.OverProduceReason) ?? receipt.OverProduceReason;
            var effectiveAuthBy = request?.OverProduceAuthorizedBy ?? receipt.OverProduceAuthorizedBy;

            if (isOverProduce)
            {
                if (string.IsNullOrWhiteSpace(effectiveOverReason))
                {
                    throw new BizException(
                        $"累计完工入库量 {newReceiptedQty:0.####} 超出工单可正常入库上限 {normalCapQty:0.####}（计划 {wo.PlanQty:0.####}，已报工良品 {wo.GoodQty:0.####}），必须填写超产原因",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                var currentCanAuthorize = await MesCompletionHelper.IsAdminOrHasPermissionAsync(
                    db, permissionProvider, tenantId, userId, MesCompletionPermissions.CompletionOverAuthorize, ct);

                var explicitAuthorized = effectiveAuthBy is > 0
                    && await MesCompletionHelper.IsAdminOrHasPermissionAsync(
                        db, permissionProvider, tenantId, effectiveAuthBy.Value, MesCompletionPermissions.CompletionOverAuthorize, ct);

                if (!currentCanAuthorize && !explicitAuthorized)
                {
                    throw new BizException(
                        $"超产未经授权：当前用户或指定授权人不具备权限 {MesCompletionPermissions.CompletionOverAuthorize}",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                if (currentCanAuthorize && effectiveAuthBy is not > 0)
                {
                    effectiveAuthBy = userId;
                }
            }

            // 3. 批号自动生成与条码生成
            var controlType = MaterialControlTypes.Normalize(material.ControlType);
            var effectiveLotNo = string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : InventoryLotHelper.NormalizeLotNo(receipt.LotNo);

            if (string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(effectiveLotNo))
            {
                effectiveLotNo = await serialNumberGenerator.NextAsync(
                    tenantId,
                    MesCompletionNumberRules.CompletionLot,
                    fallbackPattern: MesCompletionNumberRules.DefaultLotPattern,
                    ct: ct);
            }

            var effectiveExpireDate = receipt.ExpireDate;
            if (!effectiveExpireDate.HasValue && receipt.ProduceDate.HasValue && material.ShelfLifeDays is > 0)
            {
                effectiveExpireDate = receipt.ProduceDate.Value.AddDays(material.ShelfLifeDays.Value);
            }

            var needBarcodes = !string.Equals(controlType, MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase)
                && (receipt.AutoGenerateBarcodes || string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase));

            var generatedBarcodes = new List<GeneratedBarcodeInfoDto>();
            if (needBarcodes)
            {
                generatedBarcodes = await ResolveOrGenerateBarcodesAsync(
                    tenantId, receipt, material, controlType, effectiveLotNo, ct);
            }

            // 4. 倒扣料结算（对尚未完成倒扣的 backflush 子件按需调用 IMesBackflushService）
            var backflushTriggered = await ExecutePendingBackflushAsync(
                tenantId, wo, receipt, newReceiptedQty, ct);

            // 5. 消耗 WIP 在制余额（扣减在制保持 WIP 平衡）
            await ConsumeWipForCompletionAsync(tenantId, wo, receipt, alreadyReceiptedQty, ct);

            // 6. 调用统一库存过账内核执行成品入库过账
            var barcodeSpecs = generatedBarcodes
                .Select(b => new BarcodePostingSpec(b.BarcodeId, b.Qty))
                .ToList();

            var effectiveQualityStatus = effectiveFqcPassed == true
                || string.Equals(effectiveFqcConclusion, "qualified", StringComparison.OrdinalIgnoreCase)
                || string.Equals(effectiveFqcConclusion, "pass", StringComparison.OrdinalIgnoreCase)
                || string.Equals(effectiveFqcConclusion, "passed", StringComparison.OrdinalIgnoreCase)
                ? BarcodeQualityStatuses.Qualified
                : null;

            var postResult = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"mes_completion:{receipt.Id}:audit:v{receipt.Version}",
                SourcePage = "mes_completion_receipt",
                SourceId = receipt.Id,
                SourceNo = receipt.ReceiptNo,
                Action = "audit",
                SeqNo = receipt.Version,
                OccurredAt = now,
                Remark = MesCompletionHelper.NormalizeOptional(request?.Remark) ?? receipt.Remark ?? $"工单 {wo.WoNo} 完工入库",
                Commands =
                [
                    PostingCommand.In(
                        key: new InventoryDimensionKey(receipt.MaterialId, receipt.WarehouseId, receipt.LocationId, effectiveLotNo),
                        qty: receipt.Qty,
                        changeType: InventoryChangeTypes.ProductionCompletionInbound,
                        barcodes: barcodeSpecs.Count > 0 ? barcodeSpecs : null,
                        sourceLineId: receipt.Id,
                        qualityStatus: effectiveQualityStatus,
                        remark: $"完工入库单 {receipt.ReceiptNo}",
                        expireDate: effectiveExpireDate)
                ]
            }, ct);

            // 7. 回写工单完工数量与状态
            wo.CompletedQty = Math.Round(Math.Max(wo.GoodQty, newReceiptedQty), 6, MidpointRounding.AwayFromZero);
            if (wo.CompletedQty >= wo.PlanQty)
            {
                wo.Status = MesWorkOrderStatuses.Completed;
                wo.ActualStartAt ??= now;
                wo.ActualEndAt ??= now;
            }
            else if (wo.Status == MesWorkOrderStatuses.Released)
            {
                wo.Status = MesWorkOrderStatuses.InProgress;
                wo.ActualStartAt ??= now;
            }
            wo.Version += 1;
            wo.UpdatedBy = userId;
            wo.UpdatedAt = now;

            await db.Updateable(wo)
                .UpdateColumns(x => new
                {
                    x.CompletedQty,
                    x.Status,
                    x.ActualStartAt,
                    x.ActualEndAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            // 8. 更新完工入库单状态
            receipt.LotNo = effectiveLotNo;
            receipt.ExpireDate = effectiveExpireDate;
            receipt.AutoGenerateBarcodes = needBarcodes;
            receipt.GeneratedBarcodesJson = generatedBarcodes.Count > 0
                ? JsonSerializer.Serialize(generatedBarcodes, AdminJsonOptions.Default)
                : null;
            receipt.IsOverProduce = isOverProduce;
            receipt.OverProduceAuthorizedBy = effectiveAuthBy;
            receipt.OverProduceReason = effectiveOverReason;
            receipt.FqcInspectionId = resolvedFqcId;
            receipt.FqcConclusion = effectiveFqcConclusion ?? (gateResult.Decision == QmsGateDecisions.Pass ? "qualified" : null);
            receipt.BackflushTriggered = backflushTriggered;
            receipt.DocStatus = MesCompletionDocStatuses.Audited;
            receipt.PostingId = postResult.PostingId;
            receipt.AuditedBy = userId;
            receipt.AuditedAt = now;
            if (!string.IsNullOrWhiteSpace(request?.Remark))
            {
                receipt.Remark = request.Remark.Trim();
            }
            receipt.Version += 1;
            receipt.UpdatedBy = userId;
            receipt.UpdatedAt = now;

            await db.Updateable(receipt)
                .UpdateColumns(x => new
                {
                    x.LotNo,
                    x.ExpireDate,
                    x.AutoGenerateBarcodes,
                    x.GeneratedBarcodesJson,
                    x.IsOverProduce,
                    x.OverProduceAuthorizedBy,
                    x.OverProduceReason,
                    x.FqcInspectionId,
                    x.FqcConclusion,
                    x.BackflushTriggered,
                    x.DocStatus,
                    x.PostingId,
                    x.AuditedBy,
                    x.AuditedAt,
                    x.Remark,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            // 9. 自动写入生产谱系 mes_genealogy
            await genealogyService.RecordFromCompletionAsync(receipt, generatedBarcodes, ct);

            // 10. 若工单由销售订单下推且开启库存预留，自动为来源销售订单创建预留
            await AutoReserveForSourceSalesOrderAsync(tenantId, wo, receipt, effectiveLotNo, ct);
    }

    public async Task<CompletionReceiptDto> UnauditReceiptAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var receipt = await RequireReceiptAsync(tenantId, id, ct);
            MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, receipt.WarehouseId);

            if (receipt.DocStatus != MesCompletionDocStatuses.Audited || receipt.PostingId is not > 0)
            {
                throw new BizException("仅已审核过账的完工入库单允许反审核回冲", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var wo = await RequireWorkOrderAsync(tenantId, receipt.WorkOrderId, ct);
            if (wo.Status is MesWorkOrderStatuses.Closed or MesWorkOrderStatuses.Cancelled)
            {
                throw new BizException($"工单 '{wo.WoNo}' 已关闭或取消，禁止反审核完工入库单", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            await ReleaseAutoCreatedReservationsForReceiptAsync(tenantId, wo, receipt, ct);
            await EnsureReceiptUnauditStockAvailableAsync(tenantId, receipt, ct);

            // 1. 回冲成品入库库存（同步恢复已生成条码流转状态）
            var revResult = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"mes_completion:{receipt.Id}:unaudit:v{receipt.Version}",
                SourcePage = "mes_completion_receipt",
                SourceId = receipt.Id,
                SourceNo = receipt.ReceiptNo,
                Action = "unaudit",
                SeqNo = receipt.Version,
                OccurredAt = now,
                Remark = $"反审核完工入库单 {receipt.ReceiptNo}",
                Commands = [PostingCommand.Reverse(receipt.PostingId.Value, $"反审核完工入库单 {receipt.ReceiptNo}")]
            }, ct);

            // 2. 回冲本次完工消耗的 WIP 在制余额（先回冲完工消耗，避免回冲倒扣料时 WIP 变负）
            await ReverseWipForCompletionAsync(tenantId, wo, receipt, revResult.PostingId, ct);

            // 3. 回冲本次完工触发的倒扣料
            if (receipt.BackflushTriggered)
            {
                await backflushService.ReverseBackflushAsync(receipt.Id, ct);
            }

            // 4. 回冲工单完工数量与状态
            var remainingReceiptedQty = await GetAuditedReceiptedQtyAsync(tenantId, wo.Id, excludeReceiptId: receipt.Id, ct);
            wo.CompletedQty = Math.Round(Math.Max(wo.GoodQty, remainingReceiptedQty), 6, MidpointRounding.AwayFromZero);
            if (wo.Status == MesWorkOrderStatuses.Completed && wo.CompletedQty < wo.PlanQty)
            {
                var hasAnyActivity = wo.CompletedQty > 0m || wo.GoodQty > 0m
                    || await db.Queryable<MesWorkOrderMaterial>()
                        .AnyAsync(m => m.TenantId == tenantId && !m.IsDeleted && m.WorkOrderId == wo.Id && (m.IssuedQty > 0m || m.BackflushQty > 0m), ct);
                wo.Status = hasAnyActivity ? MesWorkOrderStatuses.InProgress : MesWorkOrderStatuses.Released;
                wo.ActualEndAt = null;
            }
            wo.Version += 1;
            wo.UpdatedBy = userId;
            wo.UpdatedAt = now;

            await db.Updateable(wo)
                .UpdateColumns(x => new
                {
                    x.CompletedQty,
                    x.Status,
                    x.ActualEndAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            // 5. 标记对应谱系记录失效
            await genealogyService.MarkReversedByCompletionAsync(receipt.Id, ct);

            // 6. 恢复完工入库单为草稿
            receipt.DocStatus = MesCompletionDocStatuses.Draft;
            receipt.ReversedPostingId = revResult.PostingId;
            receipt.BackflushTriggered = false;
            receipt.AuditedBy = null;
            receipt.AuditedAt = null;
            receipt.Version += 1;
            receipt.UpdatedBy = userId;
            receipt.UpdatedAt = now;

            await db.Updateable(receipt)
                .UpdateColumns(x => new
                {
                    x.DocStatus,
                    x.ReversedPostingId,
                    x.BackflushTriggered,
                    x.AuditedBy,
                    x.AuditedAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetReceiptByIdAsync(id, ct);
    }

    // ==================== 内部辅助方法 ====================

    private static string BuildCompletionAutoReserveMarker(string receiptNo)
        => $"完工入库单 {receiptNo} 自动";

    private async Task AutoReserveForSourceSalesOrderAsync(
        long tenantId,
        MesWorkOrder wo,
        MesCompletionReceipt receipt,
        string effectiveLotNo,
        CancellationToken ct)
    {
        if (reservationService is null
            || !string.Equals(wo.SourcePage, SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase)
            || wo.SourceId is not > 0)
        {
            return;
        }

        if (!await reservationService.IsReservationEnabledAsync(tenantId, receipt.WarehouseId, ct))
        {
            return;
        }

        if (!db.DbMaintenance.IsAnyTable("inv_reservation", false)
            || !db.DbMaintenance.IsAnyTable(SalesTables.OrderHeader, false)
            || !db.DbMaintenance.IsAnyTable(SalesTables.OrderLine, false))
        {
            return;
        }

        var order = await db.Queryable<WmsSalOrderHeader>()
            .Where(h => h.TenantId == tenantId
                        && !h.IsDeleted
                        && h.Id == wo.SourceId.Value
                        && h.DocStatus == DocStatuses.Audited)
            .FirstAsync(ct);

        if (order is null)
        {
            return;
        }

        var lines = await db.Queryable<WmsSalOrderLine>()
            .Where(l => l.TenantId == tenantId
                        && !l.IsDeleted
                        && l.HeaderId == order.Id
                        && l.MaterialId == receipt.MaterialId)
            .OrderBy(l => l.Sort)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var openLines = lines
            .Where(l => l.Qty - l.ExecutedQty > 0m)
            .OrderByDescending(l => wo.SourceLineId.HasValue && l.Id == wo.SourceLineId.Value)
            .ThenBy(l => l.Sort)
            .ThenBy(l => l.Id)
            .ToList();

        if (openLines.Count == 0)
        {
            return;
        }

        var activeReservations = await db.Queryable<InvReservation>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.SourcePage == SalesDocTypes.Order
                        && r.SourceId == order.Id
                        && r.Status == InventoryReservationStatuses.Active)
            .ToListAsync(ct);

        var reservedByLine = activeReservations
            .Where(r => r.SourceLineId.HasValue)
            .GroupBy(r => r.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.RemainingQty));

        var remainingReceiptQty = receipt.Qty;
        var requests = new List<ReserveStockRequest>();
        var marker = BuildCompletionAutoReserveMarker(receipt.ReceiptNo);

        foreach (var line in openLines)
        {
            if (remainingReceiptQty <= 0m)
            {
                break;
            }

            var unshippedQty = Math.Max(0m, line.Qty - line.ExecutedQty);
            var alreadyReserved = reservedByLine.GetValueOrDefault(line.Id, 0m);
            var lineNeedReserveQty = Math.Round(Math.Max(0m, unshippedQty - alreadyReserved), 6, MidpointRounding.AwayFromZero);
            if (lineNeedReserveQty <= 0m)
            {
                continue;
            }

            var take = Math.Round(Math.Min(remainingReceiptQty, lineNeedReserveQty), 6, MidpointRounding.AwayFromZero);
            if (take <= 0m)
            {
                continue;
            }

            requests.Add(new ReserveStockRequest
            {
                MaterialId = receipt.MaterialId,
                WarehouseId = receipt.WarehouseId,
                LocationId = receipt.LocationId,
                LotNo = effectiveLotNo,
                Qty = take,
                SourcePage = SalesDocTypes.Order,
                SourceId = order.Id,
                SourceLineId = line.Id,
                SourceNo = order.DocNo,
                Remark = $"{marker}为销售订单 {order.DocNo} 创建预留"
            });

            remainingReceiptQty -= take;
        }

        if (requests.Count > 0)
        {
            await reservationService.ReserveBatchAsync(requests, ct);
        }
    }

    private async Task ReleaseAutoCreatedReservationsForReceiptAsync(
        long tenantId,
        MesWorkOrder wo,
        MesCompletionReceipt receipt,
        CancellationToken ct)
    {
        if (reservationService is null || !db.DbMaintenance.IsAnyTable("inv_reservation", false))
        {
            return;
        }

        var normalizedLot = InventoryLotHelper.NormalizeLotNo(receipt.LotNo);
        var marker = BuildCompletionAutoReserveMarker(receipt.ReceiptNo);

        var query = db.Queryable<InvReservation>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.Status == InventoryReservationStatuses.Active
                        && r.SourcePage == SalesDocTypes.Order
                        && r.MaterialId == receipt.MaterialId
                        && r.WarehouseId == receipt.WarehouseId
                        && r.LocationId == receipt.LocationId
                        && r.LotNo == normalizedLot);

        if (string.Equals(wo.SourcePage, SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase) && wo.SourceId is > 0)
        {
            var sourceId = wo.SourceId.Value;
            query = query.Where(r => r.SourceId == sourceId);
        }

        var candidates = await query.OrderBy(r => r.Id).ToListAsync(ct);
        var matched = candidates
            .Where(r => r.RemainingQty > 0m
                        && !string.IsNullOrWhiteSpace(r.Remark)
                        && r.Remark.Contains(marker, StringComparison.Ordinal))
            .ToList();

        foreach (var res in matched)
        {
            await reservationService.ReleaseByIdAsync(
                res.Id,
                res.RemainingQty,
                $"反审核完工入库单 {receipt.ReceiptNo} 自动释放预留",
                ct);
        }
    }

    private async Task EnsureReceiptUnauditStockAvailableAsync(
        long tenantId,
        MesCompletionReceipt receipt,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("inv_balance", false))
        {
            return;
        }

        var normalizedLot = InventoryLotHelper.NormalizeLotNo(receipt.LotNo);
        var balance = await db.Queryable<InvBalance>()
            .Where(b => b.TenantId == tenantId
                        && !b.IsDeleted
                        && b.MaterialId == receipt.MaterialId
                        && b.WarehouseId == receipt.WarehouseId
                        && b.LocationId == receipt.LocationId
                        && b.LotNo == normalizedLot)
            .FirstAsync(ct);

        var available = balance?.Available ?? 0m;
        if (available >= receipt.Qty)
        {
            return;
        }

        var downstreamDocs = await FindDownstreamOutboundDocNosAsync(tenantId, receipt, normalizedLot, ct);
        if (downstreamDocs.Count > 0)
        {
            var docList = string.Join("、", downstreamDocs);
            var lotDisplay = string.IsNullOrWhiteSpace(normalizedLot) ? "空批次" : normalizedLot;
            throw new BizException(
                $"完工入库单「{receipt.ReceiptNo}」的批次「{lotDisplay}」已被下游单据（{docList}）出库占用，当前可用库存 {available:0.####} 不足，请先反审核对应下游单据后再反审核完工入库",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }
    }

    private async Task<List<string>> FindDownstreamOutboundDocNosAsync(
        long tenantId,
        MesCompletionReceipt receipt,
        string normalizedLot,
        CancellationToken ct)
    {
        var results = new List<string>();
        await CollectAuditedOutboundDocNosAsync<WmsSalDeliveryHeader, WmsSalDeliveryLine>(
            tenantId, SalesTables.DeliveryHeader, SalesTables.DeliveryLine, receipt, normalizedLot, results, ct);
        await CollectAuditedOutboundDocNosAsync<WmsTransferHeader, WmsTransferLine>(
            tenantId, TransferTables.TransferHeader, TransferTables.TransferLine, receipt, normalizedLot, results, ct);
        await CollectAuditedOutboundDocNosAsync<WmsOthOutHeader, WmsOthOutLine>(
            tenantId, OtherScrapTables.OthOutHeader, OtherScrapTables.OthOutLine, receipt, normalizedLot, results, ct);
        await CollectAuditedOutboundDocNosAsync<WmsMoveHeader, WmsMoveLine>(
            tenantId, TransferTables.MoveHeader, TransferTables.MoveLine, receipt, normalizedLot, results, ct);
        await CollectAuditedOutboundDocNosAsync<WmsScrapHeader, WmsScrapLine>(
            tenantId, OtherScrapTables.ScrapHeader, OtherScrapTables.ScrapLine, receipt, normalizedLot, results, ct);

        if (results.Count == 0
            && db.DbMaintenance.IsAnyTable("inv_ledger", false)
            && db.DbMaintenance.IsAnyTable("inv_posting", false))
        {
            var outLedgers = await db.Queryable<InvLedger>()
                .Where(l => l.TenantId == tenantId
                            && !l.IsDeleted
                            && l.MaterialId == receipt.MaterialId
                            && l.WarehouseId == receipt.WarehouseId
                            && l.LocationId == receipt.LocationId
                            && l.LotNo == normalizedLot
                            && l.Direction == InventoryDirections.Out
                            && l.SourceId != receipt.Id)
                .OrderByDescending(l => l.Id)
                .ToListAsync(ct);

            if (outLedgers.Count > 0)
            {
                var postingIds = outLedgers.Select(l => l.PostingId).Distinct().ToList();
                var activePostingIds = (await db.Queryable<InvPosting>()
                        .Where(p => postingIds.Contains(p.Id) && !p.IsReversed)
                        .Select(p => p.Id)
                        .ToListAsync(ct))
                    .ToHashSet();

                foreach (var ledger in outLedgers)
                {
                    if (activePostingIds.Contains(ledger.PostingId)
                        && !string.IsNullOrWhiteSpace(ledger.SourceNo)
                        && !results.Contains(ledger.SourceNo, StringComparer.Ordinal))
                    {
                        results.Add(ledger.SourceNo);
                    }
                }
            }
        }

        return results;
    }

    private async Task CollectAuditedOutboundDocNosAsync<THeader, TLine>(
        long tenantId,
        string headerTable,
        string lineTable,
        MesCompletionReceipt receipt,
        string normalizedLot,
        List<string> results,
        CancellationToken ct)
        where THeader : WmsDocumentHeaderBase, new()
        where TLine : WmsDocumentLineBase, new()
    {
        if (!db.DbMaintenance.IsAnyTable(headerTable, false) || !db.DbMaintenance.IsAnyTable(lineTable, false))
        {
            return;
        }

        var candidateLines = await db.Queryable<TLine>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.MaterialId == receipt.MaterialId)
            .ToListAsync(ct);

        if (candidateLines.Count == 0)
        {
            return;
        }

        var matchedLines = candidateLines
            .Where(l => (!l.LocationId.HasValue || l.LocationId.Value == receipt.LocationId)
                        && (string.IsNullOrEmpty(normalizedLot)
                            ? string.IsNullOrWhiteSpace(l.LotNo)
                            : string.Equals(InventoryLotHelper.NormalizeLotNo(l.LotNo), normalizedLot, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matchedLines.Count == 0)
        {
            return;
        }

        var headerIds = matchedLines.Select(l => l.HeaderId).Distinct().ToList();
        var headers = (await db.Queryable<THeader>()
                .Where(h => h.TenantId == tenantId
                            && !h.IsDeleted
                            && headerIds.Contains(h.Id)
                            && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
                .ToListAsync(ct))
            .ToDictionary(h => h.Id);

        foreach (var line in matchedLines)
        {
            if (!headers.TryGetValue(line.HeaderId, out var header))
            {
                continue;
            }

            var lineWh = line.WarehouseId ?? header.WarehouseId;
            if (lineWh.HasValue && lineWh.Value != receipt.WarehouseId)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(header.DocNo) && !results.Contains(header.DocNo, StringComparer.Ordinal))
            {
                results.Add(header.DocNo);
            }
        }
    }

    private async Task<List<GeneratedBarcodeInfoDto>> ResolveOrGenerateBarcodesAsync(
        long tenantId,
        MesCompletionReceipt receipt,
        MdMaterial material,
        string controlType,
        string effectiveLotNo,
        CancellationToken ct)
    {
        var existing = ParseGeneratedBarcodes(receipt.GeneratedBarcodesJson);
        if (existing.Count > 0)
        {
            var existingIds = existing.Select(x => x.BarcodeId).ToList();
            var dbBarcodes = await db.Queryable<BcBarcode>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && existingIds.Contains(b.Id))
                .ToListAsync(ct);

            if (dbBarcodes.Count == existing.Count
                && dbBarcodes.All(b =>
                    string.Equals(b.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(b.FlowStatus, BarcodeFlowStatuses.Created, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(InventoryLotHelper.NormalizeLotNo(b.LotNo), effectiveLotNo, StringComparison.Ordinal))
                && dbBarcodes.Sum(b => b.Qty) == receipt.Qty)
            {
                return existing;
            }
        }

        var kind = string.Equals(controlType, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase)
            ? BarcodeKinds.Unit
            : BarcodeKinds.Lot;

        var genRes = await barcodeGenerationService.GenerateOrPreviewAsync(new BarcodeGenerateRequest
        {
            PreviewOnly = false,
            Kind = kind,
            MaterialId = material.Id,
            LotNo = string.IsNullOrWhiteSpace(effectiveLotNo) ? null : effectiveLotNo,
            TotalQty = receipt.Qty,
            PerPackQty = kind == BarcodeKinds.Lot ? receipt.Qty : 1m,
            ProduceDate = receipt.ProduceDate,
            SourcePage = "mes_completion_receipt",
            SourceId = receipt.Id,
            SourceLineId = receipt.Id,
            Remark = $"完工入库单 {receipt.ReceiptNo} 自动生码",
            IdempotencyKey = $"mes_completion:{receipt.Id}:bc:v{receipt.Version}",
            BizDedupKey = $"mes_completion:{receipt.Id}:bc:v{receipt.Version}"
        }, ct);

        return genRes.Barcodes.Select(b => new GeneratedBarcodeInfoDto
        {
            BarcodeId = b.Id,
            Code = b.Code,
            Kind = b.Kind,
            LotNo = b.LotNo,
            Qty = b.Qty
        }).ToList();
    }

    private async Task<bool> ExecutePendingBackflushAsync(
        long tenantId,
        MesWorkOrder wo,
        MesCompletionReceipt receipt,
        decimal newCompletedQty,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("mes_backflush_log", false))
        {
            return false;
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .ToListAsync(ct);

        var backflushMats = woMats
            .Where(m => string.Equals(m.IssueMode, BomIssueModes.Backflush, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (backflushMats.Count == 0)
        {
            return false;
        }

        var maxPendingUnits = 0m;
        foreach (var mat in backflushMats)
        {
            var unitReq = mat.UnitQty * (1m + mat.ScrapRate);
            if (unitReq <= 0m)
            {
                continue;
            }

            var coveredUnits = mat.BackflushQty / unitReq;
            var pendingUnits = Math.Max(0m, newCompletedQty - coveredUnits);
            if (pendingUnits > maxPendingUnits)
            {
                maxPendingUnits = pendingUnits;
            }
        }

        var producedForBackflush = Math.Round(maxPendingUnits, 6, MidpointRounding.AwayFromZero);
        if (producedForBackflush <= 0m)
        {
            return false;
        }

        var bfResult = await backflushService.ExecuteBackflushAsync(new BackflushRequest
        {
            WorkOrderId = wo.Id,
            ReportId = receipt.Id,
            TriggerType = MesBackflushTriggerTypes.Completion,
            ProducedQty = producedForBackflush,
            Remark = $"完工入库单 {receipt.ReceiptNo} 自动倒扣料"
        }, ct);

        return bfResult.Logs.Count > 0;
    }

    private async Task ConsumeWipForCompletionAsync(
        long tenantId,
        MesWorkOrder wo,
        MesCompletionReceipt receipt,
        decimal alreadyReceiptedQty,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("mes_wip_balance", false))
        {
            return;
        }

        var balances = await db.Queryable<MesWipBalance>()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.WorkOrderId == wo.Id && b.WipQty > 0m)
            .OrderBy(b => b.LineSideWarehouseId)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        if (balances.Count == 0)
        {
            return;
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var remainingNeedByMat = new Dictionary<long, decimal>();
        foreach (var matId in balances.Select(b => b.MaterialId).Distinct())
        {
            var matchedWoMat = FindMatchingWoMaterial(woMats, matId);
            if (matchedWoMat is not null)
            {
                var unitConsume = matchedWoMat.UnitQty * (1m + matchedWoMat.ScrapRate);
                var ideal = Math.Round(receipt.Qty * unitConsume, 6, MidpointRounding.AwayFromZero);
                remainingNeedByMat[matId] = ideal;
            }
            else
            {
                var matTotalWip = balances.Where(b => b.MaterialId == matId).Sum(b => b.WipQty);
                var remainingPlan = Math.Max(receipt.Qty, wo.PlanQty - alreadyReceiptedQty);
                var ratio = Math.Min(1m, receipt.Qty / remainingPlan);
                remainingNeedByMat[matId] = Math.Round(matTotalWip * ratio, 6, MidpointRounding.AwayFromZero);
            }
        }

        foreach (var bal in balances)
        {
            var need = remainingNeedByMat.GetValueOrDefault(bal.MaterialId, 0m);
            if (need <= 0m || bal.WipQty <= 0m)
            {
                continue;
            }

            var consume = Math.Min(bal.WipQty, need);
            consume = Math.Round(consume, 6, MidpointRounding.AwayFromZero);
            if (consume <= 0m)
            {
                continue;
            }

            remainingNeedByMat[bal.MaterialId] = need - consume;

            await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = wo.Id,
                MaterialId = bal.MaterialId,
                UomId = bal.UomId,
                LineSideWarehouseId = bal.LineSideWarehouseId,
                MoveType = MesWipMoveTypes.Completion,
                Qty = consume,
                SourcePage = "mes_completion_receipt",
                SourceId = receipt.Id,
                SourceNo = receipt.ReceiptNo,
                Remark = $"完工入库单 {receipt.ReceiptNo} 消耗在制"
            }, ct);
        }
    }

    private async Task ReverseWipForCompletionAsync(
        long tenantId,
        MesWorkOrder wo,
        MesCompletionReceipt receipt,
        long reversedPostingId,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("mes_wip_ledger", false))
        {
            return;
        }

        var completionLedgers = await db.Queryable<MesWipLedger>()
            .Where(l => l.TenantId == tenantId
                        && !l.IsDeleted
                        && l.WorkOrderId == wo.Id
                        && l.SourcePage == "mes_completion_receipt"
                        && l.SourceId == receipt.Id
                        && l.MoveType == MesWipMoveTypes.Completion)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        if (completionLedgers.Count == 0)
        {
            return;
        }

        var existingReversals = await db.Queryable<MesWipLedger>()
            .Where(l => l.TenantId == tenantId
                        && !l.IsDeleted
                        && l.WorkOrderId == wo.Id
                        && l.SourcePage == "mes_completion_receipt"
                        && l.SourceId == receipt.Id
                        && l.MoveType == MesWipMoveTypes.CompletionReversal)
            .ToListAsync(ct);

        // 计算已回冲净额，防止重复回冲
        var netConsumedByDim = new Dictionary<(long MaterialId, long LineSideWhId), decimal>();
        foreach (var l in completionLedgers)
        {
            var key = (l.MaterialId, l.LineSideWarehouseId);
            netConsumedByDim[key] = netConsumedByDim.GetValueOrDefault(key, 0m) + Math.Abs(l.QtyDelta);
        }

        foreach (var r in existingReversals)
        {
            var key = (r.MaterialId, r.LineSideWarehouseId);
            netConsumedByDim[key] = netConsumedByDim.GetValueOrDefault(key, 0m) - Math.Abs(r.QtyDelta);
        }

        foreach (var ((matId, lineSideWhId), qtyToRestore) in netConsumedByDim)
        {
            if (qtyToRestore <= 0m)
            {
                continue;
            }

            await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = wo.Id,
                MaterialId = matId,
                LineSideWarehouseId = lineSideWhId,
                MoveType = MesWipMoveTypes.CompletionReversal,
                Qty = qtyToRestore,
                SourcePage = "mes_completion_receipt",
                SourceId = receipt.Id,
                SourceNo = receipt.ReceiptNo,
                PostingId = reversedPostingId,
                Remark = $"反审核完工入库单 {receipt.ReceiptNo} 回冲在制"
            }, ct);
        }
    }

    private static MesWorkOrderMaterial? FindMatchingWoMaterial(
        IReadOnlyList<MesWorkOrderMaterial> woMats,
        long materialId)
    {
        var primary = woMats.FirstOrDefault(m => m.MaterialId == materialId);
        if (primary is not null)
        {
            return primary;
        }

        foreach (var m in woMats)
        {
            if (string.IsNullOrWhiteSpace(m.SubstitutesJson))
            {
                continue;
            }

            try
            {
                var subs = JsonSerializer.Deserialize<List<Admin.Server.Features.Mes.WorkOrders.Services.WorkOrderSubstituteSnapshotDto>>(
                    m.SubstitutesJson, AdminJsonOptions.Default);
                if (subs?.Any(s => s.SubstituteMaterialId == materialId) == true)
                {
                    return m;
                }
            }
            catch
            {
                // ignore invalid json
            }
        }

        return null;
    }

    private async Task<MesCompletionReceipt> RequireReceiptAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesCompletionReceipt>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("完工入库单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesWorkOrder> RequireWorkOrderAsync(long tenantId, long workOrderId, CancellationToken ct)
        => await db.Queryable<MesWorkOrder>()
               .Where(w => w.Id == workOrderId && w.TenantId == tenantId && !w.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("关联生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    /// <summary>
    /// 确定工单可正常完工入库的上限数量：
    /// 若工单已有末道工序完工报工（<c>wo.GoodQty &gt; 0</c> 或末道工序已有产出），上限取 <c>min(PlanQty, GoodQty)</c>；
    /// 若工单尚无工序或无报工直接完工入库，则沿用 <c>PlanQty</c> 以兼容既有直接入库流程。
    /// </summary>
    private async Task<decimal> ResolveNormalCompletionCapQtyAsync(
        long tenantId,
        MesWorkOrder wo,
        CancellationToken ct)
    {
        var finalOp = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderByDescending(o => o.StepSeq)
            .FirstAsync(ct);

        var hasFinalReport = wo.GoodQty > 0m
            || (finalOp is not null && (finalOp.GoodQty + finalOp.NgQty + finalOp.ScrapQty) > 0m);

        var cap = hasFinalReport
            ? Math.Min(wo.PlanQty, wo.GoodQty)
            : wo.PlanQty;

        return Math.Round(Math.Max(0m, cap), 6, MidpointRounding.AwayFromZero);
    }

    /// <summary>统计工单已审核生效的完工入库单累计数量（不含已取消/草稿与指定排除单据）。</summary>
    private async Task<decimal> GetAuditedReceiptedQtyAsync(
        long tenantId,
        long workOrderId,
        long? excludeReceiptId,
        CancellationToken ct)
    {
        var q = db.Queryable<MesCompletionReceipt>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.WorkOrderId == workOrderId
                        && r.DocStatus == MesCompletionDocStatuses.Audited);

        if (excludeReceiptId is > 0)
        {
            var exId = excludeReceiptId.Value;
            q = q.Where(r => r.Id != exId);
        }

        var sum = await q.SumAsync(r => r.Qty);
        return Math.Round(sum, 6, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 计算 FQC 检验单可放行入库的合格量上限：
    /// 若为抽样检验且样本全部合格（<c>SampleQty &lt; LotQty</c> 且 <c>QualifiedQty + UnqualifiedQty == SampleQty</c>），按抽样整批接收口径放行净批量（<c>LotQty - UnqualifiedQty</c>）；
    /// 否则（全检或显式按批量维度录入合格/不合格数量）按 <c>min(QualifiedQty, LotQty - UnqualifiedQty)</c> 限制。
    /// </summary>
    private static decimal ResolveFqcAllowableQty(QmStageInspection fqc)
    {
        var lotNetQty = Math.Max(0m, fqc.LotQty - fqc.UnqualifiedQty);
        var isSamplingAcceptance = fqc.LotQty > 0m
            && fqc.SampleQty > 0m
            && fqc.SampleQty < fqc.LotQty
            && fqc.QualifiedQty > 0m
            && fqc.QualifiedQty + fqc.UnqualifiedQty == fqc.SampleQty;

        if (isSamplingAcceptance)
        {
            return Math.Round(lotNetQty, 6, MidpointRounding.AwayFromZero);
        }

        var effectiveQualified = fqc.QualifiedQty > 0m
            ? Math.Min(fqc.QualifiedQty, lotNetQty)
            : 0m;
        return Math.Round(Math.Max(0m, effectiveQualified), 6, MidpointRounding.AwayFromZero);
    }

    /// <summary>统计指定 FQC 检验单已被已审核完工入库单占用的累计数量（不含已取消/草稿与指定排除单据）。</summary>
    private async Task<decimal> GetAuditedReceiptedQtyByFqcAsync(
        long tenantId,
        long fqcInspectionId,
        long? excludeReceiptId,
        CancellationToken ct)
    {
        var q = db.Queryable<MesCompletionReceipt>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.FqcInspectionId == fqcInspectionId
                        && r.DocStatus == MesCompletionDocStatuses.Audited);

        if (excludeReceiptId is > 0)
        {
            var exId = excludeReceiptId.Value;
            q = q.Where(r => r.Id != exId);
        }

        var sum = await q.SumAsync(r => r.Qty);
        return Math.Round(sum, 6, MidpointRounding.AwayFromZero);
    }

    private async Task EnsureFqcQuotaSufficientAsync(
        long tenantId,
        QmStageInspection fqc,
        long receiptId,
        decimal receiptQty,
        CancellationToken ct)
    {
        var allowableQty = ResolveFqcAllowableQty(fqc);
        var usedQty = await GetAuditedReceiptedQtyByFqcAsync(tenantId, fqc.Id, excludeReceiptId: receiptId, ct);
        ValidateFqcQuota(fqc, allowableQty, usedQty, receiptQty);
    }

    private static void ValidateFqcQuota(
        QmStageInspection fqc,
        decimal allowableQty,
        decimal usedQty,
        decimal receiptQty)
    {
        var projectedQty = Math.Round(usedQty + receiptQty, 6, MidpointRounding.AwayFromZero);
        if (projectedQty > allowableQty)
        {
            var remainingQty = Math.Round(Math.Max(0m, allowableQty - usedQty), 6, MidpointRounding.AwayFromZero);
            throw new BizException(
                $"FQC 检验单「{fqc.InspectNo}」可入库合格量不足：本次入库 {receiptQty:0.####}，已占用 {usedQty:0.####}，累计 {projectedQty:0.####} 超出合格量上限 {allowableQty:0.####}（剩余可用 {remainingQty:0.####}）",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }
    }

    private async Task<long?> ResolveAndValidateAutoFqcQuotaAsync(
        long tenantId,
        MesWorkOrder wo,
        MesCompletionReceipt receipt,
        long? gateMatchedInspectionId,
        CancellationToken ct)
    {
        var receiptLot = string.IsNullOrWhiteSpace(receipt.LotNo) ? null : receipt.LotNo.Trim();
        var rawCandidates = await db.Queryable<QmStageInspection>()
            .Where(x => x.TenantId == tenantId
                        && !x.IsDeleted
                        && x.Stage == QmsStages.Fqc
                        && x.MaterialId == wo.MaterialId
                        && (x.WorkOrderId == wo.Id || x.SourceId == wo.Id))
            .OrderByDescending(x => x.Id)
            .ToListAsync(ct);

        var candidates = rawCandidates
            .Where(x => (x.WorkOrderId is > 0 ? x.WorkOrderId.Value == wo.Id : x.SourceId == wo.Id)
                        && string.Equals(x.Result, QmsStageInspectResults.Pass, StringComparison.OrdinalIgnoreCase)
                        && (!x.IsWipFrozen || x.WipFreezeReleased)
                        && (string.IsNullOrWhiteSpace(x.LotNo)
                            || (receiptLot is not null && string.Equals(x.LotNo.Trim(), receiptLot, StringComparison.OrdinalIgnoreCase))))
            .ToList();

        if (candidates.Count == 0)
        {
            if (gateMatchedInspectionId is > 0)
            {
                var matched = await db.Queryable<QmStageInspection>()
                    .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Stage == QmsStages.Fqc && x.Id == gateMatchedInspectionId.Value)
                    .FirstAsync(ct);
                if (matched is not null)
                {
                    await EnsureFqcQuotaSufficientAsync(tenantId, matched, receipt.Id, receipt.Qty, ct);
                }
            }

            return gateMatchedInspectionId;
        }

        var ordered = candidates
            .OrderByDescending(x => receiptLot is not null
                && !string.IsNullOrWhiteSpace(x.LotNo)
                && string.Equals(x.LotNo.Trim(), receiptLot, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => gateMatchedInspectionId is > 0 && x.Id == gateMatchedInspectionId.Value)
            .ThenByDescending(x => x.Id)
            .ToList();

        var nullableCandidateIds = ordered.Select(c => (long?)c.Id).ToList();
        var usedReceipts = await db.Queryable<MesCompletionReceipt>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.DocStatus == MesCompletionDocStatuses.Audited
                        && r.Id != receipt.Id
                        && nullableCandidateIds.Contains(r.FqcInspectionId))
            .ToListAsync(ct);

        var usedByFqc = usedReceipts
            .Where(r => r.FqcInspectionId is > 0)
            .GroupBy(r => r.FqcInspectionId!.Value)
            .ToDictionary(
                g => g.Key,
                g => Math.Round(g.Sum(x => x.Qty), 6, MidpointRounding.AwayFromZero));

        foreach (var cand in ordered)
        {
            var allowable = ResolveFqcAllowableQty(cand);
            var used = usedByFqc.GetValueOrDefault(cand.Id, 0m);
            var projected = Math.Round(used + receipt.Qty, 6, MidpointRounding.AwayFromZero);
            if (projected <= allowable)
            {
                return cand.Id;
            }
        }

        var primary = ordered[0];
        ValidateFqcQuota(
            primary,
            ResolveFqcAllowableQty(primary),
            usedByFqc.GetValueOrDefault(primary.Id, 0m),
            receipt.Qty);

        return primary.Id;
    }

    private static void ValidateWorkOrderAcceptsCompletion(MesWorkOrder wo)
    {
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Completed))
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，不允许执行完工入库",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }
    }

    private static List<GeneratedBarcodeInfoDto> ParseGeneratedBarcodes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<GeneratedBarcodeInfoDto>>(json, AdminJsonOptions.Default) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private async Task<List<CompletionReceiptDto>> MapReceiptDtosAsync(
        long tenantId,
        IReadOnlyList<MesCompletionReceipt> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var woIds = rows.Select(r => r.WorkOrderId).Distinct().ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var authUserIds = rows.Where(r => r.OverProduceAuthorizedBy is > 0)
            .Select(r => r.OverProduceAuthorizedBy!.Value)
            .Distinct()
            .ToList();

        var woMap = (await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomIds = matMap.Values.Select(m => m.StockUomId).Where(id => id > 0).Distinct().ToList();
        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        var whMap = (await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var locMap = (await db.Queryable<MdLocation>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted && locIds.Contains(l.Id))
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var userMap = new Dictionary<long, SysUser>();
        if (authUserIds.Count > 0)
        {
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                userMap = (await db.Queryable<SysUser>()
                        .Where(u => !u.IsDeleted && authUserIds.Contains(u.Id))
                        .ToListAsync(ct))
                    .ToDictionary(u => u.Id);
            }
        }

        return rows.Select(r =>
        {
            woMap.TryGetValue(r.WorkOrderId, out var wo);
            matMap.TryGetValue(r.MaterialId, out var mat);
            uomMap.TryGetValue(mat?.StockUomId ?? 0, out var uom);
            whMap.TryGetValue(r.WarehouseId, out var wh);
            locMap.TryGetValue(r.LocationId, out var loc);
            SysUser? authUser = null;
            if (r.OverProduceAuthorizedBy is > 0)
            {
                userMap.TryGetValue(r.OverProduceAuthorizedBy.Value, out authUser);
            }

            return new CompletionReceiptDto
            {
                Id = r.Id,
                OrgId = r.OrgId,
                ReceiptNo = r.ReceiptNo,
                WorkOrderId = r.WorkOrderId,
                WoNo = r.WoNo,
                WorkOrderPlanQty = wo?.PlanQty ?? 0m,
                WorkOrderCompletedQty = wo?.CompletedQty ?? 0m,
                WorkOrderStatus = wo?.Status ?? string.Empty,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialControlType = mat?.ControlType ?? MaterialControlTypes.Lot,
                UomId = mat?.StockUomId ?? 0L,
                UomName = uom?.Name ?? string.Empty,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = r.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LocationName = loc?.Name ?? string.Empty,
                LotNo = r.LotNo,
                ProduceDate = r.ProduceDate,
                ExpireDate = r.ExpireDate,
                Qty = r.Qty,
                AutoGenerateBarcodes = r.AutoGenerateBarcodes,
                GeneratedBarcodesJson = r.GeneratedBarcodesJson,
                GeneratedBarcodes = ParseGeneratedBarcodes(r.GeneratedBarcodesJson),
                IsOverProduce = r.IsOverProduce,
                OverProduceAuthorizedBy = r.OverProduceAuthorizedBy,
                OverProduceAuthorizedByName = authUser?.Name ?? authUser?.Account,
                OverProduceReason = r.OverProduceReason,
                FqcInspectionId = r.FqcInspectionId,
                FqcConclusion = r.FqcConclusion,
                BackflushTriggered = r.BackflushTriggered,
                DocStatus = r.DocStatus,
                PostingId = r.PostingId,
                ReversedPostingId = r.ReversedPostingId,
                AuditedBy = r.AuditedBy,
                AuditedAt = r.AuditedAt,
                Remark = r.Remark,
                Version = r.Version,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }
}
