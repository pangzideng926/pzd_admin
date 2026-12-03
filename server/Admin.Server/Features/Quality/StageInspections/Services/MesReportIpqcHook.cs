using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.Quality.StageInspections.Services;

/// <summary>
/// S6 B6-03 MES 报工自动触发 IPQC 首/巡/末检钩子：
/// 当工序 <c>NeedQc == true</c> 或 <c>QcCheckpointType</c> 为 <c>first</c>/<c>patrol</c>/<c>final</c>，
/// 且 IPQC 质量门禁启用且物料未豁免时，幂等生成一条 <c>Stage = "IPQC"</c> 检验单。
/// </summary>
public sealed class MesReportIpqcHook(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    IParamResolver paramResolver,
    IQmStageInspectionService stageInspectionService) : IMesReportHook
{
    public async Task OnReportCompletedAsync(MesReportHookContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.WorkOrderId <= 0 || context.WoOperationId <= 0 || context.ReportId <= 0)
        {
            return;
        }

        if (!db.DbMaintenance.IsAnyTable("qm_stage_inspection", false))
        {
            return;
        }

        var op = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == context.TenantId && o.Id == context.WoOperationId && !o.IsDeleted)
            .FirstAsync(ct);

        if (op is null)
        {
            return;
        }

        var checkpoint = string.IsNullOrWhiteSpace(op.QcCheckpointType)
            ? "none"
            : op.QcCheckpointType.Trim().ToLowerInvariant();

        var isCheckpointActive = QmsStageInspectSubTypes.IpqcTypes.Contains(checkpoint);
        if (!op.NeedQc && !isCheckpointActive)
        {
            return;
        }

        var wo = await db.Queryable<MesWorkOrder>()
            .Where(w => w.TenantId == context.TenantId && w.Id == context.WorkOrderId && !w.IsDeleted)
            .FirstAsync(ct);

        if (wo is null)
        {
            return;
        }

        using var tenantScope = context.TenantId > 0 && currentTenant.TenantId != context.TenantId
            ? currentTenant.Change(context.TenantId)
            : null;

        if (!await IsIpqcEnabledForMaterialAsync(context.TenantId, wo.MaterialId, ct))
        {
            return;
        }

        // 幂等检查：同一报工单已生成过 IPQC 检验单则不重复生成
        var alreadyExists = await db.Queryable<QmStageInspection>()
            .AnyAsync(x => x.TenantId == context.TenantId
                           && !x.IsDeleted
                           && x.Stage == QmsStages.Ipqc
                           && x.ReportId == context.ReportId, ct);

        if (alreadyExists)
        {
            return;
        }

        var subType = isCheckpointActive ? checkpoint : QmsStageInspectSubTypes.First;
        var lotQty = context.GoodQty + context.NgQty + context.ScrapQty;
        if (lotQty <= 0m)
        {
            lotQty = op.PlanQty > 0m ? op.PlanQty : 1m;
        }

        await stageInspectionService.CreateAsync(new CreateStageInspectionRequest
        {
            Stage = QmsStages.Ipqc,
            SubType = subType,
            SourcePage = "mes_report",
            SourceId = context.ReportId,
            SourceNo = context.ReportNo,
            WorkOrderId = context.WorkOrderId,
            WoOperationId = context.WoOperationId,
            ReportId = context.ReportId,
            MaterialId = wo.MaterialId,
            LotQty = lotQty,
            Remark = $"报工 {context.ReportNo}（工序 {op.StepSeq} {op.OperationName}）自动触发 IPQC {subType} 检验"
        }, ct);
    }

    public async Task OnReportReversedAsync(MesReportHookContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var targetReportId = context.ReversalOfId is > 0
            ? context.ReversalOfId.Value
            : context.ReportId;

        if (targetReportId <= 0 || !db.DbMaintenance.IsAnyTable("qm_stage_inspection", false))
        {
            return;
        }

        var pendingIpqcs = await db.Queryable<QmStageInspection>()
            .Where(x => x.TenantId == context.TenantId
                        && !x.IsDeleted
                        && x.Stage == QmsStages.Ipqc
                        && x.ReportId == targetReportId
                        && x.Result == QmsStageInspectResults.Pending)
            .Select(x => x.Id)
            .ToListAsync(ct);

        foreach (var inspId in pendingIpqcs)
        {
            await db.Updateable<QmStageInspection>()
                .SetColumns(x => new QmStageInspection
                {
                    IsDeleted = true,
                    UpdatedAt = DateTime.UtcNow
                })
                .Where(x => x.Id == inspId && x.TenantId == context.TenantId)
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task<bool> IsIpqcEnabledForMaterialAsync(long tenantId, long materialId, CancellationToken ct)
    {
        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.TenantId == tenantId && m.Id == materialId && !m.IsDeleted)
            .FirstAsync(ct);

        string? treePath = null;
        if (material?.CategoryId is > 0)
        {
            var category = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.TenantId == tenantId && c.Id == material.CategoryId.Value && !c.IsDeleted)
                .FirstAsync(ct);
            treePath = category?.TreePath;
        }

        var paramCtx = new ParamResolveContext(
            MaterialId: materialId,
            CategoryAncestorIds: material?.CategoryId is > 0 ? [material.CategoryId.Value] : null,
            CategoryTreePath: treePath);

        try
        {
            var enabled = await paramResolver.GetAsync<bool>(QmsEngineParamKeys.GateIpqcEnabled, paramCtx, ct);
            if (!enabled)
            {
                return false;
            }
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            // 参数未注册时默认开启
        }

        if (db.DbMaintenance.IsAnyTable("qm_gate_override", false))
        {
            var now = DateTime.UtcNow;
            var overrides = await db.Queryable<QmGateOverride>()
                .Where(o => o.TenantId == tenantId
                            && !o.IsDeleted
                            && o.Status == MasterDataStatus.Enabled
                            && (o.Stage == QmsStages.Ipqc || o.Stage == QmsStages.AllStages)
                            && o.MaterialId == materialId
                            && o.PartnerId == null)
                .ToListAsync(ct);

            var active = overrides
                .Where(o => (!o.EffectiveFrom.HasValue || now >= o.EffectiveFrom.Value)
                            && (!o.EffectiveTo.HasValue || now <= o.EffectiveTo.Value))
                .OrderByDescending(o => o.Stage == QmsStages.Ipqc)
                .ThenByDescending(o => o.UpdatedAt)
                .FirstOrDefault();

            if (active is { IsBypassed: true })
            {
                return false;
            }
        }

        return true;
    }
}
