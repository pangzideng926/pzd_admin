using Admin.Framework.Persistence;
using Admin.Server.Features.Quality.Engine.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.StageInspections.Entities;

/// <summary>阶段检验子类型常量（IPQC: first/patrol/final; FQC: fqc; OQC: oqc）。</summary>
public static class QmsStageInspectSubTypes
{
    public const string First = "first";
    public const string Patrol = "patrol";
    public const string Final = "final";
    public const string Fqc = "fqc";
    public const string Oqc = "oqc";

    public static readonly IReadOnlySet<string> IpqcTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        First,
        Patrol,
        Final
    };

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        First,
        Patrol,
        Final,
        Fqc,
        Oqc
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string stage, string? subType)
    {
        var normalizedStage = QmsStages.Normalize(stage);
        if (string.IsNullOrWhiteSpace(subType))
        {
            return normalizedStage switch
            {
                QmsStages.Ipqc => First,
                QmsStages.Fqc => Fqc,
                QmsStages.Oqc => Oqc,
                _ => string.Empty
            };
        }

        return subType.Trim().ToLowerInvariant();
    }

    public static bool IsValidForStage(string stage, string? subType)
    {
        var normalizedStage = QmsStages.Normalize(stage);
        var normalizedSub = Normalize(normalizedStage, subType);
        return normalizedStage switch
        {
            QmsStages.Ipqc => IpqcTypes.Contains(normalizedSub),
            QmsStages.Fqc => string.Equals(normalizedSub, Fqc, StringComparison.OrdinalIgnoreCase),
            QmsStages.Oqc => string.Equals(normalizedSub, Oqc, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}

/// <summary>阶段检验判定结论常量。</summary>
public static class QmsStageInspectResults
{
    public const string Pending = "pending";
    public const string Pass = "pass";
    public const string Fail = "fail";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pending,
        Pass,
        Fail
    };

    public static readonly IReadOnlySet<string> Concluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pass,
        Fail
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static bool IsConcluded(string? value)
        => !string.IsNullOrWhiteSpace(value) && Concluded.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? Pending : value.Trim().ToLowerInvariant();
}

/// <summary>阶段检验权限常量（IPQC / FQC / OQC）。</summary>
public static class QmsStageInspectPermissions
{
    public const string Select = "qm:stage_inspect:select";
    public const string Create = "qm:stage_inspect:create";
    public const string Judge = "qm:stage_inspect:judge";
    public const string Release = "qm:stage_inspect:release";
    public const string Delete = "qm:stage_inspect:delete";
}

/// <summary>阶段检验单据编号规则常量。</summary>
public static class QmsStageInspectNumberRules
{
    public const string InspectNo = "qm_stage_inspect_no";
    public const string DefaultPattern = "SI-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 统一阶段质量检验单主表（<c>qm_stage_inspection</c>，覆盖 S6 B6-03 IPQC 与 B6-04 FQC/OQC）。
/// </summary>
[SugarTable("qm_stage_inspection")]
public class QmStageInspection : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "inspect_no", Length = 64)]
    public string InspectNo { get; set; } = string.Empty;

    /// <summary>检验阶段：IPQC / FQC / OQC。</summary>
    [SugarColumn(ColumnName = "stage", Length = 16)]
    public string Stage { get; set; } = QmsStages.Ipqc;

    /// <summary>子类型：first / patrol / final / fqc / oqc。</summary>
    [SugarColumn(ColumnName = "sub_type", Length = 16)]
    public string SubType { get; set; } = QmsStageInspectSubTypes.First;

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "work_order_id", IsNullable = true)]
    public long? WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_operation_id", IsNullable = true)]
    public long? WoOperationId { get; set; }

    [SugarColumn(ColumnName = "report_id", IsNullable = true)]
    public long? ReportId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "plan_id", IsNullable = true)]
    public long? PlanId { get; set; }

    [SugarColumn(ColumnName = "lot_qty", Length = 18, DecimalDigits = 6)]
    public decimal LotQty { get; set; }

    [SugarColumn(ColumnName = "sample_qty", Length = 18, DecimalDigits = 6)]
    public decimal SampleQty { get; set; }

    [SugarColumn(ColumnName = "ac", IsNullable = true)]
    public int? Ac { get; set; }

    [SugarColumn(ColumnName = "re", IsNullable = true)]
    public int? Re { get; set; }

    [SugarColumn(ColumnName = "code_letter", Length = 8, IsNullable = true)]
    public string? CodeLetter { get; set; }

    [SugarColumn(ColumnName = "severity", Length = 16)]
    public string Severity { get; set; } = QmsAqlSeverities.Normal;

    [SugarColumn(ColumnName = "qualified_qty", Length = 18, DecimalDigits = 6)]
    public decimal QualifiedQty { get; set; }

    [SugarColumn(ColumnName = "unqualified_qty", Length = 18, DecimalDigits = 6)]
    public decimal UnqualifiedQty { get; set; }

    /// <summary>判定结论：pending / pass / fail。</summary>
    [SugarColumn(ColumnName = "result", Length = 16)]
    public string Result { get; set; } = QmsStageInspectResults.Pending;

    [SugarColumn(ColumnName = "is_wip_frozen")]
    public bool IsWipFrozen { get; set; }

    [SugarColumn(ColumnName = "wip_freeze_released")]
    public bool WipFreezeReleased { get; set; }

    [SugarColumn(ColumnName = "wip_released_by", IsNullable = true)]
    public long? WipReleasedBy { get; set; }

    [SugarColumn(ColumnName = "wip_released_at", IsNullable = true)]
    public DateTime? WipReleasedAt { get; set; }

    [SugarColumn(ColumnName = "wip_release_note", Length = 500, IsNullable = true)]
    public string? WipReleaseNote { get; set; }

    [SugarColumn(ColumnName = "nc_id", IsNullable = true)]
    public long? NcId { get; set; }

    [SugarColumn(ColumnName = "review_id", IsNullable = true)]
    public long? ReviewId { get; set; }

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "inspector_id", IsNullable = true)]
    public long? InspectorId { get; set; }

    [SugarColumn(ColumnName = "inspected_at", IsNullable = true)]
    public DateTime? InspectedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 阶段质量检验项目明细表（<c>qm_stage_inspection_item</c>）。
