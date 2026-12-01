namespace Admin.Server.Features.Warehouse.OtherScrap.Entities;

/// <summary>
/// 其他出入库与报废 5 种单据类型编码（Spec §12.4）。
/// </summary>
public static class OtherScrapDocTypes
{
    public const string OthInApply = "oth_in_apply";
    public const string OthIn = "oth_in";
    public const string OthOutApply = "oth_out_apply";
    public const string OthOut = "oth_out";
    public const string Scrap = "inv_scrap";

    public static readonly IReadOnlyList<string> All =
    [
        OthInApply,
        OthIn,
        OthOutApply,
        OthOut,
        Scrap
    ];
}

/// <summary>
/// 其他出入库与报废 15 张物理表名常量（5 × 3）。
/// </summary>
public static class OtherScrapTables
{
    public const string OthInApplyHeader = "wms_oth_in_apply_header";
    public const string OthInApplyLine = "wms_oth_in_apply_line";
    public const string OthInApplyBarcode = "wms_oth_in_apply_barcode";

    public const string OthInHeader = "wms_oth_in_header";
    public const string OthInLine = "wms_oth_in_line";
    public const string OthInBarcode = "wms_oth_in_barcode";

    public const string OthOutApplyHeader = "wms_oth_out_apply_header";
    public const string OthOutApplyLine = "wms_oth_out_apply_line";
    public const string OthOutApplyBarcode = "wms_oth_out_apply_barcode";

    public const string OthOutHeader = "wms_oth_out_header";
    public const string OthOutLine = "wms_oth_out_line";
    public const string OthOutBarcode = "wms_oth_out_barcode";

    public const string ScrapHeader = "wms_scrap_header";
    public const string ScrapLine = "wms_scrap_line";
    public const string ScrapBarcode = "wms_scrap_barcode";
}

/// <summary>
/// 其他出入库与报废领域独立权限码。
/// </summary>
public static class OtherScrapPermissions
{
    public const string OthInAuditNoSource = "lc:oth_in:action:audit_no_source";
    public const string OthOutAuditNoSource = "lc:oth_out:action:audit_no_source";
    public const string ScrapAuditNoSource = "lc:inv_scrap:action:audit_no_source";
}

/// <summary>
/// 其他出入库与报废编号规则编码与模板。
/// </summary>
public static class OtherScrapNumberRules
{
    public const string OthInApply = "oth_in_apply_no";
    public const string OthIn = "oth_in_no";
    public const string OthOutApply = "oth_out_apply_no";
    public const string OthOut = "oth_out_no";
    public const string Scrap = "inv_scrap_no";

    public const string DefaultOthInApplyPattern = "OIA-{yyyyMMdd}-{seq:4}";
    public const string DefaultOthInPattern = "OIN-{yyyyMMdd}-{seq:4}";
    public const string DefaultOthOutApplyPattern = "OOA-{yyyyMMdd}-{seq:4}";
    public const string DefaultOthOutPattern = "OOT-{yyyyMMdd}-{seq:4}";
    public const string DefaultScrapPattern = "SCR-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 报废处置方式常量（Spec §12.4）。
/// </summary>
public static class ScrapDisposalModes
{
    public const string ScrapOut = "scrap_out";
    public const string ScrapTransferIn = "scrap_transfer_in";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ScrapOut,
        ScrapTransferIn
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>
/// 报废类型常量（Spec §12.4）。
/// </summary>
public static class ScrapTypes
{
    public const string QualityDefect = "quality_defect";
    public const string Expired = "expired";
    public const string Damaged = "damaged";
    public const string Obsolete = "obsolete";
    public const string Other = "other";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        QualityDefect,
        Expired,
        Damaged,
        Obsolete,
        Other
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>
/// 其他出入库与报废领域门禁编码。
/// </summary>
public static class OtherScrapGateCodes
{
    public const string OthApplyLimit = "gate.oth_apply_limit";
    public const string ScrapValidate = "gate.scrap_validate";
}

/// <summary>
/// 其他出入库与报废领域扩展点编码。
/// </summary>
public static class OtherScrapExtensionCodes
{
    public const string OthApplyWriteback = "ext.oth_apply_writeback";
    public const string ScrapLifecycle = "ext.scrap_lifecycle";
}

/// <summary>
/// 其他出入库与报废使用的参数中心键。
/// </summary>
public static class OtherScrapParamKeys
{
    public const string DocAutoAudit = "doc.auto_audit";
    public const string DocAllowOverIssue = "doc.allow_over_issue";
}
