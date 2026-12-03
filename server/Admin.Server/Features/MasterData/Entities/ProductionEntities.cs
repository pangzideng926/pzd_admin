using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 工序实体（<c>md_operation</c>，Spec §9.6）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_operation")]
public class MdOperation : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_outsource")]
    public bool IsOutsource { get; set; }

    [SugarColumn(ColumnName = "is_inspect")]
    public bool IsInspect { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 工艺路线主表（<c>md_routing</c>，Spec §9.6 / S3 B3-02）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删），以及物料绑定时 <c>(tenant_id, material_id, routing_version)</c>（未软删）。
/// </summary>
[SugarTable("md_routing")]
public class MdRouting : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    /// <summary>工艺路线版本号（如 V1.0）。</summary>
    [SugarColumn(ColumnName = "routing_version", Length = 32)]
    public string RoutingVersion { get; set; } = "V1.0";

    /// <summary>审核状态：0=草稿、1=已确认、2=已审核、3=已失效。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = MesMasterDocStatus.Draft;

    [SugarColumn(ColumnName = "effective_from", IsNullable = true)]
    public DateTime? EffectiveFrom { get; set; }

    [SugarColumn(ColumnName = "effective_to", IsNullable = true)]
    public DateTime? EffectiveTo { get; set; }

    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    /// <summary>乐观并发版本号（低代码系统保留字段）。</summary>
    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 工艺路线工序明细（<c>md_routing_step</c>，Spec §9.6 / S3 B3-02）。
/// 唯一索引：<c>(tenant_id, header_id, seq)</c>（未软删）。
/// </summary>
[SugarTable("md_routing_step")]
public class MdRoutingStep : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "seq")]
    public int Seq { get; set; }

    [SugarColumn(ColumnName = "operation_id")]
    public long OperationId { get; set; }

    /// <summary>预留工作中心 ID（不跨命名空间强耦合）。</summary>
    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    /// <summary>工序检验点：none / first / patrol / final。</summary>
    [SugarColumn(ColumnName = "qc_checkpoint_type", Length = 16)]
    public string QcCheckpointType { get; set; } = QcCheckpointTypes.None;

    [SugarColumn(ColumnName = "predecessor_step_seq", IsNullable = true)]
    public int? PredecessorStepSeq { get; set; }

    [SugarColumn(ColumnName = "successor_step_seq", IsNullable = true)]
    public int? SuccessorStepSeq { get; set; }

    [SugarColumn(ColumnName = "is_report")]
    public bool IsReport { get; set; }

    [SugarColumn(ColumnName = "is_inspect")]
    public bool IsInspect { get; set; }

    [SugarColumn(ColumnName = "std_minutes", Length = 12, DecimalDigits = 2)]
    public decimal StdMinutes { get; set; }

    [SugarColumn(ColumnName = "setup_minutes", Length = 12, DecimalDigits = 2)]
    public decimal SetupMinutes { get; set; }

    [SugarColumn(ColumnName = "run_minutes", Length = 12, DecimalDigits = 2)]
    public decimal RunMinutes { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料清单主表（<c>md_bom</c>，Spec §9.6 / S3 B3-01）。
/// 同一父件同一租户下只能有一个启用（<see cref="Status"/> = 1）版本。
/// 唯一索引：<c>(tenant_id, parent_material_id, bom_version)</c>（未软删）。
/// </summary>
[SugarTable("md_bom")]
public class MdBom : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "parent_material_id")]
    public long ParentMaterialId { get; set; }

    [SugarColumn(ColumnName = "bom_version", Length = 32)]
    public string BomVersion { get; set; } = "V1.0";

    /// <summary>审核状态：0=草稿、1=已确认、2=已审核、3=已停用/失效。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = MesMasterDocStatus.Draft;

    [SugarColumn(ColumnName = "effective_date")]
    public DateTime EffectiveDate { get; set; } = DateTime.UtcNow.Date;

    [SugarColumn(ColumnName = "effective_to", IsNullable = true)]
    public DateTime? EffectiveTo { get; set; }

    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料清单子件明细（<c>md_bom_line</c>，Spec §9.6）。
/// </summary>
[SugarTable("md_bom_line")]
public class MdBomLine : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "child_material_id")]
    public long ChildMaterialId { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "scrap_rate", Length = 8, DecimalDigits = 4)]
    public decimal ScrapRate { get; set; }

    /// <summary>发料方式：pick(领料) / backflush(倒扣)。</summary>
    [SugarColumn(ColumnName = "issue_mode", Length = 16)]
    public string IssueMode { get; set; } = BomIssueModes.Pick;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料清单替代料子表（<c>md_bom_substitute</c>，S3 B3-01）。
/// 唯一索引：<c>(tenant_id, bom_line_id, substitute_material_id)</c>（未软删）。
/// </summary>
[SugarTable("md_bom_substitute")]
public class MdBomSubstitute : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "bom_id")]
    public long BomId { get; set; }

    [SugarColumn(ColumnName = "bom_line_id")]
    public long BomLineId { get; set; }

    [SugarColumn(ColumnName = "substitute_material_id")]
    public long SubstituteMaterialId { get; set; }

    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; } = 1;

    [SugarColumn(ColumnName = "ratio", Length = 18, DecimalDigits = 6)]
    public decimal Ratio { get; set; } = 1m;

    [SugarColumn(ColumnName = "effective_from", IsNullable = true)]
    public DateTime? EffectiveFrom { get; set; }

    [SugarColumn(ColumnName = "effective_to", IsNullable = true)]
    public DateTime? EffectiveTo { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
