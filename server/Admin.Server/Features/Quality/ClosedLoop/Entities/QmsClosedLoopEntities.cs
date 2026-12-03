using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop.Entities;

/// <summary>
/// 质量异常单（NC）实体（<c>qm_nc</c>，S8 B8-01）。
/// </summary>
[SugarTable("qm_nc")]
public class QmNonconformance : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "nc_no", Length = 64)]
    public string NcNo { get; set; } = string.Empty;

    /// <summary>来源阶段：IQC / IPQC / FQC / OQC / CustomerComplaint。</summary>
    [SugarColumn(ColumnName = "source_stage", Length = 32)]
    public string SourceStage { get; set; } = QmsNcSourceStages.Iqc;

    [SugarColumn(ColumnName = "source_doc_page", Length = 64, IsNullable = true)]
    public string? SourceDocPage { get; set; }

    [SugarColumn(ColumnName = "source_doc_id", IsNullable = true)]
    public long? SourceDocId { get; set; }

    [SugarColumn(ColumnName = "source_doc_no", Length = 64, IsNullable = true)]
    public string? SourceDocNo { get; set; }

    /// <summary>严重等级：critical / major / minor。</summary>
    [SugarColumn(ColumnName = "severity", Length = 16)]
    public string Severity { get; set; } = QmsNcSeverities.Major;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    [SugarColumn(ColumnName = "defect_qty", Length = 18, DecimalDigits = 6)]
    public decimal DefectQty { get; set; }

    [SugarColumn(ColumnName = "defect_code", Length = 64, IsNullable = true)]
    public string? DefectCode { get; set; }

    [SugarColumn(ColumnName = "defect_name", Length = 120, IsNullable = true)]
    public string? DefectName { get; set; }

    [SugarColumn(ColumnName = "description", Length = 1000, IsNullable = true)]
    public string? Description { get; set; }

    /// <summary>状态：Open / UnderReview / Disposed / Closed。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = QmsNcStatuses.Open;

    /// <summary>处置方式：return / concession / scrap / rework / sort。</summary>
    [SugarColumn(ColumnName = "disposition", Length = 32, IsNullable = true)]
    public string? Disposition { get; set; }

    [SugarColumn(ColumnName = "disposition_reason", Length = 500, IsNullable = true)]
    public string? DispositionReason { get; set; }

    /// <summary>可选关联库存质量冻结记录（<c>inv_lock.id</c>）。</summary>
    [SugarColumn(ColumnName = "freeze_lock_id", IsNullable = true)]
    public long? FreezeLockId { get; set; }

    /// <summary>可选关联现有不合格品评审记录（<c>qm_nonconforming_review.id</c>）。</summary>
    [SugarColumn(ColumnName = "review_id", IsNullable = true)]
    public long? ReviewId { get; set; }

    /// <summary>可选升级生成的 CAPA 单 ID（<c>qm_capa.id</c>）。</summary>
    [SugarColumn(ColumnName = "capa_id", IsNullable = true)]
    public long? CapaId { get; set; }

    [SugarColumn(ColumnName = "owner_user_id", IsNullable = true)]
    public long? OwnerUserId { get; set; }

    [SugarColumn(ColumnName = "due_date", IsNullable = true)]
    public DateTime? DueDate { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }
}

/// <summary>
/// CAPA / 8D 纠正与预防措施主表（<c>qm_capa</c>，S8 B8-02）。
/// </summary>
[SugarTable("qm_capa")]
public class QmCapa : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "capa_no", Length = 64)]
    public string CapaNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "nc_id", IsNullable = true)]
    public long? NcId { get; set; }

    [SugarColumn(ColumnName = "title", Length = 200)]
    public string Title { get; set; } = string.Empty;

    /// <summary>D2 问题描述。</summary>
    [SugarColumn(ColumnName = "problem_desc", ColumnDataType = "text", IsNullable = true)]
    public string? ProblemDesc { get; set; }

    /// <summary>D3 围堵措施。</summary>
    [SugarColumn(ColumnName = "containment_action", ColumnDataType = "text", IsNullable = true)]
    public string? ContainmentAction { get; set; }

    /// <summary>D4 根本原因分析。</summary>
    [SugarColumn(ColumnName = "root_cause", ColumnDataType = "text", IsNullable = true)]
    public string? RootCause { get; set; }

    /// <summary>D5 纠正措施方案。</summary>
    [SugarColumn(ColumnName = "corrective_plan", ColumnDataType = "text", IsNullable = true)]
    public string? CorrectivePlan { get; set; }

    /// <summary>D7 预防措施方案。</summary>
    [SugarColumn(ColumnName = "preventive_plan", ColumnDataType = "text", IsNullable = true)]
    public string? PreventivePlan { get; set; }

    /// <summary>D6/D8 验证结论。</summary>
    [SugarColumn(ColumnName = "verification_result", ColumnDataType = "text", IsNullable = true)]
    public string? VerificationResult { get; set; }

    /// <summary>附件列表 JSON。</summary>
    [SugarColumn(ColumnName = "attachments_json", ColumnDataType = "text")]
    public string AttachmentsJson { get; set; } = "[]";

    /// <summary>状态：Open / Investigating / Actioning / Verifying / Closed。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = QmsCapaStatuses.Open;

    [SugarColumn(ColumnName = "owner_user_id", IsNullable = true)]
    public long? OwnerUserId { get; set; }

    [SugarColumn(ColumnName = "due_date", IsNullable = true)]
    public DateTime? DueDate { get; set; }

    [SugarColumn(ColumnName = "escalated")]
    public bool Escalated { get; set; }

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "verified_by", IsNullable = true)]
    public long? VerifiedBy { get; set; }

    [SugarColumn(ColumnName = "verified_at", IsNullable = true)]
    public DateTime? VerifiedAt { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }
}

