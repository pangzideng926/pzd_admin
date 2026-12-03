using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Materials.Services;

public sealed class BackflushLogQuery : PageQuery
{
    public long? WorkOrderId { get; set; }
    public long? OperationId { get; set; }
    public long? ReportId { get; set; }
    public long? MaterialId { get; set; }
    public string? TriggerType { get; set; }
    public string? Status { get; set; }
    public string? Keyword { get; set; }
}

public sealed class BackflushRequest
{
    public long WorkOrderId { get; set; }
    public long? OperationId { get; set; }
    public long? ReportId { get; set; }
    public string TriggerType { get; set; } = "report";
    public decimal ProducedQty { get; set; }
    public long? WarehouseId { get; set; }
    public string? Remark { get; set; }
}

public sealed class BackflushLogDto
{
    public long Id { get; init; }
    public string BackflushNo { get; init; } = string.Empty;
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long? OperationId { get; init; }
    public long? ReportId { get; init; }
    public string TriggerType { get; init; } = string.Empty;
    public decimal ProducedQty { get; init; }
    public long? WoMaterialId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal ExpectedQty { get; init; }
    public decimal DeductedQty { get; init; }
    public decimal ShortageQty { get; init; }
    public long? PostingId { get; init; }
    public long? VarianceStocktakePlanId { get; init; }
    public string? VarianceStocktakePlanNo { get; init; }
    public string Status { get; init; } = string.Empty;
    public bool IsReversed { get; init; }
    public long? ReversalOfId { get; init; }
    public string? Remark { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class BackflushExecutionResultDto
{
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long? ReportId { get; init; }
    public string TriggerType { get; init; } = string.Empty;
    public decimal ProducedQty { get; init; }
    public decimal TotalExpectedQty { get; init; }
    public decimal TotalDeductedQty { get; init; }
    public decimal TotalShortageQty { get; init; }
    public long? VarianceStocktakePlanId { get; init; }
    public IReadOnlyList<BackflushLogDto> Logs { get; init; } = [];
}

/// <summary>
/// 生产倒扣料引擎服务契约（B4-03）。
/// </summary>
public interface IMesBackflushService
{
    Task<BackflushExecutionResultDto> ExecuteBackflushAsync(BackflushRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<BackflushLogDto>> ReverseBackflushAsync(long reportOrCompletionId, CancellationToken ct = default);
    Task<PagedResult<BackflushLogDto>> GetBackflushLogsAsync(BackflushLogQuery query, CancellationToken ct = default);
}
