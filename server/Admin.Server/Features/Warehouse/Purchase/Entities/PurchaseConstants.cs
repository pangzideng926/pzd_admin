namespace Admin.Server.Features.Warehouse.Purchase.Entities;

/// <summary>
/// 采购收发 7 种单据类型编码（使用 <c>pur_*</c> 前缀避免与既有演示页冲突）。
/// </summary>
public static class PurchaseDocTypes
{
    public const string Order = "pur_order";
    public const string Delivery = "pur_delivery";
    public const string Receive = "pur_receive";
    public const string Iqc = "pur_iqc";
    public const string Receipt = "pur_receipt";
    public const string TempReceipt = "pur_temp_receipt";
    public const string Return = "pur_return";

    public static readonly IReadOnlyList<string> All =
    [
        Order,
        Delivery,
        Receive,
        Iqc,
        Receipt,
        TempReceipt,
        Return
    ];
}

/// <summary>
/// 采购收发物理表名常量（7 × 3 + 检验项目子表 = 22 张表）。
/// </summary>
public static class PurchaseTables
{
    public const string OrderHeader = "wms_pur_order";
    public const string OrderLine = "wms_pur_order_line";
    public const string OrderBarcode = "wms_pur_order_barcode";

    public const string DeliveryHeader = "wms_pur_delivery";
    public const string DeliveryLine = "wms_pur_delivery_line";
    public const string DeliveryBarcode = "wms_pur_delivery_barcode";

    public const string ReceiveHeader = "wms_pur_receive";
    public const string ReceiveLine = "wms_pur_receive_line";
    public const string ReceiveBarcode = "wms_pur_receive_barcode";

    public const string IqcHeader = "wms_pur_iqc";
    public const string IqcLine = "wms_pur_iqc_line";
    public const string IqcBarcode = "wms_pur_iqc_barcode";
    public const string IqcItem = "wms_pur_iqc_item";

    public const string ReceiptHeader = "wms_pur_receipt";
    public const string ReceiptLine = "wms_pur_receipt_line";
    public const string ReceiptBarcode = "wms_pur_receipt_barcode";

    public const string TempReceiptHeader = "wms_pur_temp_receipt";
    public const string TempReceiptLine = "wms_pur_temp_receipt_line";
    public const string TempReceiptBarcode = "wms_pur_temp_receipt_barcode";

    public const string ReturnHeader = "wms_pur_return";
    public const string ReturnLine = "wms_pur_return_line";
    public const string ReturnBarcode = "wms_pur_return_barcode";
}

/// <summary>
/// 采购收发 7 个领域门禁编码。
/// </summary>
public static class PurchaseGateCodes
{
    public const string OrderAuditedReadonly = "gate.pur_order_audited_readonly";
    public const string OrderSupplierNotSuspended = "gate.pur_order_supplier_not_suspended";
    public const string OverReceiptCheck = "gate.pur_over_receipt_check";
    public const string InspectModePath = "gate.pur_inspect_mode_path";
    public const string ReceiptLimitAndPool = "gate.pur_receipt_limit_and_pool";
    public const string TempReceiptNoIqc = "gate.pur_temp_receipt_no_iqc";
    public const string IqcQtyAndRecheck = "gate.pur_iqc_qty_and_recheck";
    public const string ReturnLimit = "gate.pur_return_limit";
}

/// <summary>
/// 采购收发 4 个领域扩展点编码。
/// </summary>
public static class PurchaseExtensionCodes
{
    public const string ReceiveAutoIqc = "ext.pur_receive_auto_iqc";
    public const string IqcSyncReceive = "ext.pur_iqc_sync_receive";
    public const string ReceiptChainWriteback = "ext.pur_receipt_chain_writeback";
    public const string ReturnWriteback = "ext.pur_return_writeback";
}

/// <summary>
/// 采购单据默认编号规则编码与兜底模板。
/// </summary>
public static class PurchaseNumberRules
{
    public const string Order = "pur_order_no";
    public const string Delivery = "pur_delivery_no";
    public const string Receive = "pur_receive_no";
    public const string Iqc = "pur_iqc_no";
    public const string Receipt = "pur_receipt_no";
    public const string TempReceipt = "pur_temp_receipt_no";
    public const string Return = "pur_return_no";

    public const string DefaultOrderPattern = "PO-{yyyyMMdd}-{seq:4}";
    public const string DefaultDeliveryPattern = "PDN-{yyyyMMdd}-{seq:4}";
    public const string DefaultReceivePattern = "PRCV-{yyyyMMdd}-{seq:4}";
    public const string DefaultIqcPattern = "IQC-{yyyyMMdd}-{seq:4}";
    public const string DefaultReceiptPattern = "PR-{yyyyMMdd}-{seq:4}";
    public const string DefaultTempReceiptPattern = "PTR-{yyyyMMdd}-{seq:4}";
    public const string DefaultReturnPattern = "PRT-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 采购领域使用的参数中心键。
/// </summary>
public static class PurchaseParamKeys
{
    public const string OverReceiptPercent = "inv.over_receipt_percent";
    public const string RecheckMaxTimes = "qm.recheck_max_times";
    public const string DocAutoAudit = "doc.auto_audit";
}

/// <summary>
/// 采购领域独立权限码。
/// </summary>
public static class PurchasePermissions
{
    public const string ReturnOverReturn = "lc:pur_return:action:over_return";
    public const string ReturnAuditNoSource = "lc:pur_return:action:audit_no_source";
}

/// <summary>
/// 来料检验单检验结论常量。
/// </summary>
public static class PurchaseIqcConclusions
{
    public const string Pending = "pending";
    public const string Qualified = "qualified";
    public const string PartialQualified = "partial_qualified";
    public const string Unqualified = "unqualified";
}

/// <summary>
/// 来料检验单检验项目判定结果常量。
/// </summary>
public static class PurchaseIqcItemResults
{
    public const string Pending = "pending";
    public const string Qualified = "qualified";
    public const string Unqualified = "unqualified";
}
