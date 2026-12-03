namespace Admin.Server.Features.Warehouse.Stocktake.Entities;

/// <summary>
/// 盘点管理 3 种通用单据类型编码（Spec §12.6）。
/// </summary>
public static class StocktakeDocTypes
{
    public const string Plan = "stk_plan";
    public const string Diff = "stk_diff";
    public const string Adjust = "stk_adjust";

    public static readonly IReadOnlyList<string> All =
    [
        Plan,
        Diff,
        Adjust
    ];
}

/// <summary>
/// 盘点管理 9 张物理表名常量（<c>wms_stk_{plan,diff,adjust}_{header,line,barcode}</c>）。
/// </summary>
public static class StocktakeTables
{
    public const string PlanHeader = "wms_stk_plan_header";
    public const string PlanLine = "wms_stk_plan_line";
    public const string PlanBarcode = "wms_stk_plan_barcode";

    public const string DiffHeader = "wms_stk_diff_header";
    public const string DiffLine = "wms_stk_diff_line";
    public const string DiffBarcode = "wms_stk_diff_barcode";

    public const string AdjustHeader = "wms_stk_adjust_header";
    public const string AdjustLine = "wms_stk_adjust_line";
    public const string AdjustBarcode = "wms_stk_adjust_barcode";
}

/// <summary>
/// 盘点单据默认编号规则编码与兜底模板。
/// </summary>
public static class StocktakeNumberRules
{
    public const string Plan = "stk_plan_no";
    public const string Diff = "stk_diff_no";
    public const string Adjust = "stk_adjust_no";

    public const string DefaultPlanPattern = "STK-{yyyyMMdd}-{seq:4}";
    public const string DefaultDiffPattern = "STD-{yyyyMMdd}-{seq:4}";
    public const string DefaultAdjustPattern = "STA-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 盘点范围常量（整仓 / 局部抽盘）。
/// </summary>
public static class StocktakeScopes
{
    public const string Full = "full";
    public const string Partial = "partial";

    public static bool IsValid(string? value)
        => string.Equals(value?.Trim(), Full, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value?.Trim(), Partial, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), Partial, StringComparison.OrdinalIgnoreCase)
            ? Partial
            : Full;
}

/// <summary>
/// 盘点差异类型常量（盘盈 / 盘亏 / 无差异）。
/// </summary>
public static class StocktakeDiffTypes
{
    public const string Gain = "gain";
    public const string Loss = "loss";
    public const string Match = "match";

    public static bool IsAdjustmentType(string? value)
        => string.Equals(value?.Trim(), Gain, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value?.Trim(), Loss, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? value)
    {
        if (string.Equals(value?.Trim(), Gain, StringComparison.OrdinalIgnoreCase)) return Gain;
        if (string.Equals(value?.Trim(), Loss, StringComparison.OrdinalIgnoreCase)) return Loss;
        return Match;
    }
}

/// <summary>
/// 盘点模块使用的参数中心键。
/// </summary>
public static class StocktakeParamKeys
{
    public const string RecountThreshold = "stocktake.recount_threshold";
    public const string BlindCount = "stocktake.blind_count";
}

/// <summary>
/// 盘点模块领域门禁编码。
/// </summary>
public static class StocktakeGateCodes
{
    public const string PlanValidate = "gate.stk_plan_validate";
    public const string DiffAuditValidate = "gate.stk_diff_audit_validate";
    public const string AdjustValidate = "gate.stk_adjust_validate";
}

/// <summary>
/// 盘点模块领域扩展点编码。
/// </summary>
public static class StocktakeExtensionCodes
{
    public const string PlanLifecycle = "ext.stk_plan_lifecycle";
    public const string DiffToAdjust = "ext.stk_diff_to_adjust";
    public const string AdjustPosting = "ext.stk_adjust_posting";
}
