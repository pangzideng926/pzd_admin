namespace Admin.Server.Features.Quality.Engine.Entities;

/// <summary>检验阶段常量。</summary>
public static class QmsStages
{
    public const string Iqc = "IQC";
    public const string Ipqc = "IPQC";
    public const string Fqc = "FQC";
    public const string Oqc = "OQC";
    public const string AllStages = "ALL";

    public static readonly IReadOnlySet<string> Standard = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Iqc,
        Ipqc,
        Fqc,
        Oqc
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && Standard.Contains(value.Trim());

    public static bool IsValidOrAll(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && (Standard.Contains(value.Trim()) || string.Equals(value.Trim(), AllStages, StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmed = value.Trim().ToUpperInvariant();
        return trimmed;
    }
}

/// <summary>检验方案单据状态（0=草稿、2=已审核生效、3=已失效）。</summary>
public static class InspectPlanDocStatus
{
    public const int Draft = 0;
    public const int Audited = 2;
    public const int Invalid = 3;

    public static bool IsValid(int status) => status is Draft or Audited or Invalid;
}

/// <summary>检验抽样方式（fixed / percent / aql）。</summary>
public static class QmsSamplingModes
{
    public const string Fixed = "fixed";
    public const string Percent = "percent";
    public const string Aql = "aql";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Fixed,
        Percent,
        Aql
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? Aql : value.Trim().ToLowerInvariant();
}

/// <summary>GB/T 2828.1 一般检验水平（I / II / III）。</summary>
public static class QmsInspectionLevels
{
    public const string LevelI = "I";
    public const string LevelII = "II";
    public const string LevelIII = "III";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        LevelI,
        LevelII,
        LevelIII
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return LevelII;

        return value.Trim().ToUpperInvariant() switch
        {
            "1" or "I" => LevelI,
            "2" or "II" => LevelII,
            "3" or "III" => LevelIII,
            var v => v
        };
    }
}

/// <summary>GB/T 2828.1 检验严格度（Normal / Tightened / Reduced）。</summary>
public static class QmsAqlSeverities
{
    public const string Normal = "Normal";
    public const string Tightened = "Tightened";
    public const string Reduced = "Reduced";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Normal,
        Tightened,
        Reduced
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Normal;

        return value.Trim().ToLowerInvariant() switch
        {
            "normal" => Normal,
            "tightened" => Tightened,
            "reduced" => Reduced,
            _ => value.Trim()
        };
    }
}

/// <summary>检验项目类型（quantitative=定量 / qualitative=定性）。</summary>
public static class QmsInspectTypes
{
    public const string Quantitative = "quantitative";
    public const string Qualitative = "qualitative";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Quantitative,
        Qualitative
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? Qualitative : value.Trim().ToLowerInvariant();
}

/// <summary>统一质量门禁判定结果枚举常量。</summary>
public static class QmsGateDecisions
{
    public const string Pass = "Pass";
    public const string Blocked = "Blocked";
    public const string Bypassed = "Bypassed";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pass,
        Blocked,
        Bypassed
    };
}

/// <summary>QMS 检验方案、抽样与质量门禁权限常量。</summary>
public static class QmsEnginePermissions
{
    public const string PlanSelect = "qm:plan:select";
    public const string PlanCreate = "qm:plan:create";
    public const string PlanUpdate = "qm:plan:update";
    public const string PlanDelete = "qm:plan:delete";
    public const string PlanAudit = "qm:plan:audit";
    public const string PlanInvalidate = "qm:plan:invalidate";

    public const string SamplingCalculate = "qm:sampling:calculate";

    public const string GateSelect = "qm:gate:select";
    public const string GateManage = "qm:gate:manage";
    public const string GateCheck = "qm:gate:check";
}

/// <summary>QMS 检验方案与质量门禁系统参数键。</summary>
public static class QmsEngineParamKeys
{
    public const string GateIqcEnabled = "qm.gate.iqc_enabled";
    public const string GateIpqcEnabled = "qm.gate.ipqc_enabled";
    public const string GateFqcEnabled = "qm.gate.fqc_enabled";
    public const string GateOqcEnabled = "qm.gate.oqc_enabled";

    public const string AqlNormalToTightenedRejects = "qm.aql.normal_to_tightened_rejects";
    public const string AqlNormalToTightenedWindow = "qm.aql.normal_to_tightened_window";
    public const string AqlTightenedToNormalAccepts = "qm.aql.tightened_to_normal_accepts";
    public const string AqlNormalToReducedAccepts = "qm.aql.normal_to_reduced_accepts";
    public const string AqlTightenedDiscontinueRejects = "qm.aql.tightened_discontinue_rejects";

    public static string GetGateParamKey(string stage) => QmsStages.Normalize(stage) switch
    {
        QmsStages.Iqc => GateIqcEnabled,
        QmsStages.Ipqc => GateIpqcEnabled,
        QmsStages.Fqc => GateFqcEnabled,
        QmsStages.Oqc => GateOqcEnabled,
        _ => string.Empty
    };
}
