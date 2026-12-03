namespace Admin.Server.Features.Warehouse.Sales.Entities;

/// <summary>
/// 销售仓储 3 种单据类型编码（Spec §12.3）。
/// </summary>
public static class SalesDocTypes
{
    public const string Order = "sal_order";
    public const string Delivery = "sal_delivery";
    public const string Return = "sal_return";

    public static readonly IReadOnlyList<string> All =
    [
        Order,
        Delivery,
        Return
    ];
}

/// <summary>
/// 销售仓储物理表名常量（3 × 3 = 9 张表）。
/// </summary>
public static class SalesTables
{
    public const string OrderHeader = "wms_sal_order_header";
    public const string OrderLine = "wms_sal_order_line";
    public const string OrderBarcode = "wms_sal_order_barcode";

    public const string DeliveryHeader = "wms_sal_delivery_header";
    public const string DeliveryLine = "wms_sal_delivery_line";
    public const string DeliveryBarcode = "wms_sal_delivery_barcode";

    public const string ReturnHeader = "wms_sal_return_header";
    public const string ReturnLine = "wms_sal_return_line";
    public const string ReturnBarcode = "wms_sal_return_barcode";
}

/// <summary>
/// 销售单据默认编号规则编码与兜底模板。
/// </summary>
public static class SalesNumberRules
{
    public const string Order = "sal_order_no";
    public const string Delivery = "sal_delivery_no";
    public const string Return = "sal_return_no";

    public const string DefaultOrderPattern = "SO-{yyyyMMdd}-{seq:4}";
    public const string DefaultDeliveryPattern = "SD-{yyyyMMdd}-{seq:4}";
    public const string DefaultReturnPattern = "SR-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 销售领域独立权限码。
/// </summary>
public static class SalesPermissions
{
    public const string ReturnAuditNoSource = "lc:sal_return:action:audit_no_source";
}

/// <summary>
/// 销售领域使用的参数中心键。
/// </summary>
public static class SalesParamKeys
{
    public const string ReturnInspect = "sales.return_inspect";
    public const string DocAutoAudit = "doc.auto_audit";
    public const string AllowOverIssue = "doc.allow_over_issue";
}

/// <summary>
/// 销售领域门禁编码。
/// </summary>
public static class SalesGateCodes
{
    public const string DeliveryShippableLimit = "gate.sal_delivery_shippable_limit";
    public const string ReturnLimitAndSource = "gate.sal_return_limit_and_source";
    public const string ReturnInspect = "gate.sal_return_inspect";
}

/// <summary>
/// 销售领域扩展点编码。
/// </summary>
public static class SalesExtensionCodes
{
    public const string OrderReservation = "ext.sal_order_reservation";
    public const string DeliveryWriteback = "ext.sal_delivery_writeback";
    public const string ReturnPosting = "ext.sal_return_posting";
}

/// <summary>
/// 销售退货检验结论常量。
/// </summary>
public static class SalesReturnInspectConclusions
{
    public const string Pending = "pending";
    public const string Qualified = "qualified";
    public const string PartialQualified = "partial_qualified";
    public const string Unqualified = "unqualified";

    public static readonly IReadOnlySet<string> Concluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Qualified,
        PartialQualified,
        Unqualified
    };
}

/// <summary>
/// 销售退货不合格处理方式常量。
/// </summary>
public static class SalesReturnUnqualifiedModes
{
    public const string Lock = "lock";
    public const string DefectiveWarehouse = "defective_warehouse";
}
