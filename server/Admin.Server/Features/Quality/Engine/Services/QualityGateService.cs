using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.Engine.Services;

/// <summary>
/// 统一质量门禁与审计日志服务实现（S6 B6-05）。
/// 综合系统参数、物料/往来单位级豁免开关、检验方案及关联检验单结论进行判定，并每次写入 <c>qm_gate_log</c>。
/// </summary>
public sealed class QualityGateService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IParamResolver paramResolver,
    IInspectPlanService inspectPlanService) : IQualityGate
{
    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;
    private long? ResolveOperatorId() => currentUser.UserId;

    public async Task<QualityGateResult> CheckAsync(
        QualityGateCheckRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!QmsStages.IsValid(request.Stage))
            throw new BizException($"无效检验阶段：{request.Stage}", 422, 422);
        if (request.MaterialId <= 0)
            throw new BizException("materialId 必须大于 0", 422, 422);

        var tenantId = ResolveTenantId();
        var stage = QmsStages.Normalize(request.Stage);
        var partnerId = request.PartnerId is > 0 ? request.PartnerId : null;
        var now = DateTime.UtcNow;

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.TenantId == tenantId && m.Id == request.MaterialId && !m.IsDeleted)
            .FirstAsync(ct);

        string? categoryTreePath = null;
        if (material?.CategoryId is > 0)
        {
            var category = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.TenantId == tenantId && c.Id == material.CategoryId.Value && !c.IsDeleted)
                .FirstAsync(ct);
            categoryTreePath = category?.TreePath;
        }

        // 1. 系统参数阶段门禁开关（支持 Global / Category / Partner / Material 维度覆盖）
        var paramKey = QmsEngineParamKeys.GetGateParamKey(stage);
        var paramCtx = new ParamResolveContext(
            MaterialId: request.MaterialId,
            PartnerId: partnerId,
            CategoryAncestorIds: material?.CategoryId is > 0 ? [material.CategoryId.Value] : null,
            CategoryTreePath: categoryTreePath);

        var stageEnabled = await paramResolver.GetAsync<bool>(paramKey, paramCtx, ct);
        if (!stageEnabled)
        {
            return await RecordAndReturnAsync(
                tenantId,
                stage,
                request,
                allowed: true,
                decision: QmsGateDecisions.Bypassed,
                bypassReason: $"系统参数 {paramKey} 已关闭",
                planId: null,
                inspectionId: request.InspectionId,
                message: $"系统参数 {paramKey} 已关闭 {stage} 质量门禁，自动豁免放行",
                now: now,
                ct: ct);
        }

        // 2. 物料 / 往来单位级豁免开关（qm_gate_override）
        var matchedOverride = await FindEffectiveOverrideAsync(tenantId, stage, request.MaterialId, partnerId, now, ct);
        if (matchedOverride is not null && matchedOverride.IsBypassed)
        {
            var reason = string.IsNullOrWhiteSpace(matchedOverride.Reason)
                ? "已配置物料/往来单位门禁豁免"
                : matchedOverride.Reason!.Trim();

            return await RecordAndReturnAsync(
                tenantId,
                stage,
                request,
                allowed: true,
                decision: QmsGateDecisions.Bypassed,
                bypassReason: reason,
                planId: null,
                inspectionId: request.InspectionId,
                message: $"命中 {stage} 门禁豁免配置（{reason}），允许放行",
                now: now,
                ct: ct);
        }

        // 3. 匹配检验方案（含 IQC 回退）
        var resolvedPlan = await inspectPlanService.ResolvePlanAsync(stage, request.MaterialId, partnerId, now, ct);
        var planId = resolvedPlan?.PlanId;

        // 4. 显式传入不合格结论时无论是否有方案均拦截
        var explicitOutcome = EvaluateExplicitConclusion(request.InspectionConclusion, request.InspectionPassed);
        if (explicitOutcome == false)
        {
            return await RecordAndReturnAsync(
                tenantId,
                stage,
                request,
                allowed: false,
                decision: QmsGateDecisions.Blocked,
                bypassReason: null,
                planId: planId,
                inspectionId: request.InspectionId,
                message: $"{stage} 检验结论未通过（{request.InspectionConclusion ?? "failed"}），质量门禁拦截放行",
                now: now,
                ct: ct);
        }

        // 5. 无方案或 IQC 免检兜底判断
        if (resolvedPlan is null)
        {
            if (stage != QmsStages.Iqc && request.InspectionId is > 0)
            {
                var (explicitChecked, explicitPassed, explicitInspectId, explicitMessage) =
                    await EvaluateStageInspectionAsync(tenantId, stage, request, ct);
                if (explicitChecked && !explicitPassed)
                {
                    return await RecordAndReturnAsync(
                        tenantId,
                        stage,
                        request,
                        allowed: false,
                        decision: QmsGateDecisions.Blocked,
                        bypassReason: null,
                        planId: null,
                        inspectionId: explicitInspectId ?? request.InspectionId,
                        message: explicitMessage,
                        now: now,
                        ct: ct);
                }
            }

            if (request.RequirePlan)
            {
                return await RecordAndReturnAsync(
                    tenantId,
                    stage,
                    request,
                    allowed: false,
                    decision: QmsGateDecisions.Blocked,
                    bypassReason: null,
                    planId: null,
                    inspectionId: request.InspectionId,
                    message: $"未配置生效的 {stage} 检验方案，质量门禁拦截放行",
                    now: now,
                    ct: ct);
            }

            if (explicitOutcome == true)
            {
                return await RecordAndReturnAsync(
                    tenantId,
                    stage,
                    request,
                    allowed: true,
                    decision: QmsGateDecisions.Pass,
                    bypassReason: null,
                    planId: null,
                    inspectionId: request.InspectionId,
                    message: $"{stage} 检验通过，质量门禁放行",
                    now: now,
                    ct: ct);
            }

            return await RecordAndReturnAsync(
                tenantId,
                stage,
                request,
                allowed: true,
                decision: QmsGateDecisions.Bypassed,
                bypassReason: $"无生效 {stage} 检验方案",
                planId: null,
                inspectionId: request.InspectionId,
                message: $"物料未配置生效 {stage} 检验方案，门禁豁免放行",
                now: now,
                ct: ct);
        }

        if (!resolvedPlan.InspectRequired)
        {
            return await RecordAndReturnAsync(
                tenantId,
                stage,
                request,
                allowed: true,
                decision: QmsGateDecisions.Bypassed,
                bypassReason: $"物料检验方式为 {resolvedPlan.LegacyInspectMode}",
                planId: planId,
                inspectionId: request.InspectionId,
                message: $"物料 {stage} 检验方式为免检（{resolvedPlan.LegacyInspectMode}），门禁豁免放行",
                now: now,
                ct: ct);
        }

        // 6. 需要检验时核查检验单结论
        if (explicitOutcome == true)
        {
            var hasExplicitStageRecord = stage != QmsStages.Iqc
                && request.InspectionId is > 0
                && db.DbMaintenance.IsAnyTable("qm_stage_inspection", false)
                && await db.Queryable<QmStageInspection>()
                    .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.Id == request.InspectionId.Value, ct);

            if (!hasExplicitStageRecord)
            {
                return await RecordAndReturnAsync(
                    tenantId,
                    stage,
                    request,
                    allowed: true,
                    decision: QmsGateDecisions.Pass,
                    bypassReason: null,
                    planId: planId,
                    inspectionId: request.InspectionId,
                    message: $"{stage} 检验合格（方案 {resolvedPlan.PlanCode}），质量门禁放行",
                    now: now,
                    ct: ct);
            }
        }

        if (stage == QmsStages.Iqc)
        {
            var (iqcChecked, iqcPassed, iqcId, iqcMessage) = await EvaluateIqcHeaderAsync(
                tenantId, request.InspectionId, request.SourceId, ct);

            if (iqcChecked)
            {
                return await RecordAndReturnAsync(
                    tenantId,
                    stage,
                    request,
                    allowed: iqcPassed,
                    decision: iqcPassed ? QmsGateDecisions.Pass : QmsGateDecisions.Blocked,
                    bypassReason: null,
                    planId: planId,
                    inspectionId: iqcId ?? request.InspectionId,
                    message: iqcMessage,
                    now: now,
                    ct: ct);
            }
        }
        else
        {
            var (stageChecked, stagePassed, stageInspectId, stageMessage) = await EvaluateStageInspectionAsync(
                tenantId, stage, request, ct);

            if (stageChecked)
            {
                return await RecordAndReturnAsync(
                    tenantId,
                    stage,
                    request,
                    allowed: stagePassed,
                    decision: stagePassed ? QmsGateDecisions.Pass : QmsGateDecisions.Blocked,
                    bypassReason: null,
                    planId: planId,
                    inspectionId: stageInspectId ?? request.InspectionId,
                    message: stageMessage,
                    now: now,
                    ct: ct);
            }
        }

        return await RecordAndReturnAsync(
            tenantId,
            stage,
            request,
            allowed: false,
            decision: QmsGateDecisions.Blocked,
            bypassReason: null,
            planId: planId,
            inspectionId: request.InspectionId,
            message: $"未找到已审核通过的 {stage} 检验结果（匹配方案：{resolvedPlan.PlanCode}），质量门禁拦截放行",
            now: now,
            ct: ct);
    }

    public async Task<PagedResult<GateOverrideDto>> GetOverridesAsync(
        GateOverrideQuery query,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<QmGateOverride>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Stage))
        {
            var stage = QmsStages.Normalize(query.Stage);
            q = q.Where(x => x.Stage == stage);
        }

        if (query.MaterialId is > 0)
        {
            q = q.Where(x => x.MaterialId == query.MaterialId.Value);
        }

        if (query.PartnerId is > 0)
        {
            q = q.Where(x => x.PartnerId == query.PartnerId.Value);
        }

        if (query.Status.HasValue)
        {
            q = q.Where(x => x.Status == query.Status.Value);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(x => x.UpdatedAt)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapOverrideDtosAsync(tenantId, rows, ct);
        return new PagedResult<GateOverrideDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<GateOverrideDto> CreateOverrideAsync(
        SaveGateOverrideRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveOperatorId() ?? 0;

        await ValidateOverrideRequestAsync(tenantId, request, ct);
        var now = DateTime.UtcNow;

        var entity = new QmGateOverride
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Stage = QmsStages.Normalize(request.Stage),
            MaterialId = request.MaterialId is > 0 ? request.MaterialId : null,
            PartnerId = request.PartnerId is > 0 ? request.PartnerId : null,
            IsBypassed = request.IsBypassed,
            Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            Status = request.Status,
            CreatedBy = userId,
            UpdatedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return (await MapOverrideDtosAsync(tenantId, [entity], ct))[0];
    }

    public async Task<GateOverrideDto> UpdateOverrideAsync(
        long id,
        SaveGateOverrideRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveOperatorId() ?? 0;

        var existing = await db.Queryable<QmGateOverride>()
            .Where(x => x.TenantId == tenantId && x.Id == id && !x.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException($"门禁豁免配置 ID={id} 不存在", 404, 404);

        await ValidateOverrideRequestAsync(tenantId, request, ct);

        existing.Stage = QmsStages.Normalize(request.Stage);
        existing.MaterialId = request.MaterialId is > 0 ? request.MaterialId : null;
        existing.PartnerId = request.PartnerId is > 0 ? request.PartnerId : null;
        existing.IsBypassed = request.IsBypassed;
        existing.Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        existing.EffectiveFrom = request.EffectiveFrom;
        existing.EffectiveTo = request.EffectiveTo;
        existing.Status = request.Status;
        existing.UpdatedBy = userId;
        existing.UpdatedAt = DateTime.UtcNow;

        await db.Updateable(existing)
            .UpdateColumns(x => new
            {
                x.Stage,
                x.MaterialId,
                x.PartnerId,
                x.IsBypassed,
                x.Reason,
                x.EffectiveFrom,
                x.EffectiveTo,
                x.Status,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return (await MapOverrideDtosAsync(tenantId, [existing], ct))[0];
    }

    public async Task DeleteOverrideAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var existing = await db.Queryable<QmGateOverride>()
            .Where(x => x.TenantId == tenantId && x.Id == id && !x.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException($"门禁豁免配置 ID={id} 不存在", 404, 404);

        await db.SoftDeleteByIdAsync<QmGateOverride>(existing.Id, ResolveOperatorId());
    }

    public async Task<PagedResult<GateLogDto>> GetLogsAsync(GateLogQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<QmGateLog>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Stage))
        {
            var stage = QmsStages.Normalize(query.Stage);
            q = q.Where(x => x.Stage == stage);
        }

        if (!string.IsNullOrWhiteSpace(query.Decision))
        {
            var decision = query.Decision.Trim();
            q = q.Where(x => x.Decision == decision);
        }

        if (query.MaterialId is > 0)
        {
            q = q.Where(x => x.MaterialId == query.MaterialId.Value);
        }

        if (query.PartnerId is > 0)
        {
            q = q.Where(x => x.PartnerId == query.PartnerId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x =>
                (x.SourceNo != null && x.SourceNo.Contains(kw))
                || (x.BypassReason != null && x.BypassReason.Contains(kw))
                || (x.DetailMessage != null && x.DetailMessage.Contains(kw)));
        }

        if (query.DateFrom.HasValue)
        {
            q = q.Where(x => x.EvaluatedAt >= query.DateFrom.Value);
        }

        if (query.DateTo.HasValue)
        {
            q = q.Where(x => x.EvaluatedAt <= query.DateTo.Value);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(x => x.EvaluatedAt)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapLogDtosAsync(tenantId, rows, ct);
        return new PagedResult<GateLogDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    private async Task<QualityGateResult> RecordAndReturnAsync(
        long tenantId,
        string stage,
        QualityGateCheckRequest request,
        bool allowed,
        string decision,
        string? bypassReason,
        long? planId,
        long? inspectionId,
        string message,
        DateTime now,
        CancellationToken ct)
    {
        var operatorId = ResolveOperatorId();
        var log = new QmGateLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Stage = stage,
            SourcePage = string.IsNullOrWhiteSpace(request.SourcePage) ? null : request.SourcePage.Trim(),
            SourceId = request.SourceId is > 0 ? request.SourceId : null,
            SourceNo = string.IsNullOrWhiteSpace(request.SourceNo) ? null : request.SourceNo.Trim(),
            MaterialId = request.MaterialId,
            PartnerId = request.PartnerId is > 0 ? request.PartnerId : null,
            Decision = decision,
            BypassReason = bypassReason,
            PlanId = planId,
            InspectionId = inspectionId is > 0 ? inspectionId : null,
            OperatorId = operatorId,
            EvaluatedAt = now,
            DetailMessage = message,
            CreatedBy = operatorId ?? 0,
            UpdatedBy = operatorId ?? 0,
            CreatedAt = now,
            UpdatedAt = now
        };

        await db.Insertable(log).ExecuteCommandAsync(ct);

        return new QualityGateResult
        {
            Allowed = allowed,
            Decision = decision,
            PlanId = planId,
            InspectionId = inspectionId is > 0 ? inspectionId : null,
            LogId = log.Id,
            Message = message
        };
    }

    private async Task<QmGateOverride?> FindEffectiveOverrideAsync(
        long tenantId,
        string stage,
        long materialId,
        long? partnerId,
        DateTime now,
        CancellationToken ct)
    {
        var candidates = await db.Queryable<QmGateOverride>()
            .Where(o => o.TenantId == tenantId
                        && !o.IsDeleted
                        && o.Status == MasterDataStatus.Enabled
                        && (o.Stage == stage || o.Stage == QmsStages.AllStages))
            .ToListAsync(ct);

        var active = candidates
            .Where(o => IsEffectiveOn(o.EffectiveFrom, o.EffectiveTo, now))
            .ToList();

        // 优先级：物料+往来单位 > 物料通用 > 往来单位通用（且同优先级中精确 stage 优先于 ALL）
        if (partnerId.HasValue)
        {
            var mAndP = active
                .Where(o => o.MaterialId == materialId && o.PartnerId == partnerId.Value)
                .OrderByDescending(o => o.Stage == stage)
                .ThenByDescending(o => o.UpdatedAt)
                .FirstOrDefault();
            if (mAndP is not null) return mAndP;
        }

        var matOnly = active
            .Where(o => o.MaterialId == materialId && o.PartnerId == null)
            .OrderByDescending(o => o.Stage == stage)
            .ThenByDescending(o => o.UpdatedAt)
            .FirstOrDefault();
        if (matOnly is not null) return matOnly;

        if (partnerId.HasValue)
        {
            var partnerOnly = active
                .Where(o => o.MaterialId == null && o.PartnerId == partnerId.Value)
                .OrderByDescending(o => o.Stage == stage)
                .ThenByDescending(o => o.UpdatedAt)
                .FirstOrDefault();
            if (partnerOnly is not null) return partnerOnly;
        }

        return null;
    }

    private async Task<(bool Checked, bool Passed, long? InspectionId, string Message)> EvaluateIqcHeaderAsync(
        long tenantId,
        long? inspectionId,
        long? sourceId,
        CancellationToken ct)
    {
        WmsPurIqcHeader? iqc = null;
        if (inspectionId is > 0)
        {
            iqc = await db.Queryable<WmsPurIqcHeader>()
                .Where(h => h.TenantId == tenantId && h.Id == inspectionId.Value && !h.IsDeleted)
                .FirstAsync(ct);
        }
        else if (sourceId is > 0)
        {
            iqc = await db.Queryable<WmsPurIqcHeader>()
                .Where(h => h.TenantId == tenantId && h.ReceiveId == sourceId.Value && !h.IsDeleted)
                .OrderByDescending(h => h.Id)
                .FirstAsync(ct);
        }

        if (iqc is null)
            return (false, false, null, string.Empty);

        var passed = iqc.DocStatus == 2
                     && string.Equals(iqc.Conclusion, PurchaseIqcConclusions.Qualified, StringComparison.OrdinalIgnoreCase);

        var msg = passed
            ? $"IQC 检验单 {iqc.DocNo} 已审核合格，质量门禁放行"
            : $"IQC 检验单 {iqc.DocNo} 未审核或结论非合格（状态={iqc.DocStatus}, 结论={iqc.Conclusion}），质量门禁拦截";

        return (true, passed, iqc.Id, msg);
    }

    private async Task<(bool Checked, bool Passed, long? InspectionId, string Message)> EvaluateStageInspectionAsync(
        long tenantId,
        string stage,
        QualityGateCheckRequest request,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("qm_stage_inspection", false))
        {
            return (false, false, null, string.Empty);
        }

        var normalizedReqLot = string.IsNullOrWhiteSpace(request.LotNo) ? null : request.LotNo.Trim();

        QmStageInspection? insp = null;
        if (request.InspectionId is > 0)
        {
            insp = await db.Queryable<QmStageInspection>()
                .Where(x => x.TenantId == tenantId
                            && !x.IsDeleted
                            && x.Stage == stage
                            && x.Id == request.InspectionId.Value)
                .FirstAsync(ct);

            if (insp is null)
            {
                return (true, false, null, $"指定的 {stage} 检验单（ID={request.InspectionId.Value}）不存在或阶段不匹配，质量门禁拦截放行");
            }

            if (insp.MaterialId != request.MaterialId)
            {
                return (true, false, insp.Id, $"指定的 {stage} 检验单「{insp.InspectNo}」物料与当前单据不一致，质量门禁拦截放行");
            }

            if (!IsStageInspectionSourceMatched(stage, insp, request))
            {
                return (true, false, insp.Id, $"指定的 {stage} 检验单「{insp.InspectNo}」关联来源单据与当前单据不一致，质量门禁拦截放行");
            }

            var inspLot = string.IsNullOrWhiteSpace(insp.LotNo) ? null : insp.LotNo.Trim();
            if (inspLot is not null
                && (normalizedReqLot is null || !string.Equals(inspLot, normalizedReqLot, StringComparison.OrdinalIgnoreCase)))
            {
                var reqLotDisplay = normalizedReqLot ?? "空";
                return (true, false, insp.Id,
                    $"指定的 {stage} 检验单「{insp.InspectNo}」批号「{inspLot}」与当前单据批号「{reqLotDisplay}」不一致，质量门禁拦截放行");
            }
        }
        else if (request.SourceId is > 0)
        {
            var candidates = await db.Queryable<QmStageInspection>()
                .Where(x => x.TenantId == tenantId
                            && !x.IsDeleted
                            && x.Stage == stage
                            && x.MaterialId == request.MaterialId
                            && (x.SourceId == request.SourceId.Value
                                || (stage == QmsStages.Fqc && x.WorkOrderId == request.SourceId.Value)
                                || (stage == QmsStages.Ipqc && (x.WorkOrderId == request.SourceId.Value || x.WoOperationId == request.SourceId.Value))))
                .OrderByDescending(x => x.Id)
                .ToListAsync(ct);

            insp = SelectBestStageInspection(candidates, normalizedReqLot);
        }
        else if (!string.IsNullOrWhiteSpace(request.SourceNo))
        {
            var sourceNo = request.SourceNo.Trim();
            var candidates = await db.Queryable<QmStageInspection>()
                .Where(x => x.TenantId == tenantId
                            && !x.IsDeleted
                            && x.Stage == stage
                            && x.MaterialId == request.MaterialId
                            && x.SourceNo == sourceNo)
                .OrderByDescending(x => x.Id)
                .ToListAsync(ct);

            insp = SelectBestStageInspection(candidates, normalizedReqLot);
        }

        if (insp is null)
        {
            return (false, false, null, string.Empty);
        }

        var passed = string.Equals(insp.Result, QmsStageInspectResults.Pass, StringComparison.OrdinalIgnoreCase)
                     && (!insp.IsWipFrozen || insp.WipFreezeReleased);

        var msg = passed
            ? $"{stage} 检验单 {insp.InspectNo} 检验合格，质量门禁放行"
            : $"{stage} 检验单 {insp.InspectNo} 未通过（结论={insp.Result}{(insp.IsWipFrozen && !insp.WipFreezeReleased ? "，在制已冻结" : string.Empty)}），质量门禁拦截放行";

        return (true, passed, insp.Id, msg);
    }

    private static bool IsStageInspectionSourceMatched(
        string stage,
        QmStageInspection insp,
        QualityGateCheckRequest request)
    {
        if (request.SourceId is not > 0)
        {
            return true;
        }

        var reqSourceId = request.SourceId.Value;
        if (stage == QmsStages.Fqc)
        {
            if (insp.WorkOrderId is > 0)
            {
                return insp.WorkOrderId.Value == reqSourceId;
            }
            if (insp.SourceId is > 0)
            {
                return insp.SourceId.Value == reqSourceId;
            }
            return true;
        }

        if (stage == QmsStages.Ipqc)
        {
            if (insp.WorkOrderId is > 0 || insp.WoOperationId is > 0 || insp.SourceId is > 0)
            {
                return insp.WorkOrderId == reqSourceId
                    || insp.WoOperationId == reqSourceId
                    || insp.SourceId == reqSourceId;
            }
            return true;
        }

        // OQC 允许检验单关联上游销售订单（sal_order）而门禁来自销售发货单（sal_delivery）的场景
        if (insp.SourceId is > 0
            && (string.IsNullOrWhiteSpace(insp.SourcePage)
                || string.IsNullOrWhiteSpace(request.SourcePage)
                || string.Equals(insp.SourcePage, request.SourcePage, StringComparison.OrdinalIgnoreCase)))
        {
            return insp.SourceId.Value == reqSourceId;
        }

        return true;
    }

    private static QmStageInspection? SelectBestStageInspection(
        IReadOnlyList<QmStageInspection> candidates,
        string? normalizedReqLot)
    {
        IEnumerable<QmStageInspection> filtered = candidates;
        if (normalizedReqLot is not null)
        {
            filtered = candidates.Where(x =>
                string.IsNullOrWhiteSpace(x.LotNo)
                || string.Equals(x.LotNo.Trim(), normalizedReqLot, StringComparison.OrdinalIgnoreCase));
        }

        return filtered
            .OrderByDescending(x => string.Equals(x.Result, QmsStageInspectResults.Pass, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => normalizedReqLot is not null
                && !string.IsNullOrWhiteSpace(x.LotNo)
                && string.Equals(x.LotNo.Trim(), normalizedReqLot, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();
    }

    private static bool? EvaluateExplicitConclusion(string? conclusion, bool? passed)
    {
        if (passed.HasValue)
            return passed.Value;

        if (string.IsNullOrWhiteSpace(conclusion))
            return null;

        return conclusion.Trim().ToLowerInvariant() switch
        {
            "qualified" or "pass" or "passed" or "concession" or "accept" or "accepted" => true,
            "unqualified" or "fail" or "failed" or "reject" or "rejected" or "pending" or "partial_qualified" => false,
            _ => null
        };
    }

    private static bool IsEffectiveOn(DateTime? from, DateTime? to, DateTime now)
    {
        if (from.HasValue)
        {
            var start = from.Value.TimeOfDay == TimeSpan.Zero ? from.Value.Date : from.Value;
            var target = from.Value.TimeOfDay == TimeSpan.Zero ? now.Date : now;
            if (target < start) return false;
        }

        if (to.HasValue)
        {
            if (to.Value.TimeOfDay == TimeSpan.Zero)
            {
                if (now.Date > to.Value.Date) return false;
            }
            else if (now > to.Value)
            {
                return false;
            }
        }

        return true;
    }

    private async Task ValidateOverrideRequestAsync(
        long tenantId,
        SaveGateOverrideRequest request,
        CancellationToken ct)
    {
        if (!QmsStages.IsValidOrAll(request.Stage))
            throw new BizException($"无效阶段：{request.Stage}", 422, 422);

        if (request.MaterialId is not > 0 && request.PartnerId is not > 0)
            throw new BizException("物料和往来单位至少须指定一项（全局开关请通过参数中心配置）", 422, 422);

        if (!MasterDataStatus.IsValid(request.Status))
            throw new BizException("状态仅支持 0(停用) 或 1(启用)", 422, 422);

        if (request.EffectiveFrom.HasValue && request.EffectiveTo.HasValue && request.EffectiveFrom > request.EffectiveTo)
            throw new BizException("生效开始时间不能晚于生效结束时间", 422, 422);

        if (request.MaterialId is > 0)
        {
            var exists = await db.Queryable<MdMaterial>()
                .AnyAsync(m => m.TenantId == tenantId && m.Id == request.MaterialId.Value && !m.IsDeleted, ct);
            if (!exists)
                throw new BizException($"物料 ID={request.MaterialId.Value} 不存在", 422, 422);
        }

        if (request.PartnerId is > 0)
        {
            var exists = await db.Queryable<MdPartner>()
                .AnyAsync(p => p.TenantId == tenantId && p.Id == request.PartnerId.Value && !p.IsDeleted, ct);
            if (!exists)
                throw new BizException($"往来单位 ID={request.PartnerId.Value} 不存在", 422, 422);
        }
    }

    private async Task<List<GateOverrideDto>> MapOverrideDtosAsync(
        long tenantId,
        List<QmGateOverride> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var matIds = rows.Where(r => r.MaterialId is > 0).Select(r => r.MaterialId!.Value).Distinct().ToList();
        var partnerIds = rows.Where(r => r.PartnerId is > 0).Select(r => r.PartnerId!.Value).Distinct().ToList();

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

        return rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId ?? 0, out var mat);
            partnerMap.TryGetValue(r.PartnerId ?? 0, out var partner);
            return new GateOverrideDto
            {
                Id = r.Id,
                Stage = r.Stage,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                PartnerId = r.PartnerId,
                PartnerCode = partner?.Code,
                PartnerName = partner?.Name,
                IsBypassed = r.IsBypassed,
                Reason = r.Reason,
                EffectiveFrom = r.EffectiveFrom,
                EffectiveTo = r.EffectiveTo,
                Status = r.Status,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }

    private async Task<List<GateLogDto>> MapLogDtosAsync(
        long tenantId,
        List<QmGateLog> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var matIds = rows.Select(r => r.MaterialId).Where(id => id > 0).Distinct().ToList();
        var partnerIds = rows.Where(r => r.PartnerId is > 0).Select(r => r.PartnerId!.Value).Distinct().ToList();
        var planIds = rows.Where(r => r.PlanId is > 0).Select(r => r.PlanId!.Value).Distinct().ToList();
        var opIds = rows.Where(r => r.OperatorId is > 0).Select(r => r.OperatorId!.Value).Distinct().ToList();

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

        var planMap = planIds.Count == 0
            ? new Dictionary<long, QmInspectPlan>()
            : (await db.Queryable<QmInspectPlan>()
                    .Where(p => p.TenantId == tenantId && planIds.Contains(p.Id) && !p.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(p => p.Id);

        var opMap = opIds.Count == 0
            ? new Dictionary<long, SysUser>()
            : (await db.Queryable<SysUser>()
                    .Where(u => u.TenantId == tenantId && opIds.Contains(u.Id) && !u.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(u => u.Id);

        return rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId, out var mat);
            partnerMap.TryGetValue(r.PartnerId ?? 0, out var partner);
            planMap.TryGetValue(r.PlanId ?? 0, out var plan);
            opMap.TryGetValue(r.OperatorId ?? 0, out var user);
            return new GateLogDto
            {
                Id = r.Id,
                Stage = r.Stage,
                SourcePage = r.SourcePage,
                SourceId = r.SourceId,
                SourceNo = r.SourceNo,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                PartnerId = r.PartnerId,
                PartnerCode = partner?.Code,
                PartnerName = partner?.Name,
                Decision = r.Decision,
                BypassReason = r.BypassReason,
                PlanId = r.PlanId,
                PlanCode = plan?.PlanCode,
                InspectionId = r.InspectionId,
                OperatorId = r.OperatorId,
                OperatorName = user?.Name ?? user?.Account,
                EvaluatedAt = r.EvaluatedAt,
                DetailMessage = r.DetailMessage
            };
        }).ToList();
    }
}
