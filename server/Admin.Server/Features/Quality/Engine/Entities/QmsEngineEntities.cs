using Admin.Framework.Persistence;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.Engine.Entities;

/// <summary>
/// 统一检验方案主表（<c>qm_inspect_plan</c>，S6 B6-01）。
/// </summary>
[SugarTable("qm_inspect_plan")]
public class QmInspectPlan : EntityBase
{
    [SugarColumn(ColumnName = "plan_code", Length = 64)]
    public string PlanCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "plan_name", Length = 120)]
    public string PlanName { get; set; } = string.Empty;

    /// <summary>检验阶段：IQC / IPQC / FQC / OQC。</summary>
    [SugarColumn(ColumnName = "stage", Length = 16)]
    public string Stage { get; set; } = QmsStages.Iqc;

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "material_category_id", IsNullable = true)]
    public long? MaterialCategoryId { get; set; }

    /// <summary>往来单位 ID（供应商/客户专属方案，可空）。</summary>
    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    [SugarColumn(ColumnName = "version", Length = 32)]
    public string Version { get; set; } = "V1.0";

    /// <summary>单据状态：0=草稿、2=已审核生效、3=已失效。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = InspectPlanDocStatus.Draft;

    [SugarColumn(ColumnName = "effective_from", IsNullable = true)]
    public DateTime? EffectiveFrom { get; set; }

    [SugarColumn(ColumnName = "effective_to", IsNullable = true)]
    public DateTime? EffectiveTo { get; set; }

    /// <summary>默认抽样方式：fixed / percent / aql。</summary>
    [SugarColumn(ColumnName = "sampling_mode", Length = 16)]
    public string SamplingMode { get; set; } = QmsSamplingModes.Aql;

    /// <summary>GB/T 2828.1 一般检验水平：I / II / III。</summary>
    [SugarColumn(ColumnName = "inspection_level", Length = 8)]
    public string InspectionLevel { get; set; } = QmsInspectionLevels.LevelII;

    /// <summary>默认 AQL 值（如 0.65 / 1.0 / 2.5）。</summary>
    [SugarColumn(ColumnName = "default_aql", Length = 10, DecimalDigits = 4)]
    public decimal DefaultAql { get; set; } = 1.0m;

    [SugarColumn(ColumnName = "fixed_sample_qty", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? FixedSampleQty { get; set; }

    [SugarColumn(ColumnName = "sample_percent", Length = 10, DecimalDigits = 4, IsNullable = true)]
    public decimal? SamplePercent { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }
}

/// <summary>
/// 检验方案检验项目明细表（<c>qm_inspect_plan_item</c>，S6 B6-01）。
/// </summary>
[SugarTable("qm_inspect_plan_item")]
public class QmInspectPlanItem : EntityBase
{
    [SugarColumn(ColumnName = "plan_id")]
    public long PlanId { get; set; }

    [SugarColumn(ColumnName = "seq")]
    public int Seq { get; set; }

    /// <summary>可空关联基础检验项目 <c>qm_inspect_item</c>。</summary>
    [SugarColumn(ColumnName = "inspect_item_id", IsNullable = true)]
    public long? InspectItemId { get; set; }

    [SugarColumn(ColumnName = "item_code", Length = 64)]
    public string ItemCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "item_name", Length = 120)]
    public string ItemName { get; set; } = string.Empty;

    /// <summary>检验类型：quantitative(定量) / qualitative(定性)。</summary>
    [SugarColumn(ColumnName = "inspect_type", Length = 16)]
    public string InspectType { get; set; } = QmsInspectTypes.Qualitative;

    [SugarColumn(ColumnName = "target_value", Length = 120, IsNullable = true)]
    public string? TargetValue { get; set; }

    [SugarColumn(ColumnName = "lower_limit", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? LowerLimit { get; set; }

    [SugarColumn(ColumnName = "upper_limit", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? UpperLimit { get; set; }

    [SugarColumn(ColumnName = "unit", Length = 32, IsNullable = true)]
    public string? Unit { get; set; }

    /// <summary>抽样方式（可空，覆盖方案默认）。</summary>
    [SugarColumn(ColumnName = "sampling_mode", Length = 16, IsNullable = true)]
    public string? SamplingMode { get; set; }

    /// <summary>项目级 AQL（可空，覆盖方案默认）。</summary>
    [SugarColumn(ColumnName = "aql", Length = 10, DecimalDigits = 4, IsNullable = true)]
    public decimal? Aql { get; set; }

    /// <summary>缺陷等级：critical / major / minor。</summary>
    [SugarColumn(ColumnName = "defect_level", Length = 16)]
    public string DefectLevel { get; set; } = DefectLevels.Major;

    [SugarColumn(ColumnName = "is_mandatory")]
    public bool IsMandatory { get; set; } = true;
}

/// <summary>
/// GB/T 2828.1 严宽转移状态表（<c>qm_aql_switch_state</c>，S6 B6-02）。
/// </summary>
[SugarTable("qm_aql_switch_state")]
public class QmAqlSwitchState : EntityBase
{
    [SugarColumn(ColumnName = "stage", Length = 16)]
    public string Stage { get; set; } = QmsStages.Iqc;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    /// <summary>当前检验严格度：Normal / Tightened / Reduced。</summary>
    [SugarColumn(ColumnName = "current_severity", Length = 16)]
    public string CurrentSeverity { get; set; } = QmsAqlSeverities.Normal;

    /// <summary>当前严格度下连续接收批数。</summary>
    [SugarColumn(ColumnName = "consecutive_accepted")]
    public int ConsecutiveAccepted { get; set; }

    /// <summary>近期 5 批结果历史（JSON 数组）。</summary>
    [SugarColumn(ColumnName = "recent_results_json", Length = 2000)]
    public string RecentResultsJson { get; set; } = "[]";

    /// <summary>加严状态下连续不接收批数。</summary>
    [SugarColumn(ColumnName = "consecutive_tightened_rejected")]
    public int ConsecutiveTightenedRejected { get; set; }

    /// <summary>是否触发建议暂停检验（加严连续 5 批不接收）。</summary>
    [SugarColumn(ColumnName = "discontinue_suggested")]
    public bool DiscontinueSuggested { get; set; }

    [SugarColumn(ColumnName = "last_evaluated_at", IsNullable = true)]
    public DateTime? LastEvaluatedAt { get; set; }
}

/// <summary>
/// 质量门禁物料/往来单位级豁免配置（<c>qm_gate_override</c>，S6 B6-05）。
/// </summary>
[SugarTable("qm_gate_override")]
public class QmGateOverride : EntityBase
{
    /// <summary>阶段：IQC / IPQC / FQC / OQC / ALL。</summary>
    [SugarColumn(ColumnName = "stage", Length = 16)]
    public string Stage { get; set; } = QmsStages.Iqc;

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    /// <summary>是否豁免（关闭门禁检查）。</summary>
    [SugarColumn(ColumnName = "is_bypassed")]
    public bool IsBypassed { get; set; } = true;

    [SugarColumn(ColumnName = "reason", Length = 500, IsNullable = true)]
    public string? Reason { get; set; }

    [SugarColumn(ColumnName = "effective_from", IsNullable = true)]
    public DateTime? EffectiveFrom { get; set; }

    [SugarColumn(ColumnName = "effective_to", IsNullable = true)]
    public DateTime? EffectiveTo { get; set; }

    /// <summary>状态：1=启用、0=停用。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;
}

/// <summary>
/// 统一质量门禁审计日志（<c>qm_gate_log</c>，S6 B6-05）。
/// </summary>
[SugarTable("qm_gate_log")]
public class QmGateLog : EntityBase
{
    [SugarColumn(ColumnName = "stage", Length = 16)]
    public string Stage { get; set; } = QmsStages.Iqc;

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    /// <summary>判定结果：Pass / Blocked / Bypassed。</summary>
    [SugarColumn(ColumnName = "decision", Length = 32)]
    public string Decision { get; set; } = QmsGateDecisions.Pass;

    [SugarColumn(ColumnName = "bypass_reason", Length = 500, IsNullable = true)]
    public string? BypassReason { get; set; }

    [SugarColumn(ColumnName = "plan_id", IsNullable = true)]
    public long? PlanId { get; set; }

    [SugarColumn(ColumnName = "inspection_id", IsNullable = true)]
    public long? InspectionId { get; set; }

    [SugarColumn(ColumnName = "operator_id", IsNullable = true)]
    public long? OperatorId { get; set; }

    [SugarColumn(ColumnName = "evaluated_at")]
    public DateTime EvaluatedAt { get; set; }

    [SugarColumn(ColumnName = "detail_message", Length = 500, IsNullable = true)]
    public string? DetailMessage { get; set; }
}
