using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Materials.Services;

public sealed class WipQuery : PageQuery
{
    public long? WorkOrderId { get; set; }
    public long? MaterialId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public string? Keyword { get; set; }
    public bool OnlyNonZero { get; set; }
}

public sealed class WipLedgerQuery : PageQuery
{
    public long? WorkOrderId { get; set; }
    public long? MaterialId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public string? MoveType { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
}

public sealed class RecordWipMoveRequest
{
    public long WorkOrderId { get; set; }
    public long? OperationId { get; set; }
    public int? StepSeq { get; set; }
    public long MaterialId { get; set; }
    public long? UomId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public string MoveType { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public string? SourceNo { get; set; }
    public long? PostingId { get; set; }
    public string? Remark { get; set; }
}

public sealed class WipBalanceDto
{
    public long Id { get; init; }
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public string WorkOrderStatus { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long UomId { get; init; }
    public string UomCode { get; init; } = string.Empty;
    public string UomName { get; init; } = string.Empty;
    public long LineSideWarehouseId { get; init; }
    public string? LineSideWarehouseCode { get; init; }
    public string? LineSideWarehouseName { get; init; }
    public decimal IssuedQty { get; init; }
    public decimal ReturnedQty { get; init; }
    public decimal BackflushQty { get; init; }
    public decimal ConsumedByCompletionQty { get; init; }
    public decimal ScrapQty { get; init; }
    public decimal WipQty { get; init; }
    public bool IsEquationBalanced { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class WipLedgerDto
{
    public long Id { get; init; }
    public long WipBalanceId { get; init; }
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long? OperationId { get; init; }
    public int? StepSeq { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long LineSideWarehouseId { get; init; }
    public string? LineSideWarehouseName { get; init; }
    public string MoveType { get; init; } = string.Empty;
    public decimal QtyDelta { get; init; }
    public decimal WipAfter { get; init; }
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public string? SourceNo { get; init; }
    public long? PostingId { get; init; }
    public long OperatorId { get; init; }
    public DateTime OccurredAt { get; init; }
    public string? TraceId { get; init; }
    public string? Remark { get; init; }
}

public sealed class LineSideWipSummaryDto
{
    public long LineSideWarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public decimal IssuedQty { get; init; }
    public decimal ReturnedQty { get; init; }
    public decimal BackflushQty { get; init; }
    public decimal ConsumedByCompletionQty { get; init; }
    public decimal ScrapQty { get; init; }
    public decimal WipQty { get; init; }
}

public sealed class OperationWipSummaryDto
{
    public long WorkOrderOperationId { get; init; }
    public int StepSeq { get; init; }
    public long OperationId { get; init; }
    public string OperationCode { get; init; } = string.Empty;
    public string OperationName { get; init; } = string.Empty;
    public decimal PlanQty { get; init; }
    public decimal InQty { get; init; }
    public decimal GoodQty { get; init; }
    public decimal NgQty { get; init; }
    public decimal ScrapQty { get; init; }
    public decimal OperationWipQty { get; init; }
    public string Status { get; init; } = string.Empty;
}

public sealed class WorkOrderWipSummaryDto
{
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public string WorkOrderStatus { get; init; } = string.Empty;
    public decimal PlanQty { get; init; }
    public decimal CompletedQty { get; init; }
    public decimal GoodQty { get; init; }
    public decimal NgQty { get; init; }
    public decimal ScrapQty { get; init; }
    public decimal TotalIssuedQty { get; init; }
    public decimal TotalReturnedQty { get; init; }
    public decimal TotalBackflushQty { get; init; }
    public decimal TotalConsumedByCompletionQty { get; init; }
    public decimal TotalScrapQty { get; init; }
    public decimal TotalWipQty { get; init; }
    public bool IsBalanced { get; init; }
    public string? BalanceCheckMessage { get; init; }
    public IReadOnlyList<LineSideWipSummaryDto> LineSideSummary { get; init; } = [];
    public IReadOnlyList<OperationWipSummaryDto> OperationWip { get; init; } = [];
    public IReadOnlyList<WipBalanceDto> MaterialBalances { get; init; } = [];
}

/// <summary>
/// 在制品（WIP）数量账与投入产出平衡校验服务契约（B4-04，供 S4/S5/S7 调用）。
/// </summary>
public interface IMesWipService
{
    Task<WipBalanceDto> RecordWipMoveAsync(RecordWipMoveRequest request, CancellationToken ct = default);
    Task<WorkOrderWipSummaryDto> GetWorkOrderWipSummaryAsync(long workOrderId, CancellationToken ct = default);
    Task<PagedResult<WipBalanceDto>> GetWipPageAsync(WipQuery query, CancellationToken ct = default);
    Task<PagedResult<WipLedgerDto>> GetWipLedgersAsync(WipLedgerQuery query, CancellationToken ct = default);
}
