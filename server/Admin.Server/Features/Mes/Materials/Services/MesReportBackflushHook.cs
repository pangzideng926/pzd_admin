using Admin.Framework.Tenancy;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Services;

/// <summary>
/// S5 报工与 S4 倒扣料跨模块桥接钩子：
/// 在同一数据库事务内响应工序完工报工与报工撤销冲回，自动触发/冲回 <c>backflush</c> 子件倒扣料。
/// </summary>
public sealed class MesReportBackflushHook(
    ISqlSugarClient db,
    IMesBackflushService backflushService,
    ICurrentTenant currentTenant) : IMesReportHook
{
    public async Task OnReportCompletedAsync(MesReportHookContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var producedQty = context.GoodQty + context.ScrapQty;
        if (producedQty <= 0m || context.WorkOrderId <= 0)
        {
            return;
        }

        var issueModes = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == context.TenantId
                        && m.WorkOrderId == context.WorkOrderId
                        && !m.IsDeleted)
            .Select(m => m.IssueMode)
            .ToListAsync(ct);

        if (!issueModes.Any(mode => string.Equals(mode, BomIssueModes.Backflush, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        using var tenantScope = context.TenantId > 0 && currentTenant.TenantId != context.TenantId
            ? currentTenant.Change(context.TenantId)
            : null;

        await backflushService.ExecuteBackflushAsync(new BackflushRequest
        {
            WorkOrderId = context.WorkOrderId,
            OperationId = context.WoOperationId > 0 ? context.WoOperationId : null,
            ReportId = context.ReportId > 0 ? context.ReportId : null,
            TriggerType = MesBackflushTriggerTypes.Report,
            ProducedQty = producedQty,
            Remark = string.IsNullOrWhiteSpace(context.ReportNo)
                ? "报工自动倒扣料"
                : $"报工 {context.ReportNo} 自动倒扣料"
        }, ct);
    }

    public async Task OnReportReversedAsync(MesReportHookContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var targetReportId = context.ReversalOfId is > 0
            ? context.ReversalOfId.Value
            : context.ReportId;

        if (targetReportId <= 0)
        {
            return;
        }

        using var tenantScope = context.TenantId > 0 && currentTenant.TenantId != context.TenantId
            ? currentTenant.Change(context.TenantId)
            : null;

        await backflushService.ReverseBackflushAsync(targetReportId, ct);
    }
}
