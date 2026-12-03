using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Equipment.Services;

// ==================== B9-01 设备台账与停机日志 DTOs ====================

public sealed class EquipmentQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? Category { get; set; }
    public string? Status { get; set; }
    public long? WorkCenterId { get; set; }
}

public sealed class SaveEquipmentRequest
{
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string? Model { get; set; }
    public string? SerialNo { get; set; }
    public long? WorkCenterId { get; set; }
    public string? Status { get; set; }
    public DateTime? PurchaseDate { get; set; }
    public DateTime? WarrantyUntil { get; set; }
    public string? Remark { get; set; }
}

public sealed class BindEquipmentWorkCenterRequest
{
    public long? WorkCenterId { get; set; }
}

public sealed class ChangeEquipmentStatusRequest
{
    public string Status { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public string? ReasonName { get; set; }
    public DateTime? StartAt { get; set; }
    public DateTime? EndAt { get; set; }
    public string? Remark { get; set; }
}

public sealed class DowntimeLogQuery : PageQuery
{
    public long? EquipmentId { get; set; }
    public long? WorkCenterId { get; set; }
    public string? ReasonCode { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public bool OnlyOpen { get; set; }
}

public sealed class CreateDowntimeLogRequest
{
    public long EquipmentId { get; set; }
    public string ReasonCode { get; set; } = "breakdown";
    public string? ReasonName { get; set; }
    public DateTime StartAt { get; set; }
    public DateTime? EndAt { get; set; }
    public string? Remark { get; set; }
}

public sealed class MesEquipmentDto
{
    public long Id { get; set; }
    public long OrgId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string? Model { get; set; }
    public string? SerialNo { get; set; }
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime? PurchaseDate { get; set; }
    public DateTime? WarrantyUntil { get; set; }
    public string? Remark { get; set; }
    public long? ActiveDowntimeId { get; set; }
    public DateTime? ActiveDowntimeStartAt { get; set; }
    public string? ActiveDowntimeReasonName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class EquipmentOptionDto
{
    public long Id { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterName { get; set; }
    public string Status { get; set; } = string.Empty;
}

public sealed class MesDowntimeLogDto
{
    public long Id { get; set; }
    public long EquipmentId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public string ReasonCode { get; set; } = string.Empty;
    public string ReasonName { get; set; } = string.Empty;
    public DateTime StartAt { get; set; }
    public DateTime? EndAt { get; set; }
    public decimal DurationMinutes { get; set; }
    public long? AndonCallId { get; set; }
    public long? OperatorId { get; set; }
    public string? OperatorName { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
}

// ==================== B9-02 点检与保养计划/记录 DTOs ====================

public sealed class MaintenancePlanQuery : PageQuery
{
    public string? Keyword { get; set; }
    public long? EquipmentId { get; set; }
    public string? PlanType { get; set; }
    public bool? Enabled { get; set; }
}

public sealed class SaveMaintenancePlanRequest
{
    public string? PlanCode { get; set; }
    public string PlanName { get; set; } = string.Empty;
    public long EquipmentId { get; set; }
    public string PlanType { get; set; } = "inspect";
    public int CycleDays { get; set; } = 7;
    public string? ChecklistJson { get; set; }
    public DateTime? NextDueDate { get; set; }
    public long? AssigneeUserId { get; set; }
    public bool Enabled { get; set; } = true;
    public string? Remark { get; set; }
}

public sealed class MaintenanceRecordQuery : PageQuery
{
    public long? PlanId { get; set; }
    public long? EquipmentId { get; set; }
    public string? PlanType { get; set; }
    public string? Status { get; set; }
    public string? Result { get; set; }
}

public sealed class GenerateDueMaintenanceRequest
{
    public DateTime? AsOfDate { get; set; }
}

public sealed class CompleteMaintenanceRecordRequest
{
    public string Result { get; set; } = "normal";
    public string? ChecklistResultJson { get; set; }
    public string? Remark { get; set; }
    public bool TriggerEquipmentDown { get; set; }
    public string? TargetEquipmentStatus { get; set; }
}

public sealed class MesMaintenancePlanDto
{
    public long Id { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public long EquipmentId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string PlanType { get; set; } = string.Empty;
    public int CycleDays { get; set; }
    public string? ChecklistJson { get; set; }
    public DateTime NextDueDate { get; set; }
    public DateTime? LastExecutedAt { get; set; }
    public long? AssigneeUserId { get; set; }
    public string? AssigneeUserName { get; set; }
    public bool Enabled { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class MesMaintenanceRecordDto
{
    public long Id { get; set; }
    public long PlanId { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public long EquipmentId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string PlanType { get; set; } = string.Empty;
    public long? TaskId { get; set; }
    public DateTime DueDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Result { get; set; }
    public string? ChecklistResultJson { get; set; }
    public long? ExecutedBy { get; set; }
    public string? ExecutedByName { get; set; }
    public DateTime? ExecutedAt { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class GenerateDueMaintenanceResultDto
{
    public DateTime AsOfDate { get; set; }
    public int GeneratedCount { get; set; }
    public int SkippedCount { get; set; }
    public IReadOnlyList<MesMaintenanceRecordDto> Records { get; set; } = [];
}

// ==================== B9-03 安灯呼叫与 PDA 一键呼叫 DTOs ====================

public sealed class AndonCallQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? CallType { get; set; }
    public string? Status { get; set; }
    public long? WorkCenterId { get; set; }
    public long? EquipmentId { get; set; }
    public bool OnlyActive { get; set; }
}

public sealed class CreateAndonCallRequest
{
    public string CallType { get; set; } = "equipment";
    public long WorkCenterId { get; set; }
    public long? EquipmentId { get; set; }
    public long? WorkOrderId { get; set; }
    public string? Description { get; set; }
    public int? EscalationTimeoutMinutes { get; set; }
    public List<long>? EscalationUserIds { get; set; }
    public string? EscalationChainJson { get; set; }
    public bool? MarkEquipmentDown { get; set; }
}

public sealed class AndonActionRequest
{
    public string? Note { get; set; }
    public DateTime? OccurredAt { get; set; }
    public bool ResumeEquipment { get; set; }
}

public sealed class ScanAndonEscalationsRequest
{
    public DateTime? AsOfTime { get; set; }
}

public sealed class AndonStatsQuery
{
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public long? WorkCenterId { get; set; }
    public string? CallType { get; set; }
}

public sealed class MesAndonCallDto
{
    public long Id { get; set; }
    public string CallNo { get; set; } = string.Empty;
    public string CallType { get; set; } = string.Empty;
    public string CallTypeName { get; set; } = string.Empty;
    public long WorkCenterId { get; set; }
    public string WorkCenterCode { get; set; } = string.Empty;
    public string WorkCenterName { get; set; } = string.Empty;
    public long? EquipmentId { get; set; }
    public string? EquipmentCode { get; set; }
    public string? EquipmentName { get; set; }
    public long? WorkOrderId { get; set; }
    public string? WoNo { get; set; }
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public int CurrentLevel { get; set; }
    public int EscalationTimeoutMinutes { get; set; }
    public string? EscalationChainJson { get; set; }
    public IReadOnlyList<long> EscalationUserIds { get; set; } = [];
    public long? TaskId { get; set; }
    public long ReportedBy { get; set; }
    public string ReportedByName { get; set; } = string.Empty;
    public DateTime ReportedAt { get; set; }
    public long? AcknowledgedBy { get; set; }
    public string? AcknowledgedByName { get; set; }
    public DateTime? AcknowledgedAt { get; set; }
    public long? ResolvedBy { get; set; }
    public string? ResolvedByName { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public long? ClosedBy { get; set; }
    public string? ClosedByName { get; set; }
    public DateTime? ClosedAt { get; set; }
    public int? ResponseSeconds { get; set; }
    public int? ResolveSeconds { get; set; }
    public DateTime? LastEscalatedAt { get; set; }
}

public sealed class ScanAndonEscalationsResultDto
{
    public DateTime AsOfTime { get; set; }
    public int ScannedCount { get; set; }
    public int EscalatedCount { get; set; }
    public IReadOnlyList<MesAndonCallDto> EscalatedCalls { get; set; } = [];
}

public sealed class AndonTypeStatDto
{
    public string CallType { get; set; } = string.Empty;
    public string CallTypeName { get; set; } = string.Empty;
    public int Count { get; set; }
    public int ActiveCount { get; set; }
    public int ResolvedOrClosedCount { get; set; }
    public decimal AvgResponseSeconds { get; set; }
    public decimal AvgResolveSeconds { get; set; }
}

public sealed class AndonStatsDto
{
    public int TotalCalls { get; set; }
    public int OpenCalls { get; set; }
    public int AcknowledgedCalls { get; set; }
    public int EscalatedCalls { get; set; }
    public int ResolvedCalls { get; set; }
    public int ClosedCalls { get; set; }
    public decimal AvgResponseSeconds { get; set; }
    public decimal AvgResolveSeconds { get; set; }
    public IReadOnlyList<AndonTypeStatDto> ByType { get; set; } = [];
}

public sealed class PdaAndonWorkCenterOptionDto
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? EquipmentId { get; set; }
}

public sealed class PdaAndonOptionsDto
{
    public IReadOnlyList<PdaAndonWorkCenterOptionDto> WorkCenters { get; set; } = [];
    public IReadOnlyList<EquipmentOptionDto> Equipments { get; set; } = [];
    public IReadOnlyList<MesAndonCallDto> ActiveCalls { get; set; } = [];
}

// ==================== B9-04 简版设备 OEE DTOs ====================

public sealed class MesOeeQuery
{
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public long? EquipmentId { get; set; }
    public long? WorkCenterId { get; set; }
}

public sealed class OeeDowntimeReasonDto
{
    public string ReasonCode { get; set; } = string.Empty;
    public string ReasonName { get; set; } = string.Empty;
    public decimal Minutes { get; set; }
    public int Count { get; set; }
    public decimal Ratio { get; set; }
}

public sealed class EquipmentOeeItemDto
{
    public long EquipmentId { get; set; }
    public string EquipmentCode { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public decimal PlannedMinutes { get; set; }
    public decimal DowntimeMinutes { get; set; }
    public decimal OperatingMinutes { get; set; }
    public decimal ReportedWorkMinutes { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal TotalOutputQty { get; set; }
    public decimal Availability { get; set; }
    public decimal PerformanceRate { get; set; }
    public decimal QualityRate { get; set; }
    public decimal Oee { get; set; }
    public decimal AvailabilityPct { get; set; }
    public decimal PerformanceRatePct { get; set; }
    public decimal QualityRatePct { get; set; }
    public decimal OeePct { get; set; }
    public IReadOnlyList<OeeDowntimeReasonDto> DowntimeByReason { get; set; } = [];
}

public sealed class MesOeeOverviewDto
{
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public int EquipmentCount { get; set; }
    public decimal PlannedMinutes { get; set; }
    public decimal DowntimeMinutes { get; set; }
    public decimal OperatingMinutes { get; set; }
    public decimal ReportedWorkMinutes { get; set; }
    public decimal GoodQty { get; set; }
    public decimal NgQty { get; set; }
    public decimal ScrapQty { get; set; }
    public decimal TotalOutputQty { get; set; }
    public decimal Availability { get; set; }
    public decimal PerformanceRate { get; set; }
    public decimal QualityRate { get; set; }
    public decimal Oee { get; set; }
    public decimal AvailabilityPct { get; set; }
    public decimal PerformanceRatePct { get; set; }
    public decimal QualityRatePct { get; set; }
    public decimal OeePct { get; set; }
    public IReadOnlyList<OeeDowntimeReasonDto> DowntimeByReason { get; set; } = [];
    public IReadOnlyList<EquipmentOeeItemDto> Items { get; set; } = [];
}
