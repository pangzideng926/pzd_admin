namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点物理表名、ABC 分类默认值、权限编码与状态常量（B2-03）。
/// </summary>
public static class CycleCountTables
{
    public const string MaterialAbc = "wms_material_abc";
    public const string CycleCountRule = "wms_cycle_count_rule";
    public const string CycleCountRunLog = "wms_cycle_count_run_log";
}

/// <summary>
/// ABC 分类编码与默认盘点周期/差异复盘阈值。
/// </summary>
public static class CycleCountAbcClasses
{
    public const string A = "A";
    public const string B = "B";
    public const string C = "C";

    public static readonly IReadOnlyList<string> All = [A, B, C];

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim().ToUpperInvariant();
        return normalized is A or B or C;
    }

    public static string Normalize(string? value)
    {
        var normalized = value?.Trim().ToUpperInvariant();
        return normalized switch
        {
            A => A,
            B => B,
            C => C,
            _ => C
        };
    }

    public static int GetDefaultCycleDays(string? abcClass)
        => Normalize(abcClass) switch
        {
            A => 7,
            B => 30,
            _ => 90
        };

    public static decimal GetDefaultVarianceThresholdPct(string? abcClass)
        => Normalize(abcClass) switch
        {
            A => 0.02m,
            B => 0.05m,
            _ => 0.10m
        };
}

/// <summary>
/// 循环盘点权限编码常量。
/// </summary>
public static class CycleCountPermissions
{
    public const string Select = "wms:cycle_count:select";
    public const string Update = "wms:cycle_count:update";
    public const string Generate = "wms:cycle_count:generate";
}

/// <summary>
/// 循环盘点任务类型常量。
/// </summary>
public static class CycleCountTaskTypes
{
    public const string VarianceRecount = "cycle_count_recount";
}