/// </summary>
[SugarTable("qm_stage_inspection_item")]
public class QmStageInspectionItem : EntityBase
{
    [SugarColumn(ColumnName = "inspection_id")]
    public long InspectionId { get; set; }

    [SugarColumn(ColumnName = "seq")]
    public int Seq { get; set; }

    [SugarColumn(ColumnName = "plan_item_id", IsNullable = true)]
    public long? PlanItemId { get; set; }

    [SugarColumn(ColumnName = "inspect_item_id", IsNullable = true)]
    public long? InspectItemId { get; set; }

    [SugarColumn(ColumnName = "item_code", Length = 64)]
    public string ItemCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "item_name", Length = 120)]
    public string ItemName { get; set; } = string.Empty;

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

    [SugarColumn(ColumnName = "defect_level", Length = 16)]
    public string DefectLevel { get; set; } = "major";

    [SugarColumn(ColumnName = "is_mandatory")]
    public bool IsMandatory { get; set; } = true;

    [SugarColumn(ColumnName = "sample_qty", Length = 18, DecimalDigits = 6)]
    public decimal SampleQty { get; set; }

    [SugarColumn(ColumnName = "measured_value", Length = 255, IsNullable = true)]
    public string? MeasuredValue { get; set; }

    [SugarColumn(ColumnName = "defect_qty", Length = 18, DecimalDigits = 6)]
    public decimal DefectQty { get; set; }

    /// <summary>单项判定：pending / pass / fail。</summary>
    [SugarColumn(ColumnName = "item_result", Length = 16)]
    public string ItemResult { get; set; } = QmsStageInspectResults.Pending;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