/// <summary>
/// CAPA 明细措施子表（<c>qm_capa_action</c>，S8 B8-02）。
/// </summary>
[SugarTable("qm_capa_action")]
public class QmCapaAction : EntityBase
{
    [SugarColumn(ColumnName = "capa_id")]
    public long CapaId { get; set; }

    /// <summary>措施类型：containment / corrective / preventive。</summary>
    [SugarColumn(ColumnName = "action_type", Length = 32)]
    public string ActionType { get; set; } = QmsCapaActionTypes.Corrective;

    [SugarColumn(ColumnName = "description", Length = 1000)]
    public string Description { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "assignee_user_id", IsNullable = true)]
    public long? AssigneeUserId { get; set; }

    [SugarColumn(ColumnName = "due_date", IsNullable = true)]
    public DateTime? DueDate { get; set; }

    /// <summary>状态：Pending / Done / Verified。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = QmsCapaActionStatuses.Pending;

    [SugarColumn(ColumnName = "evidence_attachments_json", ColumnDataType = "text")]
    public string EvidenceAttachmentsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "completed_at", IsNullable = true)]
    public DateTime? CompletedAt { get; set; }
}

/// <summary>
/// 供应商质量绩效快照表（<c>qm_supplier_quality</c>，S8 B8-03）。
/// </summary>
[SugarTable("qm_supplier_quality")]
public class QmSupplierQualitySnapshot : EntityBase
{
    [SugarColumn(ColumnName = "partner_id")]
    public long PartnerId { get; set; }

    [SugarColumn(ColumnName = "period", Length = 32)]
    public string Period { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "period_start")]
    public DateTime PeriodStart { get; set; }

    [SugarColumn(ColumnName = "period_end")]
    public DateTime PeriodEnd { get; set; }

    [SugarColumn(ColumnName = "total_lots")]
    public int TotalLots { get; set; }

    [SugarColumn(ColumnName = "passed_lots")]
    public int PassedLots { get; set; }

    [SugarColumn(ColumnName = "rejected_lots")]
    public int RejectedLots { get; set; }

    [SugarColumn(ColumnName = "total_inspect_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalInspectQty { get; set; }

    [SugarColumn(ColumnName = "qualified_qty", Length = 18, DecimalDigits = 6)]
    public decimal QualifiedQty { get; set; }

    [SugarColumn(ColumnName = "unqualified_qty", Length = 18, DecimalDigits = 6)]
    public decimal UnqualifiedQty { get; set; }

    [SugarColumn(ColumnName = "lot_pass_rate", Length = 10, DecimalDigits = 4)]
    public decimal LotPassRate { get; set; }

    [SugarColumn(ColumnName = "lot_reject_rate", Length = 10, DecimalDigits = 4)]
    public decimal LotRejectRate { get; set; }

    [SugarColumn(ColumnName = "nc_count")]
    public int NcCount { get; set; }

    [SugarColumn(ColumnName = "critical_nc_count")]
    public int CriticalNcCount { get; set; }

    [SugarColumn(ColumnName = "score", Length = 10, DecimalDigits = 2)]
    public decimal Score { get; set; }

    /// <summary>绩效等级：A / B / C / D。</summary>
    [SugarColumn(ColumnName = "grade", Length = 8)]
    public string Grade { get; set; } = QmsSupplierGrades.A;

    [SugarColumn(ColumnName = "warning_flag")]
    public bool WarningFlag { get; set; }

    /// <summary>准入暂停标志。</summary>
    [SugarColumn(ColumnName = "qualification_suspended")]
    public bool QualificationSuspended { get; set; }

    [SugarColumn(ColumnName = "suspend_reason", Length = 500, IsNullable = true)]
    public string? SuspendReason { get; set; }

    [SugarColumn(ColumnName = "calculated_at")]
    public DateTime CalculatedAt { get; set; }
}
