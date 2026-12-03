namespace Admin.Server.Features.Quality.ClosedLoop.Entities;

/// <summary>质量异常单（NC）来源阶段常量。</summary>
public static class QmsNcSourceStages
{
    public const string Iqc = "IQC";
    public const string Ipqc = "IPQC";
    public const string Fqc = "FQC";
    public const string Oqc = "OQC";
    public const string CustomerComplaint = "CustomerComplaint";

    public static readonly IReadOnlyList<string> AllList =
    [
        Iqc,
        Ipqc,
        Fqc,
        Oqc,
        CustomerComplaint
    ];

    public static readonly IReadOnlySet<string> All = new HashSet<string>(AllList, StringComparer.OrdinalIgnoreCase);

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmed = value.Trim();
        return AllList.FirstOrDefault(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }
}

/// <summary>质量异常严重程度常量。</summary>
public static class QmsNcSeverities
{
    public const string Critical = "critical";
    public const string Major = "major";
    public const string Minor = "minor";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Critical,
        Major,
        Minor
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Major
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>质量异常单状态常量。</summary>
public static class QmsNcStatuses
{
    public const string Open = "Open";
    public const string UnderReview = "UnderReview";
    public const string Disposed = "Disposed";
    public const string Closed = "Closed";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Open,
        UnderReview,
        Disposed,
        Closed
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Open
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim();
}

/// <summary>质量异常单处置方式常量。</summary>
public static class QmsNcDispositions
{
    public const string Return = "return";
    public const string Concession = "concession";
    public const string Scrap = "scrap";
    public const string Rework = "rework";
    public const string Sort = "sort";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Return,
        Concession,
        Scrap,
        Rework,
        Sort
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>CAPA / 8D 状态常量。</summary>
public static class QmsCapaStatuses
{
    public const string Open = "Open";
    public const string Investigating = "Investigating";
    public const string Actioning = "Actioning";
    public const string Verifying = "Verifying";
    public const string Closed = "Closed";

    public static readonly IReadOnlyList<string> OrderedFlow =
    [
        Open,
        Investigating,
        Actioning,
        Verifying,
        Closed
    ];

    public static readonly IReadOnlySet<string> All = new HashSet<string>(OrderedFlow, StringComparer.OrdinalIgnoreCase);

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Open
            : OrderedFlow.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim();
}

/// <summary>CAPA 措施类型常量。</summary>
public static class QmsCapaActionTypes
{
    public const string Containment = "containment";
    public const string Corrective = "corrective";
    public const string Preventive = "preventive";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Containment,
        Corrective,
        Preventive
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Corrective
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>CAPA 措施执行状态常量。</summary>
public static class QmsCapaActionStatuses
{
    public const string Pending = "Pending";
    public const string Done = "Done";
    public const string Verified = "Verified";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pending,
        Done,
        Verified
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Pending
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim();

    public static bool IsFinished(string? value)
        => string.Equals(value?.Trim(), Done, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value?.Trim(), Verified, StringComparison.OrdinalIgnoreCase);
}

/// <summary>供应商质量评级常量。</summary>
public static class QmsSupplierGrades
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";
    public const string D = "D";

    public static string ResolveGrade(decimal score)
    {
        if (score >= 90m) return A;
        if (score >= 80m) return B;
        if (score >= 70m) return C;
        return D;
    }
}

/// <summary>S8 QMS 质量闭环权限码常量。</summary>
public static class QmsClosedLoopPermissions
{
    public const string NcSelect = "qm:nc:select";
    public const string NcCreate = "qm:nc:create";
    public const string NcUpdate = "qm:nc:update";
    public const string NcDispose = "qm:nc:dispose";
    public const string NcClose = "qm:nc:close";
    public const string NcEscalate = "qm:nc:escalate";

    public const string CapaSelect = "qm:capa:select";
    public const string CapaCreate = "qm:capa:create";
    public const string CapaUpdate = "qm:capa:update";
    public const string CapaVerify = "qm:capa:verify";
    public const string CapaClose = "qm:capa:close";
    public const string CapaScanOverdue = "qm:capa:scan_overdue";

    public const string SupplierQualitySelect = "qm:supplier_quality:select";
    public const string SupplierQualityCalculate = "qm:supplier_quality:calculate";
    public const string SupplierQualitySuspend = "qm:supplier_quality:suspend";

    public const string ReportSelect = "qm:report:select";
}

/// <summary>S8 单据编号规则常量。</summary>
public static class QmsClosedLoopNumberRules
{
    public const string NcNo = "qm_nc_no";
    public const string DefaultNcPattern = "NC-{yyyyMMdd}-{seq:4}";

    public const string CapaNo = "qm_capa_no";
    public const string DefaultCapaPattern = "CAPA-{yyyyMMdd}-{seq:4}";
}

/// <summary>S8 质量闭环与供应商绩效参数键。</summary>
public static class QmsClosedLoopParamKeys
{
    public const string SupplierWarningScoreThreshold = "qm.supplier.warning_score_threshold";
    public const string SupplierRejectRateWarningThreshold = "qm.supplier.reject_rate_warning_threshold";
}
