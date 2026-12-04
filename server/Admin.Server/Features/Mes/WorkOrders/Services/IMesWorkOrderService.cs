using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.WorkOrders.Services;

public sealed class WorkOrderQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? Status { get; set; }
    public long? MaterialId { get; set; }
    public long? WorkCenterId { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
}

public sealed class CreateWorkOrderRequest
{
    public long? OrgId { get; set; }
    public string? WoNo { get; set; }
    public long MaterialId { get; set; }
    public long? UomId { get; set; }
    public decimal PlanQty { get; set; }
    public long? BomId { get; set; }
    public long? RoutingId { get; set; }
    public long? WorkCenterId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public int? Priority { get; set; }
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public string? Remark { get; set; }
    public bool ReleaseImmediately { get; set; }
}

public sealed class UpdateWorkOrderRequest
{
    public decimal PlanQty { get; set; }
    public long? BomId { get; set; }
    public long? RoutingId { get; set; }
    public long? WorkCenterId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public int? Priority { get; set; }
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public string? Remark { get; set; }
}

public sealed class CreateWorkOrderFromSalesOrderRequest
{
    public long SalesOrderId { get; set; }
    public long SalesOrderLineId { get; set; }
    public decimal? PlanQty { get; set; }
    public long? BomId { get; set; }
    public long? RoutingId { get; set; }
    public long? WorkCenterId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public int? Priority { get; set; }
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public string? Remark { get; set; }
}

public sealed class ApplyOperationReportRequest
{
    public long WorkOrderId { get; set; }
    public long? WorkOrderOperationId { get; set; }
    public int? StepSeq { get; set; }
    public decimal InQtyDelta { get; set; }
    public decimal GoodQtyDelta { get; set; }
    public decimal NgQtyDelta { get; set; }
    public decimal ScrapQtyDelta { get; set; }
}

public sealed class ApplyMaterialIssueRequest
{
    public long WorkOrderId { get; set; }
    public long? WorkOrderMaterialId { get; set; }
    public long? MaterialId { get; set; }
    public decimal IssuedQtyDelta { get; set; }
    public decimal ReturnedQtyDelta { get; set; }
    public decimal BackflushQtyDelta { get; set; }
}

