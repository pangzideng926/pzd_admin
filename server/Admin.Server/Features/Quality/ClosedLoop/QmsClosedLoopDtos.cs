using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.ClosedLoop;

// ==================== B8-01 质量异常单 NC DTO ====================

public sealed class NcPageQuery : PageQuery
{
    public string? SourceStage { get; set; }
    public string? Severity { get; set; }
    public string? Status { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Keyword { get; set; }
}

public sealed class CreateNcRequest
{
    public string? NcNo { get; set; }
    public string SourceStage { get; set; } = "IQC";
    public string? SourceDocPage { get; set; }
    public long? SourceDocId { get; set; }
    public string? SourceDocNo { get; set; }
    public string Severity { get; set; } = "major";
    public long MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public string? LotNo { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public decimal DefectQty { get; set; }
    public string? DefectCode { get; set; }
    public string? DefectName { get; set; }
    public string? Description { get; set; }
    public long? FreezeLockId { get; set; }
    public long? ReviewId { get; set; }
    public long? OwnerUserId { get; set; }
    public DateTime? DueDate { get; set; }
    /// <summary>是否同步创建库存质量冻结（<c>inv_lock</c>）并关联 <c>FreezeLockId</c>。</summary>
    public bool CreateInventoryFreeze { get; set; }
}

public sealed class CreateNcFromSourceRequest
{
    /// <summary>来源类型：pur_iqc / qm_nonconforming_review / inv_lock。</summary>
    public string? SourceDocPage { get; set; }
    public long? SourceDocId { get; set; }
    public long? SourceLineId { get; set; }
    public long? ReviewId { get; set; }
    public long? FreezeLockId { get; set; }
    public string? SourceStage { get; set; }
    public string? Severity { get; set; }
    public string? DefectCode { get; set; }
    public string? DefectName { get; set; }
    public string? Description { get; set; }
    public long? OwnerUserId { get; set; }
    public DateTime? DueDate { get; set; }
    public bool CreateInventoryFreeze { get; set; }
}

public sealed class UpdateNcRequest
{
    public string Severity { get; set; } = "major";
    public string? LotNo { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public decimal DefectQty { get; set; }
    public string? DefectCode { get; set; }
    public string? DefectName { get; set; }
    public string? Description { get; set; }
    public long? OwnerUserId { get; set; }
    public DateTime? DueDate { get; set; }
}

public sealed class DisposeNcRequest
{
    /// <summary>处置方式：return / concession / scrap / rework / sort。</summary>
    public string Disposition { get; set; } = string.Empty;
    public string? Reason { get; set; }
}

public sealed class CloseNcRequest
{
    public string? Remark { get; set; }
}

public sealed class EscalateNcToCapaRequest
{
    public string? Title { get; set; }
    public string? ProblemDesc { get; set; }
    public string? ContainmentAction { get; set; }
    public long? OwnerUserId { get; set; }
    public DateTime? DueDate { get; set; }
}

public sealed class NcDto
{
    public long Id { get; set; }
    public string NcNo { get; set; } = string.Empty;
    public string SourceStage { get; set; } = string.Empty;
    public string? SourceDocPage { get; set; }
    public long? SourceDocId { get; set; }
    public string? SourceDocNo { get; set; }
    public string Severity { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public long? PartnerId { get; set; }
    public string? PartnerName { get; set; }
    public string? LotNo { get; set; }
    public long? WarehouseId { get; set; }
    public string? WarehouseName { get; set; }
    public long? LocationId { get; set; }
    public string? LocationName { get; set; }
    public decimal DefectQty { get; set; }
    public string? DefectCode { get; set; }
    public string? DefectName { get; set; }
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Disposition { get; set; }
    public string? DispositionReason { get; set; }
    public long? FreezeLockId { get; set; }
    public string? FreezeLockStatus { get; set; }
    public long? ReviewId { get; set; }
    public string? ReviewNo { get; set; }
    public long? CapaId { get; set; }
    public string? CapaNo { get; set; }
    public long? OwnerUserId { get; set; }
    public string? OwnerUserName { get; set; }
    public DateTime? DueDate { get; set; }
    public long? ClosedBy { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

// ==================== B8-02 CAPA / 8D DTO ====================

public sealed class QmsAttachmentItem
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public long? FileId { get; set; }
    public string? ContentType { get; set; }
    public long? Size { get; set; }
}

public sealed class CapaPageQuery : PageQuery
{
    public string? Status { get; set; }
    public long? NcId { get; set; }
    public long? OwnerUserId { get; set; }
    public bool? Escalated { get; set; }
    public bool? OverdueOnly { get; set; }
    public string? Keyword { get; set; }
}

public sealed class CreateCapaActionRequest
{
    public string ActionType { get; set; } = "corrective";
    public string Description { get; set; } = string.Empty;
    public long? AssigneeUserId { get; set; }
    public DateTime? DueDate { get; set; }
    public List<QmsAttachmentItem>? EvidenceAttachments { get; set; }
}

public sealed class CreateCapaRequest
{
    public string? CapaNo { get; set; }
    public long? NcId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ProblemDesc { get; set; }
    public string? ContainmentAction { get; set; }
    public string? RootCause { get; set; }
    public string? CorrectivePlan { get; set; }
    public string? PreventivePlan { get; set; }
    public string? VerificationResult { get; set; }
    public List<QmsAttachmentItem>? Attachments { get; set; }
    public long? OwnerUserId { get; set; }
    public DateTime? DueDate { get; set; }
    public List<CreateCapaActionRequest>? Actions { get; set; }
}

public sealed class UpdateCapaRequest
{
    public string? Title { get; set; }
    public string? ProblemDesc { get; set; }
    public string? ContainmentAction { get; set; }
    public string? RootCause { get; set; }
    public string? CorrectivePlan { get; set; }
    public string? PreventivePlan { get; set; }
    public string? VerificationResult { get; set; }
    public List<QmsAttachmentItem>? Attachments { get; set; }
    public long? OwnerUserId { get; set; }
    public DateTime? DueDate { get; set; }
}

public sealed class AdvanceCapaStageRequest
{
    public string? ProblemDesc { get; set; }
    public string? ContainmentAction { get; set; }
    public string? RootCause { get; set; }
    public string? CorrectivePlan { get; set; }
    public string? PreventivePlan { get; set; }
    public string? VerificationResult { get; set; }
    public List<QmsAttachmentItem>? Attachments { get; set; }
}

public sealed class CompleteCapaActionRequest
{
    public List<QmsAttachmentItem>? EvidenceAttachments { get; set; }
    public string? Note { get; set; }
}

public sealed class ScanCapaOverdueRequest
{
    public DateTime? UtcNow { get; set; }
}

public sealed class CapaActionDto
{
    public long Id { get; set; }
    public long CapaId { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long? AssigneeUserId { get; set; }
    public string? AssigneeUserName { get; set; }
    public DateTime? DueDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public List<QmsAttachmentItem> EvidenceAttachments { get; set; } = [];
    public long? TaskId { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class CapaDto
{
    public long Id { get; set; }
    public string CapaNo { get; set; } = string.Empty;
    public long? NcId { get; set; }
    public string? NcNo { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ProblemDesc { get; set; }
    public string? ContainmentAction { get; set; }
    public string? RootCause { get; set; }
    public string? CorrectivePlan { get; set; }
    public string? PreventivePlan { get; set; }
    public string? VerificationResult { get; set; }
    public List<QmsAttachmentItem> Attachments { get; set; } = [];
    public string Status { get; set; } = string.Empty;
    public long? OwnerUserId { get; set; }
    public string? OwnerUserName { get; set; }
    public DateTime? DueDate { get; set; }
    public bool Escalated { get; set; }
    public long? TaskId { get; set; }
    public long? VerifiedBy { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public long? ClosedBy { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<CapaActionDto> Actions { get; set; } = [];
}

public sealed class CapaOverdueScanResult
{
    public DateTime ScannedAt { get; set; }
    public int EscalatedCapaCount { get; set; }
    public int EscalatedActionCount { get; set; }
    public int CreatedWarningTaskCount { get; set; }
    public List<long> EscalatedCapaIds { get; set; } = [];
    public List<long> EscalatedActionIds { get; set; } = [];
}

// ==================== B8-03 供应商质量绩效与预警 DTO ====================

public sealed class SupplierQualityQuery : PageQuery
{
    public string? Period { get; set; }
    public long? PartnerId { get; set; }
    public string? Grade { get; set; }
    public bool? WarningOnly { get; set; }
    public bool? SuspendedOnly { get; set; }
    public string? Keyword { get; set; }
}

public sealed class CalculateSupplierQualityRequest
{
    public string? Period { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public long? PartnerId { get; set; }
}

public sealed class ToggleSupplierSuspensionRequest
{
    public bool Suspended { get; set; }
    public string? Reason { get; set; }
}

public sealed class SupplierQualityDto
{
    public long Id { get; set; }
    public long PartnerId { get; set; }
    public string? PartnerCode { get; set; }
    public string? PartnerName { get; set; }
    public string Period { get; set; } = string.Empty;
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public int TotalLots { get; set; }
    public int PassedLots { get; set; }
    public int RejectedLots { get; set; }
    public decimal TotalInspectQty { get; set; }
    public decimal QualifiedQty { get; set; }
    public decimal UnqualifiedQty { get; set; }
    public decimal LotPassRate { get; set; }
    public decimal LotRejectRate { get; set; }
    public int NcCount { get; set; }
    public int CriticalNcCount { get; set; }
    public decimal Score { get; set; }
    public string Grade { get; set; } = string.Empty;
    public bool WarningFlag { get; set; }
    public bool QualificationSuspended { get; set; }
    public string? SuspendReason { get; set; }
    public DateTime CalculatedAt { get; set; }
}

public sealed class SupplierSuspensionStatusDto
{
    public long PartnerId { get; set; }
    public bool QualificationSuspended { get; set; }
    public string? SuspendReason { get; set; }
    public string? LatestPeriod { get; set; }
    public string? LatestGrade { get; set; }
    public decimal? LatestScore { get; set; }
}

// ==================== B8-04 质量报表 DTO ====================

public sealed class QualityReportQuery
{
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Stage { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    /// <summary>趋势粒度：day / week / month。</summary>
    public string Granularity { get; set; } = "day";
}

public sealed class QualityStageSummaryItem
{
    public string Stage { get; set; } = string.Empty;
    public int InspectionLots { get; set; }
    public int PassedLots { get; set; }
    public int FailedLots { get; set; }
    public decimal LotPassRate { get; set; }
    public decimal InspectQty { get; set; }
    public decimal QualifiedQty { get; set; }
    public decimal UnqualifiedQty { get; set; }
    public decimal QtyPassRate { get; set; }
    public int NcCount { get; set; }
    public decimal NcDefectQty { get; set; }
    public int OpenNcCount { get; set; }
    public int ClosedNcCount { get; set; }
}

public sealed class QualityReportSummaryDto
{
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public int TotalInspectionLots { get; set; }
    public int TotalPassedLots { get; set; }
    public int TotalFailedLots { get; set; }
    public decimal OverallLotPassRate { get; set; }
    public decimal TotalInspectQty { get; set; }
    public decimal TotalQualifiedQty { get; set; }
    public decimal TotalUnqualifiedQty { get; set; }
    public decimal OverallQtyPassRate { get; set; }
    public int TotalNcCount { get; set; }
    public decimal TotalNcDefectQty { get; set; }
    public int OpenNcCount { get; set; }
    public int ClosedNcCount { get; set; }
    public List<QualityStageSummaryItem> Stages { get; set; } = [];
}

public sealed class QualityParetoItemDto
{
    public string DefectCode { get; set; } = string.Empty;
    public string DefectName { get; set; } = string.Empty;
    public int NcCount { get; set; }
    public decimal DefectQty { get; set; }
    public decimal SharePercent { get; set; }
    public decimal CumulativeQty { get; set; }
    public decimal CumulativePercent { get; set; }
}

public sealed class QualityParetoDto
{
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string? Stage { get; set; }
    public int TotalNcCount { get; set; }
    public decimal TotalDefectQty { get; set; }
    public List<QualityParetoItemDto> Items { get; set; } = [];
}

public sealed class QualityTrendPointDto
{
    public string PeriodKey { get; set; } = string.Empty;
    public int InspectionLots { get; set; }
    public int PassedLots { get; set; }
    public int FailedLots { get; set; }
    public decimal LotPassRate { get; set; }
    public decimal InspectQty { get; set; }
    public decimal QualifiedQty { get; set; }
    public decimal UnqualifiedQty { get; set; }
    public int NcCount { get; set; }
    public decimal NcDefectQty { get; set; }
}

public sealed class QualityTrendDto
{
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public string Granularity { get; set; } = "day";
    public string? Stage { get; set; }
    public List<QualityTrendPointDto> Points { get; set; } = [];
}
