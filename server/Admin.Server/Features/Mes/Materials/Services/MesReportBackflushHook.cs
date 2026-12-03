using Admin.Framework.Tenancy;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Services;

/// <summary>
/// S5 报工与 S4 倒扣料跨模块桥接钩子：
/// 在同一数据库事务内响应末道工序完工报工与报工撤销冲回，自动触发/冲回 <c>backflush</c> 子件倒扣料，
/// 并同步核销/冲回报废部分对应的在制余额以免残留虚假 WIP。
/// </summary>
public sealed class MesReportBackflushHook(
    ISqlSugarClient db,
    IMesBackflushService backflushService,
    ICurrentTenant currentTenant,
    IMesWipService? wipService = null) : IMesReportHook
{
    public async Task OnReportCompletedAsync(MesReportHookContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var producedQty = context.GoodQty + context.ScrapQty;
        if (producedQty <= 0m || context.WorkOrderId <= 0)
        {
            return;
        }

        // 未绑定工序的倒扣子件仅在末道工序完工报工时触发一次，避免多道工序路线下重复倒扣与虚假 WIP
        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == context.TenantId
                        && o.WorkOrderId == context.WorkOrderId
                        && !o.IsDeleted)
            .ToListAsync(ct);

        var isFinalOperation = ops.Count > 0
            ? ResolveIsFinalOperation(ops, context)
            : context.IsFinalOperation;

        if (!isFinalOperation)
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

        var bfResult = await backflushService.ExecuteBackflushAsync(new BackflushRequest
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

        if (context.ScrapQty > 0m && wipService is not null && bfResult.Logs.Count > 0 && context.ReportId > 0)
        {
            var alreadyRecordedScrap = await db.Queryable<MesWipLedger>()
                .AnyAsync(l => l.TenantId == context.TenantId
                               && !l.IsDeleted
                               && l.WorkOrderId == context.WorkOrderId
                               && l.SourcePage == "mes_report"
                               && l.SourceId == context.ReportId
                               && l.MoveType == MesWipMoveTypes.Scrap, ct);

            if (!alreadyRecordedScrap)
            {
                foreach (var grp in bfResult.Logs.GroupBy(l => l.MaterialId))
                {
                    var totalDeducted = grp.Sum(l => l.DeductedQty);
                    if (totalDeducted <= 0m)
                    {
                        continue;
                    }

                    var scrapWip = context.GoodQty <= 0m
                        ? totalDeducted
                        : Math.Round(totalDeducted * (context.ScrapQty / producedQty), 6, MidpointRounding.AwayFromZero);
                    scrapWip = Math.Min(totalDeducted, scrapWip);

                    if (scrapWip <= 0m)
                    {
                        continue;
                    }

                    await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
                    {
                        WorkOrderId = context.WorkOrderId,
                        OperationId = context.WoOperationId > 0 ? context.WoOperationId : null,
                        StepSeq = context.StepSeq > 0 ? context.StepSeq : null,
                        MaterialId = grp.Key,
                        MoveType = MesWipMoveTypes.Scrap,
                        Qty = scrapWip,
                        SourcePage = "mes_report",
                        SourceId = context.ReportId,
                        SourceNo = string.IsNullOrWhiteSpace(context.ReportNo) ? null : context.ReportNo,
                        Remark = string.IsNullOrWhiteSpace(context.ReportNo)
                            ? "报工报废核销倒扣在制"
                            : $"报工 {context.ReportNo} 报废核销倒扣在制"
                    }, ct);
                }
            }
        }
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

        if (wipService is not null && db.DbMaintenance.IsAnyTable("mes_wip_ledger", false))
        {
            var scrapLedgers = await db.Queryable<MesWipLedger>()
                .Where(l => l.TenantId == context.TenantId
                            && !l.IsDeleted
                            && l.WorkOrderId == context.WorkOrderId
                            && l.SourcePage == "mes_report"
                            && l.SourceId == targetReportId
                            && l.MoveType == MesWipMoveTypes.Scrap)
                .ToListAsync(ct);

            if (scrapLedgers.Count > 0)
            {
                var reversalLedgers = await db.Queryable<MesWipLedger>()
                    .Where(l => l.TenantId == context.TenantId
                                && !l.IsDeleted
                                && l.WorkOrderId == context.WorkOrderId
                                && l.SourcePage == "mes_report"
                                && l.SourceId == targetReportId
                                && l.MoveType == MesWipMoveTypes.ScrapReversal)
                    .ToListAsync(ct);

                var netByDim = new Dictionary<(long MaterialId, long LineSideWhId), decimal>();
                foreach (var l in scrapLedgers)
                {
                    var key = (l.MaterialId, l.LineSideWarehouseId);
                    netByDim[key] = netByDim.GetValueOrDefault(key, 0m) + Math.Abs(l.QtyDelta);
                }
                foreach (var r in reversalLedgers)
                {
                    var key = (r.MaterialId, r.LineSideWarehouseId);
                    netByDim[key] = netByDim.GetValueOrDefault(key, 0m) - Math.Abs(r.QtyDelta);
                }

                foreach (var ((matId, lineSideWhId), qtyToRestore) in netByDim)
                {
                    if (qtyToRestore <= 0m)
                    {
                        continue;
                    }

                    await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
                    {
                        WorkOrderId = context.WorkOrderId,
                        OperationId = context.WoOperationId > 0 ? context.WoOperationId : null,
                        StepSeq = context.StepSeq > 0 ? context.StepSeq : null,
                        MaterialId = matId,
                        LineSideWarehouseId = lineSideWhId,
                        MoveType = MesWipMoveTypes.ScrapReversal,
                        Qty = qtyToRestore,
                        SourcePage = "mes_report",
                        SourceId = targetReportId,
                        SourceNo = string.IsNullOrWhiteSpace(context.ReportNo) ? null : context.ReportNo,
                        Remark = $"撤销报工回冲报废在制 ({targetReportId})"
                    }, ct);
                }
            }
        }

        await backflushService.ReverseBackflushAsync(targetReportId, ct);
    }

    private static bool ResolveIsFinalOperation(
        IReadOnlyList<MesWorkOrderOperation> ops,
        MesReportHookContext context)
    {
        var maxStepSeq = ops.Max(o => o.StepSeq);
        if (context.WoOperationId > 0)
        {
            var currentOp = ops.FirstOrDefault(o => o.Id == context.WoOperationId);
            if (currentOp is not null)
            {
                return currentOp.StepSeq == maxStepSeq;
            }
        }

        if (context.StepSeq > 0)
        {
            return context.StepSeq == maxStepSeq;
        }

        return context.IsFinalOperation;
    }
}
