namespace Admin.Server.Features.Warehouse.Opening.Entities;

/// <summary>
/// 期初库存单据类型编码（独立于其他入库 <c>oth_in</c>）。
/// </summary>
public static class OpeningDocTypes
{
    public const string Opening = "inv_opening";
}

/// <summary>
/// 期初库存物理表名常量（3 张表）。
/// </summary>
public static class OpeningTables
{
    public const string OpeningHeader = "wms_opening_header";
    public const string OpeningLine = "wms_opening_line";
    public const string OpeningBarcode = "wms_opening_barcode";
}

/// <summary>
/// 期初库存单编号规则与参数常量。
/// </summary>
public static class OpeningNumberRules
{
    public const string Opening = "inv_opening_no";
    public const string DefaultOpeningPattern = "OP-{yyyyMMdd}-{seq:4}";
}

public static class OpeningParamKeys
{
    public const string DocAutoAudit = "doc.auto_audit";
}
