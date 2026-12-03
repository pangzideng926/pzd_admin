namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// 报工完成/撤销冲回回调钩子上下文（供 S4 倒扣料、S6 IPQC 门禁等模块挂接）。
/// </summary>
public sealed class MesReportHookContext
{
    public long TenantId { get; init; }
    public long ReportId { get; init; }
    public string ReportNo { get; init; } = string.Empty;
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long WoOperationId { get; init; }
    public int StepSeq { get; init; }
    public string OperationCode { get; init; } = string.Empty;
    public string OperationName { get; init; } = string.Empty;
    public long? WorkCenterId { get; init; }
    public long? DispatchId { get; init; }
    public long OperatorId { get; init; }
    public decimal GoodQty { get; init; }
    public decimal NgQty { get; init; }
    public decimal ScrapQty { get; init; }
    public decimal WorkMinutes { get; init; }
    public string? BarcodeCode { get; init; }
    public string? DefectReason { get; init; }
    public DateTime OccurredAt { get; init; }
    public long? ReversalOfId { get; init; }
    public bool IsFinalOperation { get; init; }
}

/// <summary>
/// MES 报工扩展钩子接口：
/// 在同一数据库事务内于工序数量回写后执行，抛出异常将触发整笔报工或冲回原子回滚。
/// </summary>
public interface IMesReportHook
{
    Task OnReportCompletedAsync(MesReportHookContext context, CancellationToken ct = default);
    Task OnReportReversedAsync(MesReportHookContext context, CancellationToken ct = default);
}
