using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Services;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.StageInspections.Services;

/// <summary>
/// 阶段质量检验服务实现（S6 B6-03 IPQC 首/巡/末检与在制冻结 + B6-04 FQC/OQC 检验）。
/// </summary>
public sealed class QmStageInspectionService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDbLockManager dbLockManager,
    ISerialNumberGenerator serialGenerator,
    IInspectPlanService inspectPlanService,
    ISamplingEngine samplingEngine,
    IQmNcService? ncService = null,
    ITaskService? taskService = null,
    TimeProvider? timeProvider = null) : IQmStageInspectionService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    private long ResolveUserId() => currentUser.UserId ?? 0;

    public async Task<PagedResult<StageInspectionDto>> GetPageAsync(
        StageInspectionPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var stage = string.IsNullOrWhiteSpace(query.Stage) ? null : QmsStages.Normalize(query.Stage);
        var subType = string.IsNullOrWhiteSpace(query.SubType) ? null : query.SubType.Trim().ToLowerInvariant();
        var result = string.IsNullOrWhiteSpace(query.Result) ? null : QmsStageInspectResults.Normalize(query.Result);
        var keyword = query.Keyword?.Trim();

        List<long>? matchedMaterialIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            matchedMaterialIds = await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && (m.Code.Contains(keyword) || m.Name.Contains(keyword)))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var q = db.Queryable<QmStageInspection>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .WhereIF(!string.IsNullOrEmpty(stage), x => x.Stage == stage)
            .WhereIF(!string.IsNullOrEmpty(subType), x => x.SubType == subType)
            .WhereIF(!string.IsNullOrEmpty(result), x => x.Result == result)
            .WhereIF(query.IsWipFrozen.HasValue, x => x.IsWipFrozen == query.IsWipFrozen!.Value)
            .WhereIF(query.WorkOrderId is > 0, x => x.WorkOrderId == query.WorkOrderId!.Value)
            .WhereIF(query.WoOperationId is > 0, x => x.WoOperationId == query.WoOperationId!.Value)
            .WhereIF(query.MaterialId is > 0, x => x.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.PartnerId is > 0, x => x.PartnerId == query.PartnerId!.Value)
            .WhereIF(!string.IsNullOrWhiteSpace(query.SourcePage), x => x.SourcePage == query.SourcePage!.Trim())
            .WhereIF(query.SourceId is > 0, x => x.SourceId == query.SourceId!.Value)
            .WhereIF(!string.IsNullOrEmpty(keyword), x =>
                x.InspectNo.Contains(keyword!)
                || (x.SourceNo != null && x.SourceNo.Contains(keyword!))
                || (x.LotNo != null && x.LotNo.Contains(keyword!))
                || (matchedMaterialIds != null && matchedMaterialIds.Contains(x.MaterialId)))
            .OrderByDescending(x => x.CreatedAt)
            .OrderByDescending(x => x.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(page, pageSize, total, ct);
        var items = await MapDtosAsync(tenantId, rows, includeItems: false, ct);

        return new PagedResult<StageInspectionDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<StageInspectionDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var entity = await RequireInspectionAsync(tenantId, id, ct);
        return (await MapDtosAsync(tenantId, [entity], includeItems: true, ct))[0];
    }

    public async Task<StageInspectionPreviewDto> PreviewSamplingAsync(
        StageInspectionPreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stage = NormalizeStageForStageInspect(request.Stage);
        if (request.MaterialId <= 0)
            throw new BizException("必须指定有效的物料", 422, 422);

        var lotQty = request.LotQty > 0m ? request.LotQty : 1m;
        var partnerId = request.PartnerId is > 0 ? request.PartnerId : null;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var resolvedPlan = await inspectPlanService.ResolvePlanAsync(stage, request.MaterialId, partnerId, now, ct);
        var sampling = await CalculateSamplingForPlanAsync(stage, request.MaterialId, partnerId, lotQty, resolvedPlan, ct);

        return new StageInspectionPreviewDto
        {
            PlanId = resolvedPlan?.PlanId,
            PlanCode = resolvedPlan?.PlanCode,
            PlanName = resolvedPlan?.PlanName,
            SamplingMode = sampling.SamplingMode,
            SampleQty = sampling.SampleQty,
            Ac = sampling.Ac,
            Re = sampling.Re,
            CodeLetter = sampling.CodeLetter,
            Severity = sampling.Severity ?? QmsAqlSeverities.Normal,
            Description = sampling.Description,
            Items = resolvedPlan is null
                ? []
                : resolvedPlan.Items.Select(it => new StageInspectionItemDraftDto
                {
                    Seq = it.Seq,
                    PlanItemId = it.PlanItemId,
                    InspectItemId = it.InspectItemId,
                    ItemCode = it.ItemCode,
                    ItemName = it.ItemName,
                    InspectType = it.InspectType,
                    TargetValue = it.TargetValue,
                    LowerLimit = it.LowerLimit,
                    UpperLimit = it.UpperLimit,
                    Unit = it.Unit,
                    DefectLevel = it.DefectLevel,
                    IsMandatory = it.IsMandatory
                }).ToList()
        };
    }

    public async Task<StageInspectionDto> CreateAsync(
        CreateStageInspectionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var orgId = currentUser.OrgId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var stage = NormalizeStageForStageInspect(request.Stage);
        var subType = QmsStageInspectSubTypes.Normalize(stage, request.SubType);
        if (!QmsStageInspectSubTypes.IsValidForStage(stage, subType))
        {
            throw new BizException($"检验阶段 {stage} 不支持子类型 '{request.SubType}'", 422, 422);
        }

        var resolvedContext = await ResolveCreationContextAsync(tenantId, stage, request, ct);
        var materialId = resolvedContext.MaterialId;
        if (materialId <= 0)
        {
            throw new BizException("必须指定有效的检验物料或关联工单/发货单", 422, 422);
        }

        var matExists = await db.Queryable<MdMaterial>()
            .AnyAsync(m => m.Id == materialId && m.TenantId == tenantId && !m.IsDeleted, ct);
        if (!matExists)
        {
            throw new BizException($"物料 ID={materialId} 不存在", 422, 422);
        }

        var partnerId = resolvedContext.PartnerId;
        if (partnerId is > 0)
        {
            var partnerExists = await db.Queryable<MdPartner>()
                .AnyAsync(p => p.Id == partnerId.Value && p.TenantId == tenantId && !p.IsDeleted, ct);
            if (!partnerExists)
            {
                throw new BizException($"往来单位 ID={partnerId.Value} 不存在", 422, 422);
            }
        }

        var lotQty = resolvedContext.LotQty > 0m ? Math.Round(resolvedContext.LotQty, 6, MidpointRounding.AwayFromZero) : 1m;

        // 幂等防护：当从 MES 报工单自动生成 IPQC 时，同一 report_id 只生成一条 IPQC 检验单
        if (stage == QmsStages.Ipqc && resolvedContext.ReportId is > 0)
        {
            var existingByReport = await db.Queryable<QmStageInspection>()
                .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Stage == QmsStages.Ipqc && x.ReportId == resolvedContext.ReportId.Value)
                .FirstAsync(ct);
            if (existingByReport is not null)
            {
                return (await MapDtosAsync(tenantId, [existingByReport], includeItems: true, ct))[0];
            }
        }

        ResolvedInspectPlanDto? resolvedPlan = null;
        if (request.PlanId is > 0)
        {
            var explicitPlan = await inspectPlanService.GetPlanByIdAsync(request.PlanId.Value, ct);
            if (!string.Equals(explicitPlan.Stage, stage, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"检验方案 {explicitPlan.PlanCode} 所属阶段为 {explicitPlan.Stage}，与当前阶段 {stage} 不匹配", 422, 422);
            }
            resolvedPlan = new ResolvedInspectPlanDto
            {
                PlanId = explicitPlan.Id,
                PlanCode = explicitPlan.PlanCode,
                PlanName = explicitPlan.PlanName,
                Stage = explicitPlan.Stage,
                Version = explicitPlan.Version,
                SamplingMode = explicitPlan.SamplingMode,
                InspectionLevel = explicitPlan.InspectionLevel,
                DefaultAql = explicitPlan.DefaultAql,
                FixedSampleQty = explicitPlan.FixedSampleQty,
                SamplePercent = explicitPlan.SamplePercent,
                Items = explicitPlan.Items.Select(i => new ResolvedInspectPlanItemDto
                {
                    PlanItemId = i.Id,
                    Seq = i.Seq,
                    InspectItemId = i.InspectItemId,
                    ItemCode = i.ItemCode,
                    ItemName = i.ItemName,
                    InspectType = i.InspectType,
                    TargetValue = i.TargetValue,
                    LowerLimit = i.LowerLimit,
                    UpperLimit = i.UpperLimit,
                    Unit = i.Unit,
                    SamplingMode = i.SamplingMode ?? explicitPlan.SamplingMode,
                    Aql = i.Aql ?? explicitPlan.DefaultAql,
                    DefectLevel = i.DefectLevel,
                    IsMandatory = i.IsMandatory
                }).ToList()
            };
        }
        else
        {
            resolvedPlan = await inspectPlanService.ResolvePlanAsync(stage, materialId, partnerId, now, ct);
        }

        var sampling = await CalculateSamplingForPlanAsync(stage, materialId, partnerId, lotQty, resolvedPlan, ct);

        QmStageInspection created = default!;
        List<QmStageInspectionItem> createdItems = [];

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            if (stage == QmsStages.Ipqc && resolvedContext.ReportId is > 0)
            {
                var existingByReport = await db.Queryable<QmStageInspection>()
                    .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.Stage == QmsStages.Ipqc && x.ReportId == resolvedContext.ReportId.Value)
                    .FirstAsync(ct);
                if (existingByReport is not null)
                {
                    created = existingByReport;
                    return;
                }
            }

            var inspectNo = await serialGenerator.NextAsync(
                tenantId,
                QmsStageInspectNumberRules.InspectNo,
                (code, token) => db.Queryable<QmStageInspection>().AnyAsync(x => x.TenantId == tenantId && x.InspectNo == code && !x.IsDeleted, token),
                QmsStageInspectNumberRules.DefaultPattern,
                ct);

            created = new QmStageInspection
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                InspectNo = inspectNo,
                Stage = stage,
                SubType = subType,
                SourcePage = resolvedContext.SourcePage,
                SourceId = resolvedContext.SourceId,
                SourceNo = resolvedContext.SourceNo,
                WorkOrderId = resolvedContext.WorkOrderId,
                WoOperationId = resolvedContext.WoOperationId,
                ReportId = resolvedContext.ReportId,
                MaterialId = materialId,
                PartnerId = partnerId,
                LotNo = resolvedContext.LotNo,
                PlanId = resolvedPlan?.PlanId,
                LotQty = lotQty,
                SampleQty = sampling.SampleQty,
                Ac = sampling.Ac,
                Re = sampling.Re,
                CodeLetter = sampling.CodeLetter,
                Severity = QmsAqlSeverities.Normalize(sampling.Severity),
                QualifiedQty = 0m,
                UnqualifiedQty = 0m,
                Result = QmsStageInspectResults.Pending,
                IsWipFrozen = false,
                WipFreezeReleased = false,
                Remark = NormalizeOptional(request.Remark)
            };

            await db.Insertable(created).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            createdItems = BuildInspectionItems(tenantId, created.Id, created.SampleQty, userId, now, request.Items, resolvedPlan);
            if (createdItems.Count > 0)
            {
                await db.Insertable(createdItems).ExecuteCommandAsync(ct);
            }
        }, ct);

        return (await MapDtosAsync(tenantId, [created], includeItems: true, ct))[0];
    }

    public async Task<StageInspectionDto> JudgeAsync(
        long id,
        JudgeStageInspectionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        QmStageInspection entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_stage_inspection", [id], ct);
            entity = await RequireInspectionAsync(tenantId, id, ct);

            if (!string.Equals(entity.Result, QmsStageInspectResults.Pending, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"检验单「{entity.InspectNo}」已完成判定（{entity.Result}），不可重复判定", 422, 422);
            }

            var existingItems = await db.Queryable<QmStageInspectionItem>()
                .Where(i => i.TenantId == tenantId && i.InspectionId == entity.Id && !i.IsDeleted)
                .OrderBy(i => i.Seq)
                .OrderBy(i => i.Id)
                .ToListAsync(ct);

            var anyItemFailed = ApplyJudgeItems(existingItems, request.Items, userId, now);
            if (existingItems.Count > 0 && request.Items is { Count: > 0 })
            {
                await db.Updateable(existingItems).ExecuteCommandAsync(ct);
            }

            string normalizedResult;
            if (!string.IsNullOrWhiteSpace(request.Result))
            {
                normalizedResult = QmsStageInspectResults.Normalize(request.Result);
                if (!QmsStageInspectResults.IsConcluded(normalizedResult))
                {
                    throw new BizException($"无效判定结论 '{request.Result}'，仅支持 pass / fail", 422, 422);
                }
            }
            else
            {
                normalizedResult = anyItemFailed ? QmsStageInspectResults.Fail : QmsStageInspectResults.Pass;
            }

            var isPassed = string.Equals(normalizedResult, QmsStageInspectResults.Pass, StringComparison.OrdinalIgnoreCase);

            var qualifiedQty = request.QualifiedQty ?? (isPassed ? (entity.SampleQty > 0 ? entity.SampleQty : entity.LotQty) : 0m);
            var unqualifiedQty = request.UnqualifiedQty ?? (isPassed ? 0m : Math.Max(1m, existingItems.Sum(i => i.DefectQty)));

            if (qualifiedQty < 0m || unqualifiedQty < 0m)
            {
                throw new BizException("合格数量与不合格数量不能为负数", 422, 422);
            }

            entity.Result = normalizedResult;
            entity.QualifiedQty = Math.Round(qualifiedQty, 6, MidpointRounding.AwayFromZero);
            entity.UnqualifiedQty = Math.Round(unqualifiedQty, 6, MidpointRounding.AwayFromZero);
            entity.InspectorId = userId > 0 ? userId : null;
            entity.InspectedAt = now;
            if (!string.IsNullOrWhiteSpace(request.Remark))
            {
                entity.Remark = request.Remark.Trim();
            }

            // 驱动 GB/T 2828.1 AQL 严宽转移状态机
            await samplingEngine.RecordInspectionResultAsync(new RecordInspectionResultRequest
            {
                Stage = entity.Stage,
                MaterialId = entity.MaterialId,
                PartnerId = entity.PartnerId,
                Accepted = isPassed,
                DocNo = entity.InspectNo
            }, ct);

            if (!isPassed)
            {
                if (entity.Stage == QmsStages.Ipqc)
                {
                    entity.IsWipFrozen = true;
                    entity.WipFreezeReleased = false;
                }

                if (ncService is not null && db.DbMaintenance.IsAnyTable("qm_nc", false))
                {
                    var ncSeverity = !string.IsNullOrWhiteSpace(request.Severity) && QmsNcSeverities.IsValid(request.Severity)
                        ? QmsNcSeverities.Normalize(request.Severity)
                        : QmsNcSeverities.Major;

                    var nc = await ncService.CreateAsync(new CreateNcRequest
                    {
                        SourceStage = entity.Stage,
                        SourceDocPage = "qm_stage_inspection",
                        SourceDocId = entity.Id,
                        SourceDocNo = entity.InspectNo,
                        Severity = ncSeverity,
                        MaterialId = entity.MaterialId,
                        PartnerId = entity.PartnerId,
                        LotNo = entity.LotNo,
                        DefectQty = entity.UnqualifiedQty > 0m ? entity.UnqualifiedQty : 1m,
                        DefectCode = NormalizeOptional(request.DefectCode),
                        DefectName = NormalizeOptional(request.DefectName) ?? $"{entity.Stage} 检验不合格",
                        Description = NormalizeOptional(request.DefectDescription)
                                      ?? NormalizeOptional(request.Remark)
                                      ?? $"{entity.Stage} 检验单 {entity.InspectNo} 判定不合格" + (entity.IsWipFrozen ? "（已冻结在制）" : string.Empty),
                        OwnerUserId = request.OwnerUserId is > 0 ? request.OwnerUserId : (userId > 0 ? userId : null)
                    }, ct);
                    entity.NcId = nc.Id;
                }

                if (taskService is not null && (request.OwnerUserId is > 0 || userId > 0))
                {
                    var assigneeId = request.OwnerUserId is > 0 ? request.OwnerUserId.Value : userId;
                    var task = await taskService.CreateAsync(new TaskCreateRequest
                    {
                        Type = entity.IsWipFrozen ? "QMS_IPQC_FREEZE" : "QMS_STAGE_INSPECT_FAIL",
                        Title = $"[{entity.Stage}不合格] {entity.InspectNo}" + (entity.IsWipFrozen ? "（在制已冻结，待评审放行）" : string.Empty),
                        Content = entity.NcId is > 0
                            ? $"阶段检验单 {entity.InspectNo} 判定不合格，已自动生成质量异常单（NC ID={entity.NcId}），请及时评审处置。"
                            : $"阶段检验单 {entity.InspectNo} 判定不合格，请及时评审处置。",
                        LinkPage = "/qms/stage-inspections",
                        LinkId = entity.Id,
                        AssigneeType = TaskAssigneeTypes.User,
                        AssigneeId = assigneeId,
                        SourceType = "qm_stage_inspection",
                        SourceId = entity.Id,
                        ReporterId = userId > 0 ? userId : assigneeId,
                        RequireReporterConfirm = false
                    }, ct);
                    entity.TaskId = task.Id;
                }
            }

            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(x => new
                {
                    x.Result,
                    x.QualifiedQty,
                    x.UnqualifiedQty,
                    x.InspectorId,
                    x.InspectedAt,
                    x.Remark,
                    x.IsWipFrozen,
                    x.WipFreezeReleased,
                    x.NcId,
                    x.TaskId,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        }, ct);

        return (await MapDtosAsync(tenantId, [entity], includeItems: true, ct))[0];
    }

    public async Task<StageInspectionDto> ReleaseWipFreezeAsync(
        long id,
        ReleaseWipFreezeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var reason = NormalizeOptional(request.Reason);
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BizException("评审放行解冻必须填写处置说明/放行原因", 422, 422);
        }

        QmStageInspection entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_stage_inspection", [id], ct);
            entity = await RequireInspectionAsync(tenantId, id, ct);

            if (!entity.IsWipFrozen)
            {
                throw new BizException($"检验单「{entity.InspectNo}」未处于在制冻结状态", 422, 422);
            }

            if (entity.WipFreezeReleased)
            {
                throw new BizException($"检验单「{entity.InspectNo}」已完成在制解冻放行，请勿重复操作", 422, 422);
            }

            entity.WipFreezeReleased = true;
            entity.WipReleasedBy = userId > 0 ? userId : null;
            entity.WipReleasedAt = now;
            entity.WipReleaseNote = reason;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(x => new
                {
                    x.WipFreezeReleased,
                    x.WipReleasedBy,
                    x.WipReleasedAt,
                    x.WipReleaseNote,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            if (entity.NcId is > 0 && ncService is not null && db.DbMaintenance.IsAnyTable("qm_nc", false))
            {
                var ncEntity = await db.Queryable<QmNonconformance>()
                    .Where(n => n.Id == entity.NcId.Value && n.TenantId == tenantId && !n.IsDeleted)
                    .FirstAsync(ct);

                if (ncEntity is not null && ncEntity.Status is QmsNcStatuses.Open or QmsNcStatuses.UnderReview)
                {
                    var disposition = !string.IsNullOrWhiteSpace(request.Disposition) && QmsNcDispositions.IsValid(request.Disposition)
                        ? QmsNcDispositions.Normalize(request.Disposition)
                        : QmsNcDispositions.Rework;

                    await ncService.DisposeAsync(ncEntity.Id, new DisposeNcRequest
                    {
                        Disposition = disposition,
                        Reason = reason
                    }, ct);
                }
            }

            if (taskService is not null)
            {
                await taskService.AutoCloseBySourceAsync(
                    "qm_stage_inspection",
                    entity.Id,
                    $"已完成在制评审放行解冻：{reason}",
                    ct);
            }
        }, ct);

        return (await MapDtosAsync(tenantId, [entity], includeItems: true, ct))[0];
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_stage_inspection", [id], ct);
            var entity = await RequireInspectionAsync(tenantId, id, ct);

            if (!string.Equals(entity.Result, QmsStageInspectResults.Pending, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"检验单「{entity.InspectNo}」已判定（{entity.Result}），不允许删除", 422, 422);
            }

            await db.SoftDeleteByIdAsync<QmStageInspection>(entity.Id, userId > 0 ? userId : null);
        }, ct);
    }

    // ==================== 内部辅助 ====================

    private sealed record ResolvedCreationContext(
        long MaterialId,
        long? PartnerId,
        string? SourcePage,
        long? SourceId,
        string? SourceNo,
        long? WorkOrderId,
        long? WoOperationId,
        long? ReportId,
        string? LotNo,
        decimal LotQty);

    private async Task<ResolvedCreationContext> ResolveCreationContextAsync(
        long tenantId,
        string stage,
        CreateStageInspectionRequest request,
        CancellationToken ct)
    {
        var materialId = request.MaterialId ?? 0;
        var partnerId = request.PartnerId is > 0 ? request.PartnerId : null;
        var sourcePage = NormalizeOptional(request.SourcePage);
        var sourceId = request.SourceId is > 0 ? request.SourceId : null;
        var sourceNo = NormalizeOptional(request.SourceNo);
        var workOrderId = request.WorkOrderId is > 0 ? request.WorkOrderId : null;
        var woOperationId = request.WoOperationId is > 0 ? request.WoOperationId : null;
        var reportId = request.ReportId is > 0 ? request.ReportId : null;
        var lotNo = NormalizeOptional(request.LotNo);
        var lotQty = request.LotQty ?? 0m;

        if (woOperationId is > 0)
        {
            var op = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.Id == woOperationId.Value && o.TenantId == tenantId && !o.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"工单工序 ID={woOperationId.Value} 不存在", 404, 404);

            workOrderId ??= op.WorkOrderId;
            if (lotQty <= 0m)
            {
                lotQty = op.GoodQty > 0m ? op.GoodQty : op.PlanQty;
            }
        }

        if (workOrderId is > 0)
        {
            var wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == workOrderId.Value && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"生产工单 ID={workOrderId.Value} 不存在", 404, 404);

            if (materialId <= 0)
            {
                materialId = wo.MaterialId;
            }
            sourcePage ??= "mes_work_order";
            sourceId ??= wo.Id;
            sourceNo ??= wo.WoNo;
            if (lotQty <= 0m)
            {
                lotQty = wo.GoodQty > 0m ? wo.GoodQty : wo.PlanQty;
            }
        }

        if (string.Equals(sourcePage, SalesDocTypes.Delivery, StringComparison.OrdinalIgnoreCase) && sourceId is > 0)
        {
            var delivery = await db.Queryable<WmsSalDeliveryHeader>()
                .Where(d => d.Id == sourceId.Value && d.TenantId == tenantId && !d.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"销售发货单 ID={sourceId.Value} 不存在", 404, 404);

            partnerId ??= delivery.PartnerId;
            sourceNo ??= delivery.DocNo;
            sourcePage = SalesDocTypes.Delivery;

            var lines = await db.Queryable<WmsSalDeliveryLine>()
                .Where(l => l.HeaderId == delivery.Id && l.TenantId == tenantId && !l.IsDeleted)
                .OrderBy(l => l.Sort)
                .OrderBy(l => l.Id)
                .ToListAsync(ct);

            if (materialId <= 0 && lines.Count > 0)
            {
                materialId = lines[0].MaterialId;
            }

            var matchedLines = materialId > 0
                ? lines.Where(l => l.MaterialId == materialId).ToList()
                : lines;

            if (lotNo is null && matchedLines.Count > 0)
            {
                lotNo = NormalizeOptional(matchedLines[0].LotNo);
            }

            if (lotQty <= 0m && matchedLines.Count > 0)
            {
                lotQty = matchedLines.Sum(l => l.Qty);
            }
        }
        else if (string.Equals(sourcePage, SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase) && sourceId is > 0)
        {
            var order = await db.Queryable<WmsSalOrderHeader>()
                .Where(o => o.Id == sourceId.Value && o.TenantId == tenantId && !o.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"销售订单 ID={sourceId.Value} 不存在", 404, 404);

            partnerId ??= order.PartnerId;
            sourceNo ??= order.DocNo;
            sourcePage = SalesDocTypes.Order;

            var lines = await db.Queryable<WmsSalOrderLine>()
                .Where(l => l.HeaderId == order.Id && l.TenantId == tenantId && !l.IsDeleted)
                .OrderBy(l => l.Sort)
                .OrderBy(l => l.Id)
                .ToListAsync(ct);

            if (materialId <= 0 && lines.Count > 0)
            {
                materialId = lines[0].MaterialId;
            }

            var matchedLines = materialId > 0
                ? lines.Where(l => l.MaterialId == materialId).ToList()
                : lines;

            if (lotQty <= 0m && matchedLines.Count > 0)
            {
                lotQty = matchedLines.Sum(l => l.Qty);
            }
        }

        if (sourcePage is null && stage == QmsStages.Fqc && workOrderId is > 0)
        {
            sourcePage = "mes_work_order";
            sourceId ??= workOrderId;
        }

        return new ResolvedCreationContext(
            materialId,
            partnerId,
            sourcePage,
            sourceId,
            sourceNo,
            workOrderId,
            woOperationId,
            reportId,
            lotNo,
            lotQty);
    }

    private async Task<SamplingCalculateResult> CalculateSamplingForPlanAsync(
        string stage,
        long materialId,
        long? partnerId,
        decimal lotQty,
        ResolvedInspectPlanDto? resolvedPlan,
        CancellationToken ct)
    {
        if (resolvedPlan is null)
        {
            return await samplingEngine.CalculateSamplingAsync(new SamplingCalculateRequest
            {
                SamplingMode = QmsSamplingModes.Fixed,
                LotSize = lotQty,
                FixedSampleQty = Math.Min(lotQty, 5m),
                Stage = stage,
                MaterialId = materialId,
                PartnerId = partnerId
            }, ct);
        }

        return await samplingEngine.CalculateSamplingAsync(new SamplingCalculateRequest
        {
            SamplingMode = resolvedPlan.SamplingMode,
            LotSize = lotQty,
            InspectionLevel = resolvedPlan.InspectionLevel,
            Aql = resolvedPlan.DefaultAql,
            FixedSampleQty = resolvedPlan.FixedSampleQty,
            SamplePercent = resolvedPlan.SamplePercent,
            PlanId = resolvedPlan.PlanId,
            Stage = stage,
            MaterialId = materialId,
            PartnerId = partnerId
        }, ct);
    }

    private static List<QmStageInspectionItem> BuildInspectionItems(
        long tenantId,
        long inspectionId,
        decimal sampleQty,
        long userId,
        DateTime now,
        List<CreateStageInspectionItemRequest>? requestedItems,
        ResolvedInspectPlanDto? resolvedPlan)
    {
        if (requestedItems is { Count: > 0 })
        {
            return requestedItems.Select((it, idx) => new QmStageInspectionItem
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                InspectionId = inspectionId,
                Seq = it.Seq > 0 ? it.Seq : idx + 1,
                PlanItemId = it.PlanItemId,
                InspectItemId = it.InspectItemId,
                ItemCode = string.IsNullOrWhiteSpace(it.ItemCode) ? $"ITEM-{idx + 1}" : it.ItemCode.Trim(),
                ItemName = string.IsNullOrWhiteSpace(it.ItemName) ? $"检验项目 {idx + 1}" : it.ItemName.Trim(),
                InspectType = QmsInspectTypes.Normalize(it.InspectType),
                TargetValue = NormalizeOptional(it.TargetValue),
                LowerLimit = it.LowerLimit,
                UpperLimit = it.UpperLimit,
                Unit = NormalizeOptional(it.Unit),
                DefectLevel = string.IsNullOrWhiteSpace(it.DefectLevel) ? "major" : it.DefectLevel.Trim().ToLowerInvariant(),
                IsMandatory = it.IsMandatory,
                SampleQty = sampleQty,
                DefectQty = 0m,
                ItemResult = QmsStageInspectResults.Pending,
                CreatedBy = userId,
                UpdatedBy = userId,
                CreatedAt = now,
                UpdatedAt = now
            }).ToList();
        }

        if (resolvedPlan is null || resolvedPlan.Items.Count == 0)
        {
            return [];
        }

        return resolvedPlan.Items.Select(it => new QmStageInspectionItem
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            InspectionId = inspectionId,
            Seq = it.Seq,
            PlanItemId = it.PlanItemId,
            InspectItemId = it.InspectItemId,
            ItemCode = it.ItemCode,
            ItemName = it.ItemName,
            InspectType = QmsInspectTypes.Normalize(it.InspectType),
            TargetValue = it.TargetValue,
            LowerLimit = it.LowerLimit,
            UpperLimit = it.UpperLimit,
            Unit = it.Unit,
            DefectLevel = it.DefectLevel,
            IsMandatory = it.IsMandatory,
            SampleQty = sampleQty,
            DefectQty = 0m,
            ItemResult = QmsStageInspectResults.Pending,
            CreatedBy = userId,
            UpdatedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        }).ToList();
    }

    private static bool ApplyJudgeItems(
        List<QmStageInspectionItem> existingItems,
        List<JudgeStageInspectionItemRequest>? judgedItems,
        long userId,
        DateTime now)
    {
        if (judgedItems is null || judgedItems.Count == 0 || existingItems.Count == 0)
        {
            return false;
        }

        var byId = existingItems.ToDictionary(i => i.Id);
        var bySeq = existingItems.GroupBy(i => i.Seq).ToDictionary(g => g.Key, g => g.First());
        var anyFailed = false;

        foreach (var req in judgedItems)
        {
            QmStageInspectionItem? target = null;
            if (req.ItemId is > 0 && byId.TryGetValue(req.ItemId.Value, out var mById))
            {
                target = mById;
            }
            else if (req.Seq is > 0 && bySeq.TryGetValue(req.Seq.Value, out var mBySeq))
            {
                target = mBySeq;
            }

            if (target is null)
            {
                continue;
            }

            if (req.DefectQty < 0m)
            {
                throw new BizException($"检验项「{target.ItemName}」不良数量不能为负数", 422, 422);
            }

            target.MeasuredValue = NormalizeOptional(req.MeasuredValue);
            target.DefectQty = Math.Round(req.DefectQty, 6, MidpointRounding.AwayFromZero);
            target.Remark = NormalizeOptional(req.Remark);

            string itemRes;
            if (!string.IsNullOrWhiteSpace(req.ItemResult))
            {
                itemRes = QmsStageInspectResults.Normalize(req.ItemResult);
                if (!QmsStageInspectResults.IsValid(itemRes))
                {
                    throw new BizException($"检验项「{target.ItemName}」判定结果 '{req.ItemResult}' 无效", 422, 422);
                }
            }
            else if (target.DefectQty > 0m)
            {
                itemRes = QmsStageInspectResults.Fail;
            }
            else if (string.Equals(target.InspectType, QmsInspectTypes.Quantitative, StringComparison.OrdinalIgnoreCase)
                     && !string.IsNullOrWhiteSpace(target.MeasuredValue)
                     && decimal.TryParse(target.MeasuredValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var numericVal)
                     && ((target.LowerLimit.HasValue && numericVal < target.LowerLimit.Value)
                         || (target.UpperLimit.HasValue && numericVal > target.UpperLimit.Value)))
            {
                itemRes = QmsStageInspectResults.Fail;
            }
            else
            {
                itemRes = QmsStageInspectResults.Pass;
            }

            target.ItemResult = itemRes;
            target.UpdatedBy = userId;
            target.UpdatedAt = now;

            if (string.Equals(itemRes, QmsStageInspectResults.Fail, StringComparison.OrdinalIgnoreCase))
            {
                anyFailed = true;
            }
        }

        return anyFailed;
    }

    private async Task<QmStageInspection> RequireInspectionAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<QmStageInspection>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException($"阶段检验单 ID={id} 不存在", 404, 404);

    private static string NormalizeStageForStageInspect(string? stage)
    {
        var normalized = QmsStages.Normalize(stage);
        if (normalized is not (QmsStages.Ipqc or QmsStages.Fqc or QmsStages.Oqc))
        {
            throw new BizException($"无效阶段检验类型 '{stage}'，仅支持 IPQC / FQC / OQC", 422, 422);
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<List<StageInspectionDto>> MapDtosAsync(
        long tenantId,
        List<QmStageInspection> rows,
        bool includeItems,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Where(id => id > 0).Distinct().ToList();
        var partnerIds = rows.Where(r => r.PartnerId is > 0).Select(r => r.PartnerId!.Value).Distinct().ToList();
        var woIds = rows.Where(r => r.WorkOrderId is > 0).Select(r => r.WorkOrderId!.Value).Distinct().ToList();
        var opIds = rows.Where(r => r.WoOperationId is > 0).Select(r => r.WoOperationId!.Value).Distinct().ToList();
        var planIds = rows.Where(r => r.PlanId is > 0).Select(r => r.PlanId!.Value).Distinct().ToList();
        var ncIds = rows.Where(r => r.NcId is > 0).Select(r => r.NcId!.Value).Distinct().ToList();
        var userIds = rows.Where(r => r.InspectorId is > 0).Select(r => r.InspectorId!.Value)
            .Concat(rows.Where(r => r.WipReleasedBy is > 0).Select(r => r.WipReleasedBy!.Value))
            .Distinct()
            .ToList();

        var matMap = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>()
                    .Where(m => m.TenantId == tenantId && matIds.Contains(m.Id) && !m.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var partnerMap = partnerIds.Count == 0
            ? new Dictionary<long, MdPartner>()
            : (await db.Queryable<MdPartner>()
                    .Where(p => p.TenantId == tenantId && partnerIds.Contains(p.Id) && !p.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(p => p.Id);

        var woMap = woIds.Count == 0
            ? new Dictionary<long, MesWorkOrder>()
            : (await db.Queryable<MesWorkOrder>()
                    .Where(w => w.TenantId == tenantId && woIds.Contains(w.Id) && !w.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var opMap = opIds.Count == 0
            ? new Dictionary<long, MesWorkOrderOperation>()
            : (await db.Queryable<MesWorkOrderOperation>()
                    .Where(o => o.TenantId == tenantId && opIds.Contains(o.Id) && !o.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(o => o.Id);

        var planMap = planIds.Count == 0
            ? new Dictionary<long, QmInspectPlan>()
            : (await db.Queryable<QmInspectPlan>()
                    .Where(p => p.TenantId == tenantId && planIds.Contains(p.Id) && !p.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(p => p.Id);

        var ncMap = ncIds.Count > 0 && db.DbMaintenance.IsAnyTable("qm_nc", false)
            ? (await db.Queryable<QmNonconformance>()
                    .Where(n => n.TenantId == tenantId && ncIds.Contains(n.Id) && !n.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(n => n.Id, n => n.NcNo)
            : new Dictionary<long, string>();

        Dictionary<long, string> userMap;
        using (db.WithoutDataScopeFilter())
        {
            userMap = userIds.Count == 0
                ? new Dictionary<long, string>()
                : (await db.Queryable<SysUser>()
                        .Where(u => userIds.Contains(u.Id) && !u.IsDeleted)
                        .ToListAsync(ct))
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }

        Dictionary<long, List<StageInspectionItemDto>> itemsByInsp = new();
        if (includeItems)
        {
            var inspIds = rows.Select(r => r.Id).ToList();
            var itemRows = await db.Queryable<QmStageInspectionItem>()
                .Where(i => i.TenantId == tenantId && inspIds.Contains(i.InspectionId) && !i.IsDeleted)
                .OrderBy(i => i.Seq)
                .OrderBy(i => i.Id)
                .ToListAsync(ct);

            itemsByInsp = itemRows
                .GroupBy(i => i.InspectionId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(i => new StageInspectionItemDto
                    {
                        Id = i.Id,
                        InspectionId = i.InspectionId,
                        Seq = i.Seq,
                        PlanItemId = i.PlanItemId,
                        InspectItemId = i.InspectItemId,
                        ItemCode = i.ItemCode,
                        ItemName = i.ItemName,
                        InspectType = i.InspectType,
                        TargetValue = i.TargetValue,
                        LowerLimit = i.LowerLimit,
                        UpperLimit = i.UpperLimit,
                        Unit = i.Unit,
                        DefectLevel = i.DefectLevel,
                        IsMandatory = i.IsMandatory,
                        SampleQty = i.SampleQty,
                        MeasuredValue = i.MeasuredValue,
                        DefectQty = i.DefectQty,
                        ItemResult = i.ItemResult,
                        Remark = i.Remark
                    }).ToList());
        }

        return rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId, out var mat);
            partnerMap.TryGetValue(r.PartnerId ?? 0, out var partner);
            woMap.TryGetValue(r.WorkOrderId ?? 0, out var wo);
            opMap.TryGetValue(r.WoOperationId ?? 0, out var op);
            planMap.TryGetValue(r.PlanId ?? 0, out var plan);
            itemsByInsp.TryGetValue(r.Id, out var itemList);

            return new StageInspectionDto
            {
                Id = r.Id,
                InspectNo = r.InspectNo,
                Stage = r.Stage,
                SubType = r.SubType,
                SourcePage = r.SourcePage,
                SourceId = r.SourceId,
                SourceNo = r.SourceNo,
                WorkOrderId = r.WorkOrderId,
                WoNo = wo?.WoNo,
                WoOperationId = r.WoOperationId,
                StepSeq = op?.StepSeq,
                OperationName = op?.OperationName,
                ReportId = r.ReportId,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                PartnerId = r.PartnerId,
                PartnerName = partner?.Name,
                LotNo = r.LotNo,
                PlanId = r.PlanId,
                PlanCode = plan?.PlanCode,
                PlanName = plan?.PlanName,
                LotQty = r.LotQty,
                SampleQty = r.SampleQty,
                Ac = r.Ac,
                Re = r.Re,
                CodeLetter = r.CodeLetter,
                Severity = r.Severity,
                QualifiedQty = r.QualifiedQty,
                UnqualifiedQty = r.UnqualifiedQty,
                Result = r.Result,
                IsWipFrozen = r.IsWipFrozen,
                WipFreezeReleased = r.WipFreezeReleased,
                WipReleasedBy = r.WipReleasedBy,
                WipReleasedByName = r.WipReleasedBy is > 0 && userMap.TryGetValue(r.WipReleasedBy.Value, out var rn) ? rn : null,
                WipReleasedAt = r.WipReleasedAt,
                WipReleaseNote = r.WipReleaseNote,
                NcId = r.NcId,
                NcNo = r.NcId is > 0 && ncMap.TryGetValue(r.NcId.Value, out var ncn) ? ncn : null,
                ReviewId = r.ReviewId,
                TaskId = r.TaskId,
                InspectorId = r.InspectorId,
                InspectorName = r.InspectorId is > 0 && userMap.TryGetValue(r.InspectorId.Value, out var insn) ? insn : null,
                InspectedAt = r.InspectedAt,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt,
                Items = itemList ?? []
            };
        }).ToList();
    }
}
