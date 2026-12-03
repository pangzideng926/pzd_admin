using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Execution.Services;

// ==================== B5-01 派工与排程 DTOs ====================

public sealed class DispatchQuery : PageQuery
{
    public string? Keyword { get; set; }
    public long? WorkCenterId { get; set; }
    public long? WorkOrderId { get; set; }
    public long? AssigneeUserId { get; set; }
    public long? ShiftId { get; set; }
    public DateTime? ScheduledDate { get; set; }
    public DateTime? ScheduledDateFrom { get; set; }
    public DateTime? ScheduledDateTo { get; set; }
    public string? Status { get; set; }
}

public sealed class PendingDispatchQuery : PageQuery
{
    public string? Keyword { get; set; }
    public long? WorkCenterId { get; set; }
    public long? WorkOrderId { get; set; }
    public bool IncludeDispatched { get; set; }
}

public sealed class PendingDispatchOperationDto
{
    public long WorkOrderId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public int WoPriority { get; set; }
    public string WoStatus { get; set; } = string.Empty;
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public long WoOperationId { get; set; }
    public int StepSeq { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public decimal SetupMinutes { get; set; }
    public decimal RunMinutes { get; set; }
    public decimal PlanQty { get; set; }
    public decimal DispatchedQty { get; set; }
    public decimal RemainingDispatchQty { get; set; }
    public string OpStatus { get; set; } = string.Empty;
}

public sealed class DispatchItemInput
{
    public long? WoOperationId { get; set; }
    public long? WorkOrderId { get; set; }
    public int? StepSeq { get; set; }
    public long? WorkCenterId { get; set; }
    public long? AssigneeUserId { get; set; }
    public DateTime? ScheduledDate { get; set; }
    public long? ShiftId { get; set; }
    public int? Priority { get; set; }
    public decimal? PlanQty { get; set; }
    public string? Remark { get; set; }
}

public sealed class BatchDispatchRequest
{
    public List<DispatchItemInput> Items { get; set; } = [];
    public long? DefaultWorkCenterId { get; set; }
    public long? DefaultAssigneeUserId { get; set; }
    public DateTime? DefaultScheduledDate { get; set; }
    public long? DefaultShiftId { get; set; }
}

public sealed class UpdateDispatchRequest
{
    public long? WorkCenterId { get; set; }
    public long? AssigneeUserId { get; set; }
    public DateTime? ScheduledDate { get; set; }
    public long? ShiftId { get; set; }
    public int? Priority { get; set; }
    public decimal? PlanQty { get; set; }
    public string? Remark { get; set; }
}

public sealed class MesDispatchDto
{
    public long Id { get; set; }
    public string DispatchNo { get; set; } = string.Empty;
    public long WorkOrderId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long WoOperationId { get; set; }
    public int StepSeq { get; set; }
    public string OperationName { get; set; } = string.Empty;
    public long WorkCenterId { get; set; }
    public string WorkCenterCode { get; set; } = string.Empty;
    public string WorkCenterName { get; set; } = string.Empty;
    public decimal DailyCapacityHours { get; set; }
    public long? AssigneeUserId { get; set; }
    public string? AssigneeUserName { get; set; }
    public DateTime ScheduledDate { get; set; }
    public long? ShiftId { get; set; }
    public string? ShiftName { get; set; }
    public int Priority { get; set; }
    public decimal PlanQty { get; set; }
    public decimal EstimatedHours { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool OverCapacityWarning { get; set; }
    public string? CapacityWarningMessage { get; set; }
    public bool EquipmentDownWarning { get; set; }
    public string? EquipmentDownWarningMessage { get; set; }
    public decimal OpGoodQty { get; set; }
    public decimal OpNgQty { get; set; }
    public decimal OpScrapQty { get; set; }
    public string OpStatus { get; set; } = string.Empty;
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class WorkCenterCapacityWarningDto
{
    public long WorkCenterId { get; set; }
    public string WorkCenterCode { get; set; } = string.Empty;
    public string WorkCenterName { get; set; } = string.Empty;
    public DateTime ScheduledDate { get; set; }
    public decimal DailyCapacityHours { get; set; }
    public decimal TotalScheduledHours { get; set; }
    public decimal ExceededHours { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class EquipmentDownWarningDto
{
    public long WorkCenterId { get; set; }
    public string WorkCenterCode { get; set; } = string.Empty;
    public string WorkCenterName { get; set; } = string.Empty;
    public long EquipmentId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string EquipmentStatus { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class BatchDispatchResultDto
{
    public IReadOnlyList<MesDispatchDto> Dispatches { get; set; } = [];
    public bool HasCapacityWarning { get; set; }
    public IReadOnlyList<WorkCenterCapacityWarningDto> CapacityWarnings { get; set; } = [];
    public bool EquipmentDownWarning { get; set; }
    public IReadOnlyList<EquipmentDownWarningDto> EquipmentDownWarnings { get; set; } = [];
}

public sealed class MesOperatorOptionDto
{
    public long Id { get; set; }
    public string Account { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

// ==================== B5-02 报工与冲回 DTOs ====================

public sealed class MesReportQuery : PageQuery
{
    public string? Keyword { get; set; }
    public long? WorkOrderId { get; set; }
    public long? WoOperationId { get; set; }
    public long? WorkCenterId { get; set; }
    public long? OperatorId { get; set; }
    public string? ActionType { get; set; }
    public bool? IsReversed { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
}

public sealed class StartOperationRequest
{
    public long? WorkOrderId { get; set; }
    public string? WoNo { get; set; }
    public long? WoOperationId { get; set; }
    public int? StepSeq { get; set; }
    public long? DispatchId { get; set; }
    public long? WorkCenterId { get; set; }
    public long? OperatorId { get; set; }
    public decimal? StartQty { get; set; }
    public bool AllowParallel { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Remark { get; set; }
}

public sealed class CompleteReportRequest
{
    public long? WorkOrderId { get; set; }
    public string? WoNo { get; set; }
    public long? WoOperationId { get; set; }
    public int? StepSeq { get; set; }
    public long? DispatchId { get; set; }
    public long? WorkCenterId { get; set; }
    public long? OperatorId { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal WorkMinutes { get; set; }
    public string? BarcodeCode { get; set; }
    public string? DefectReason { get; set; }
    public bool AllowParallel { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Remark { get; set; }
}

public sealed class ReverseReportRequest
{
    public string? Reason { get; set; }
}

public sealed class MesReportDto
{
    public long Id { get; set; }
    public string ReportNo { get; set; } = string.Empty;
    public long WorkOrderId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long WoOperationId { get; set; }
    public int StepSeq { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public long? DispatchId { get; set; }
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public long OperatorId { get; set; }
    public string OperatorName { get; set; } = string.Empty;
    public string ActionType { get; set; } = string.Empty;
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal WorkMinutes { get; set; }
    public string? BarcodeCode { get; set; }
    public string? DefectReason { get; set; }
    public bool IsReversed { get; set; }
    public long? ReversalOfId { get; set; }
    public DateTime OccurredAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
}

// ==================== B5-03 PDA 工位作业 DTOs ====================

public sealed class PdaMesDefectOptionDto
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Level { get; set; } = string.Empty;
}

public sealed class PdaMesOperationTaskDto
{
    public long WoOperationId { get; set; }
    public int StepSeq { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public bool NeedReport { get; set; }
    public bool NeedQc { get; set; }
    public string QcCheckpointType { get; set; } = "none";
    public int? PredecessorStepSeq { get; set; }
    public decimal PlanQty { get; set; }
    public decimal InQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal RemainingQty { get; set; }
    public string Status { get; set; } = string.Empty;
    public long? ActiveDispatchId { get; set; }
    public string? ActiveDispatchNo { get; set; }
    public long? AssigneeUserId { get; set; }
    public string? AssigneeUserName { get; set; }
}

public sealed class PdaMesWorkOrderSummaryDto
{
    public long Id { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public string UomName { get; set; } = string.Empty;
    public decimal PlanQty { get; set; }
    public decimal CompletedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public string Status { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterName { get; set; }
}

public sealed class PdaMesMatchedBarcodeDto
{
    public string Code { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public long? MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
}

public sealed class PdaMesScanWorkOrderDto
{
    public string MatchedBy { get; set; } = string.Empty;
    public string ScannedCode { get; set; } = string.Empty;
    public PdaMesWorkOrderSummaryDto WorkOrder { get; set; } = new();
    public long? SelectedOperationId { get; set; }
    public long? SelectedDispatchId { get; set; }
    public IReadOnlyList<PdaMesOperationTaskDto> Operations { get; set; } = [];
    public PdaMesMatchedBarcodeDto? MatchedBarcode { get; set; }
}

// ==================== B5-04 生产看板与异常 DTOs ====================

public sealed class MesBoardOverviewQuery
{
    public DateTime? Date { get; set; }
    public long? WorkCenterId { get; set; }
    public long? WorkOrderId { get; set; }
    public string? Status { get; set; }
}

public sealed class MesBoardSummaryDto
{
    public DateTime StatDate { get; set; }
    public int TotalWorkOrders { get; set; }
    public int ReleasedWorkOrders { get; set; }
    public int InProgressWorkOrders { get; set; }
    public int CompletedWorkOrders { get; set; }
    public int PausedWorkOrders { get; set; }
    public decimal TotalPlanQty { get; set; }
    public decimal TotalCompletedQty { get; set; }
    public decimal TotalGoodQty { get; set; }
    public decimal TotalNgQty { get; set; }
    public decimal TotalScrapQty { get; set; }
    public decimal OverallAchievementRate { get; set; }
    public decimal TotalWipQty { get; set; }
    public int OpenExceptionCount { get; set; }
}

public sealed class MesBoardOperationProgressDto
{
    public long WoOperationId { get; set; }
    public int StepSeq { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterName { get; set; }
    public int? PredecessorStepSeq { get; set; }
    public decimal PlanQty { get; set; }
    public decimal InQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal WipQty { get; set; }
    public string Status { get; set; } = string.Empty;
}

public sealed class MesBoardWorkOrderProgressDto
{
    public long WorkOrderId { get; set; }
    public string WoNo { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterName { get; set; }
    public int Priority { get; set; }
    public string Status { get; set; } = string.Empty;
    public decimal PlanQty { get; set; }
    public decimal CompletedQty { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal AchievementRate { get; set; }
    public decimal WipQty { get; set; }
    public DateTime? PlanStartDate { get; set; }
    public DateTime? PlanEndDate { get; set; }
    public IReadOnlyList<MesBoardOperationProgressDto> Operations { get; set; } = [];
}

public sealed class MesBoardWorkCenterLoadDto
{
    public long WorkCenterId { get; set; }
    public string WorkCenterCode { get; set; } = string.Empty;
    public string WorkCenterName { get; set; } = string.Empty;
    public string CenterType { get; set; } = string.Empty;
    public decimal DailyCapacityHours { get; set; }
    public decimal DispatchedHours { get; set; }
    public decimal RemainingCapacityHours { get; set; }
    public decimal LoadRate { get; set; }
    public bool IsOverloaded { get; set; }
    public int ActiveDispatchCount { get; set; }
    public decimal TodayGoodQty { get; set; }
    public decimal TodayNgQty { get; set; }
    public decimal TodayScrapQty { get; set; }
    public decimal TodayWorkMinutes { get; set; }
}

public sealed class MesBoardTodayReportStatsDto
{
    public DateTime StatDate { get; set; }
    public int StartCount { get; set; }
    public int CompleteCount { get; set; }
    public int ActiveCompleteCount { get; set; }
    public int ReverseCount { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal WorkMinutes { get; set; }
    public decimal YieldRate { get; set; }
}

public sealed class MesBoardExceptionItemDto
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string Status { get; set; } = string.Empty;
    public long? SourceId { get; set; }
    public long AssigneeId { get; set; }
    public long ReporterId { get; set; }
    public DateTime? DueAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class MesBoardOverviewDto
{
    public MesBoardSummaryDto Summary { get; set; } = new();
    public MesBoardTodayReportStatsDto TodayReports { get; set; } = new();
    public IReadOnlyList<MesBoardWorkOrderProgressDto> WorkOrders { get; set; } = [];
    public IReadOnlyList<MesBoardWorkCenterLoadDto> WorkCenterLoads { get; set; } = [];
    public IReadOnlyList<MesBoardExceptionItemDto> RecentExceptions { get; set; } = [];
}

public sealed class ReportMesExceptionRequest
{
    public long? WorkOrderId { get; set; }
    public string? WoNo { get; set; }
    public long? WoOperationId { get; set; }
    public int? StepSeq { get; set; }
    public long? WorkCenterId { get; set; }
    public string? ExceptionType { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string? AssigneeType { get; set; }
    public long? AssigneeId { get; set; }
    public DateTime? DueAt { get; set; }
    public bool RequireReporterConfirm { get; set; } = true;
}