public sealed class WorkOrderSubstituteSnapshotDto
{
    public long SubstituteMaterialId { get; set; }
    public string SubstituteMaterialCode { get; set; } = string.Empty;
    public string SubstituteMaterialName { get; set; } = string.Empty;
    public int Priority { get; set; }
    public decimal Ratio { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
}

public sealed class WorkOrderMaterialDto
{
    public long Id { get; set; }
    public long WorkOrderId { get; set; }
    public int LineNo { get; set; }
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public string? ControlType { get; set; }
    public long UomId { get; set; }
    public string UomCode { get; set; } = string.Empty;
    public string UomName { get; set; } = string.Empty;
    public decimal UnitQty { get; set; }
    public decimal ScrapRate { get; set; }
    public decimal RequiredQty { get; set; }
    public decimal IssuedQty { get; set; }
    public decimal ReturnedQty { get; set; }
    public decimal BackflushQty { get; set; }
    public decimal StillRequiredQty { get; set; }
    public string IssueMode { get; set; } = "pick";
    public string? SubstitutesJson { get; set; }
    public IReadOnlyList<WorkOrderSubstituteSnapshotDto> Substitutes { get; set; } = [];
    public long? SnapshotBomLineId { get; set; }
    public string? Remark { get; set; }
}

public sealed class WorkOrderOperationDto
{
    public long Id { get; set; }
    public long WorkOrderId { get; set; }
    public int StepSeq { get; set; }
    public long OperationId { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public bool NeedReport { get; set; }
    public bool NeedQc { get; set; }
    public string QcCheckpointType { get; set; } = "none";
    public int? PredecessorStepSeq { get; set; }
    public int? SuccessorStepSeq { get; set; }
    public decimal SetupMinutes { get; set; }
    public decimal RunMinutes { get; set; }
    public decimal PlanQty { get; set; }
    public decimal InQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Remark { get; set; }
}

public sealed class WorkOrderListItemDto
{
    public long Id { get; set; }
    public long OrgId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long UomId { get; set; }
    public string UomCode { get; set; } = string.Empty;
    public string UomName { get; set; } = string.Empty;
    public decimal PlanQty { get; set; }
    public decimal CompletedQty { get; set; }
    public decimal ReceiptedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public long? BomId { get; set; }
    public string? BomVersion { get; set; }
    public long? RoutingId { get; set; }
    public string? RoutingVersion { get; set; }
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public string? LineSideWarehouseCode { get; set; }
    public string? LineSideWarehouseName { get; set; }
    public long? MaterialDefaultWarehouseId { get; set; }
    public long? MaterialDefaultLocationId { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public string? SourceNo { get; set; }
    public int Priority { get; set; }
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public DateTime? ActualStartAt { get; set; }
    public DateTime? ActualEndAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public long? ReleasedBy { get; set; }
    public DateTime? ReleasedAt { get; set; }
    public long? ClosedBy { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? Remark { get; set; }
    public int MaterialCount { get; set; }
    public int OperationCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class WorkOrderDetailDto
{
    public long Id { get; set; }
    public long OrgId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long UomId { get; set; }
    public string UomCode { get; set; } = string.Empty;
    public string UomName { get; set; } = string.Empty;
    public decimal PlanQty { get; set; }
    public decimal CompletedQty { get; set; }
    public decimal ReceiptedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public long? BomId { get; set; }
    public string? BomVersion { get; set; }
    public long? RoutingId { get; set; }
    public string? RoutingVersion { get; set; }
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public string? LineSideWarehouseCode { get; set; }
    public string? LineSideWarehouseName { get; set; }
    public long? MaterialDefaultWarehouseId { get; set; }
    public long? MaterialDefaultLocationId { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public string? SourceNo { get; set; }
    public int Priority { get; set; }
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public DateTime? ActualStartAt { get; set; }
    public DateTime? ActualEndAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public long? ReleasedBy { get; set; }
    public DateTime? ReleasedAt { get; set; }
    public long? ClosedBy { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? Remark { get; set; }
    public int Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public IReadOnlyList<WorkOrderMaterialDto> Materials { get; set; } = [];
    public IReadOnlyList<WorkOrderOperationDto> Operations { get; set; } = [];
}

public sealed class KitCheckLineDto
{
    public long WorkOrderMaterialId { get; set; }
    public int LineNo { get; set; }
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long UomId { get; set; }
    public string UomCode { get; set; } = string.Empty;
    public string UomName { get; set; } = string.Empty;
    public decimal RequiredQty { get; set; }
    public decimal IssuedQty { get; set; }
    public decimal ReturnedQty { get; set; }
    public decimal StillRequiredQty { get; set; }
    public decimal AvailableQty { get; set; }
    public decimal ShortageQty { get; set; }
    public bool IsKitted { get; set; }
    public decimal KitRate { get; set; }
    public string IssueMode { get; set; } = "pick";
}

public sealed class WorkOrderKitCheckDto
{
    public long WorkOrderId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long? WarehouseId { get; set; }
    public bool IsAllKitted { get; set; }
    public decimal OverallKitRate { get; set; }
    public int TotalLines { get; set; }
    public int KittedLines { get; set; }
    public int ShortageLines { get; set; }
    public DateTime CheckedAt { get; set; }
    public IReadOnlyList<KitCheckLineDto> Lines { get; set; } = [];
}

public sealed class SalesOrderPushCandidateDto
{
    public long SalesOrderId { get; set; }
    public string DocNo { get; set; } = string.Empty;
    public long SalesOrderLineId { get; set; }
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long UomId { get; set; }
    public string UomName { get; set; } = string.Empty;
    public decimal OrderQty { get; set; }
    public decimal PlannedQty { get; set; }
    public decimal RemainingQty { get; set; }
    public DateTime? DeliveryDate { get; set; }
}

/// <summary>
/// 生产工单（B3-04）与工序展开/回写（B3-05）应用服务契约。
/// </summary>
public interface IMesWorkOrderService
{
    Task<PagedResult<WorkOrderListItemDto>> GetWorkOrdersAsync(WorkOrderQuery query, CancellationToken ct = default);
    Task<WorkOrderDetailDto> GetWorkOrderByIdAsync(long id, CancellationToken ct = default);
    Task<WorkOrderDetailDto> CreateWorkOrderAsync(CreateWorkOrderRequest request, CancellationToken ct = default);
    Task<WorkOrderDetailDto> CreateFromSalesOrderAsync(CreateWorkOrderFromSalesOrderRequest request, CancellationToken ct = default);
    Task<WorkOrderDetailDto> UpdateWorkOrderAsync(long id, UpdateWorkOrderRequest request, CancellationToken ct = default);
    Task DeleteWorkOrderAsync(long id, CancellationToken ct = default);

    Task<WorkOrderDetailDto> ReleaseAsync(long id, CancellationToken ct = default);
    Task<WorkOrderDetailDto> PauseAsync(long id, CancellationToken ct = default);
    Task<WorkOrderDetailDto> ResumeAsync(long id, CancellationToken ct = default);
    Task<WorkOrderDetailDto> CloseAsync(long id, CancellationToken ct = default);
    Task<WorkOrderDetailDto> ReopenAsync(long id, CancellationToken ct = default);
    Task<WorkOrderDetailDto> CancelAsync(long id, CancellationToken ct = default);

    Task<WorkOrderKitCheckDto> CheckKitAsync(long id, long? warehouseId = null, CancellationToken ct = default);
    Task<IReadOnlyList<SalesOrderPushCandidateDto>> GetSalesOrderCandidatesAsync(string? keyword = null, CancellationToken ct = default);

    /// <summary>B3-05：供后续 S4/S5 报工与撤销回写工序数量、工单汇总数量与流转状态（支持正负冲回，严格守恒）。</summary>
    Task<WorkOrderDetailDto> ApplyOperationReportAsync(ApplyOperationReportRequest request, CancellationToken ct = default);

    /// <summary>B3-05：供后续 S4 生产领料/退料/倒扣料回写工单用料数量（支持正负冲回，严格守恒）。</summary>
    Task<WorkOrderDetailDto> ApplyMaterialIssueAsync(ApplyMaterialIssueRequest request, CancellationToken ct = default);
}
