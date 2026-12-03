using Admin.Framework.Persistence;
using Admin.Server.Features.Documents.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Purchase.Entities;

// ==================== 1. 采购订单 (pur_order) ====================

[SugarTable(PurchaseTables.OrderHeader)]
public class WmsPurOrderHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "order_date", IsNullable = true)]
    public DateTime? OrderDate { get; set; }

    [SugarColumn(ColumnName = "delivery_date", IsNullable = true)]
    public DateTime? DeliveryDate { get; set; }

    [SugarColumn(ColumnName = "total_amount", Length = 18, DecimalDigits = 4)]
    public decimal TotalAmount { get; set; }

    [SugarColumn(ColumnName = "tax_rate", Length = 8, DecimalDigits = 4)]
    public decimal TaxRate { get; set; }

    [SugarColumn(ColumnName = "currency", Length = 16, IsNullable = true)]
    public string? Currency { get; set; } = "CNY";

    [SugarColumn(ColumnName = "contact_name", Length = 64, IsNullable = true)]
    public string? ContactName { get; set; }

    [SugarColumn(ColumnName = "contact_phone", Length = 32, IsNullable = true)]
    public string? ContactPhone { get; set; }

    /// <summary>标记订单是否因所有行入完而自动关闭（用于反审核冲回时精确恢复为 Audited）。</summary>
    [SugarColumn(ColumnName = "auto_closed")]
    public bool AutoClosed { get; set; }
}

[SugarTable(PurchaseTables.OrderLine)]
public class WmsPurOrderLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "unit_price", Length = 18, DecimalDigits = 6)]
    public decimal UnitPrice { get; set; }

    [SugarColumn(ColumnName = "tax_rate", Length = 8, DecimalDigits = 4)]
    public decimal TaxRate { get; set; }

    [SugarColumn(ColumnName = "tax_amount", Length = 18, DecimalDigits = 4)]
    public decimal TaxAmount { get; set; }

    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 4)]
    public decimal Amount { get; set; }

    [SugarColumn(ColumnName = "delivery_date", IsNullable = true)]
    public DateTime? DeliveryDate { get; set; }
}

[SugarTable(PurchaseTables.OrderBarcode)]
public class WmsPurOrderBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 2. 送货单 (pur_delivery) ====================

[SugarTable(PurchaseTables.DeliveryHeader)]
public class WmsPurDeliveryHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "delivery_date", IsNullable = true)]
    public DateTime? DeliveryDate { get; set; }

    [SugarColumn(ColumnName = "carrier", Length = 64, IsNullable = true)]
    public string? Carrier { get; set; }

    [SugarColumn(ColumnName = "tracking_no", Length = 64, IsNullable = true)]
    public string? TrackingNo { get; set; }
}

[SugarTable(PurchaseTables.DeliveryLine)]
public class WmsPurDeliveryLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "produce_date", IsNullable = true)]
    public DateTime? ProduceDate { get; set; }

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }
}

[SugarTable(PurchaseTables.DeliveryBarcode)]
public class WmsPurDeliveryBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 3. 暂收单 (pur_receive) ====================

[SugarTable(PurchaseTables.ReceiveHeader)]
public class WmsPurReceiveHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "receive_date", IsNullable = true)]
    public DateTime? ReceiveDate { get; set; }
}

[SugarTable(PurchaseTables.ReceiveLine)]
public class WmsPurReceiveLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "has_iqc")]
    public bool HasIqc { get; set; }

    [SugarColumn(ColumnName = "iqc_id", IsNullable = true)]
    public long? IqcId { get; set; }

    [SugarColumn(ColumnName = "iqc_line_id", IsNullable = true)]
    public long? IqcLineId { get; set; }

    [SugarColumn(ColumnName = "iqc_conclusion", Length = 32, IsNullable = true)]
    public string? IqcConclusion { get; set; }
}

[SugarTable(PurchaseTables.ReceiveBarcode)]
public class WmsPurReceiveBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 4. 来料检验单 (pur_iqc) ====================

[SugarTable(PurchaseTables.IqcHeader)]
public class WmsPurIqcHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "inspect_date", IsNullable = true)]
    public DateTime? InspectDate { get; set; }

    [SugarColumn(ColumnName = "inspector_id", IsNullable = true)]
    public long? InspectorId { get; set; }

    [SugarColumn(ColumnName = "receive_id", IsNullable = true)]
    public long? ReceiveId { get; set; }

    [SugarColumn(ColumnName = "recheck_count")]
    public int RecheckCount { get; set; }

    [SugarColumn(ColumnName = "conclusion", Length = 32, IsNullable = true)]
    public string? Conclusion { get; set; } = PurchaseIqcConclusions.Pending;

    [SugarColumn(ColumnName = "defect_category_id", IsNullable = true)]
    public long? DefectCategoryId { get; set; }

    [SugarColumn(ColumnName = "defect_id", IsNullable = true)]
    public long? DefectId { get; set; }

    [SugarColumn(ColumnName = "defect_desc", Length = 500, IsNullable = true)]
    public string? DefectDesc { get; set; }

    [SugarColumn(ColumnName = "inspect_plan_id", IsNullable = true)]
    public long? InspectPlanId { get; set; }

    [SugarColumn(ColumnName = "inspect_plan_code", Length = 64, IsNullable = true)]
    public string? InspectPlanCode { get; set; }

    [SugarColumn(ColumnName = "inspect_plan_version", Length = 32, IsNullable = true)]
    public string? InspectPlanVersion { get; set; }

    [SugarColumn(ColumnName = "sampling_mode", Length = 16, IsNullable = true)]
    public string? SamplingMode { get; set; }

    [SugarColumn(ColumnName = "sample_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? SampleQty { get; set; }

    [SugarColumn(ColumnName = "aql_code_letter", Length = 8, IsNullable = true)]
    public string? AqlCodeLetter { get; set; }

    [SugarColumn(ColumnName = "aql_ac", IsNullable = true)]
    public int? AqlAc { get; set; }

    [SugarColumn(ColumnName = "aql_re", IsNullable = true)]
    public int? AqlRe { get; set; }

    [SugarColumn(ColumnName = "aql_severity", Length = 16, IsNullable = true)]
    public string? AqlSeverity { get; set; }

    [SugarColumn(ColumnName = "nc_id", IsNullable = true)]
    public long? NcId { get; set; }
}

[SugarTable(PurchaseTables.IqcLine)]
public class WmsPurIqcLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "receive_id", IsNullable = true)]
    public long? ReceiveId { get; set; }

    [SugarColumn(ColumnName = "receive_line_id", IsNullable = true)]
    public long? ReceiveLineId { get; set; }

    [SugarColumn(ColumnName = "inspect_qty", Length = 18, DecimalDigits = 6)]
    public decimal InspectQty { get; set; }

    [SugarColumn(ColumnName = "recheck_count")]
    public int RecheckCount { get; set; }

    [SugarColumn(ColumnName = "conclusion", Length = 32, IsNullable = true)]
    public string? Conclusion { get; set; } = PurchaseIqcConclusions.Pending;

    [SugarColumn(ColumnName = "defect_category_id", IsNullable = true)]
    public long? DefectCategoryId { get; set; }

    [SugarColumn(ColumnName = "defect_id", IsNullable = true)]
    public long? DefectId { get; set; }

    [SugarColumn(ColumnName = "defect_desc", Length = 500, IsNullable = true)]
    public string? DefectDesc { get; set; }

    [SugarColumn(ColumnName = "inspect_plan_id", IsNullable = true)]
    public long? InspectPlanId { get; set; }

    [SugarColumn(ColumnName = "inspect_plan_code", Length = 64, IsNullable = true)]
    public string? InspectPlanCode { get; set; }

    [SugarColumn(ColumnName = "inspect_plan_version", Length = 32, IsNullable = true)]
    public string? InspectPlanVersion { get; set; }

    [SugarColumn(ColumnName = "sampling_mode", Length = 16, IsNullable = true)]
    public string? SamplingMode { get; set; }

    [SugarColumn(ColumnName = "sample_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? SampleQty { get; set; }

    [SugarColumn(ColumnName = "aql_code_letter", Length = 8, IsNullable = true)]
    public string? AqlCodeLetter { get; set; }

    [SugarColumn(ColumnName = "aql_ac", IsNullable = true)]
    public int? AqlAc { get; set; }

    [SugarColumn(ColumnName = "aql_re", IsNullable = true)]
    public int? AqlRe { get; set; }

    [SugarColumn(ColumnName = "aql_severity", Length = 16, IsNullable = true)]
    public string? AqlSeverity { get; set; }

    [SugarColumn(ColumnName = "nc_id", IsNullable = true)]
    public long? NcId { get; set; }
}

[SugarTable(PurchaseTables.IqcBarcode)]
public class WmsPurIqcBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

/// <summary>
/// 来料检验单检验项目明细子表（从物料检验配置 <c>md_material_inspect</c> 自动带出）。
/// </summary>
[SugarTable(PurchaseTables.IqcItem)]
public class WmsPurIqcItem : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "line_id")]
    public long LineId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "inspect_item_id")]
    public long InspectItemId { get; set; }

    [SugarColumn(ColumnName = "inspect_item_code", Length = 64)]
    public string InspectItemCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "inspect_item_name", Length = 120)]
    public string InspectItemName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "kind", Length = 16)]
    public string Kind { get; set; } = "count";

    [SugarColumn(ColumnName = "sampling_mode", Length = 16)]
    public string SamplingMode { get; set; } = "fixed";

    [SugarColumn(ColumnName = "sampling_value", Length = 18, DecimalDigits = 4)]
    public decimal SamplingValue { get; set; }

    [SugarColumn(ColumnName = "sample_qty", Length = 18, DecimalDigits = 6)]
    public decimal SampleQty { get; set; }

    [SugarColumn(ColumnName = "std_value", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? StdValue { get; set; }

    [SugarColumn(ColumnName = "upper", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? Upper { get; set; }

    [SugarColumn(ColumnName = "lower", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? Lower { get; set; }

    [SugarColumn(ColumnName = "actual_value", Length = 120, IsNullable = true)]
    public string? ActualValue { get; set; }

    [SugarColumn(ColumnName = "result", Length = 16)]
    public string Result { get; set; } = PurchaseIqcItemResults.Pending;

    [SugarColumn(ColumnName = "defect_category_id", IsNullable = true)]
    public long? DefectCategoryId { get; set; }

    [SugarColumn(ColumnName = "defect_id", IsNullable = true)]
    public long? DefectId { get; set; }

    [SugarColumn(ColumnName = "recheck_count")]
    public int RecheckCount { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

// ==================== 5. 采购入库单 (pur_receipt) ====================

[SugarTable(PurchaseTables.ReceiptHeader)]
public class WmsPurReceiptHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "receipt_date", IsNullable = true)]
    public DateTime? ReceiptDate { get; set; }

    [SugarColumn(ColumnName = "receipt_path", Length = 16, IsNullable = true)]
    public string? ReceiptPath { get; set; }
}

[SugarTable(PurchaseTables.ReceiptLine)]
public class WmsPurReceiptLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "unit_price", Length = 18, DecimalDigits = 6)]
    public decimal UnitPrice { get; set; }

    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 4)]
    public decimal Amount { get; set; }

    [SugarColumn(ColumnName = "receive_line_id", IsNullable = true)]
    public long? ReceiveLineId { get; set; }

    [SugarColumn(ColumnName = "iqc_line_id", IsNullable = true)]
    public long? IqcLineId { get; set; }

    /// <summary>标记是否已由领域扩展完成上下游链路回写，防止与 WP5 流转回写双重累加。</summary>
    [SugarColumn(ColumnName = "chain_written_back")]
    public bool ChainWrittenBack { get; set; }
}

[SugarTable(PurchaseTables.ReceiptBarcode)]
public class WmsPurReceiptBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 6. 暂收入库单 (pur_temp_receipt) ====================

[SugarTable(PurchaseTables.TempReceiptHeader)]
public class WmsPurTempReceiptHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "receipt_date", IsNullable = true)]
    public DateTime? ReceiptDate { get; set; }
}

[SugarTable(PurchaseTables.TempReceiptLine)]
public class WmsPurTempReceiptLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "receive_line_id", IsNullable = true)]
    public long? ReceiveLineId { get; set; }

    /// <summary>标记是否已由领域扩展完成上下游链路回写，防止重复累加。</summary>
    [SugarColumn(ColumnName = "chain_written_back")]
    public bool ChainWrittenBack { get; set; }
}

[SugarTable(PurchaseTables.TempReceiptBarcode)]
public class WmsPurTempReceiptBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 7. 采购退货单 (pur_return) ====================

[SugarTable(PurchaseTables.ReturnHeader)]
public class WmsPurReturnHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "return_date", IsNullable = true)]
    public DateTime? ReturnDate { get; set; }

    [SugarColumn(ColumnName = "return_reason", Length = 500, IsNullable = true)]
    public string? ReturnReason { get; set; }

    [SugarColumn(ColumnName = "is_over_return")]
    public bool IsOverReturn { get; set; }

    [SugarColumn(ColumnName = "over_return_approved")]
    public bool OverReturnApproved { get; set; }
}

[SugarTable(PurchaseTables.ReturnLine)]
public class WmsPurReturnLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "return_reason", Length = 500, IsNullable = true)]
    public string? ReturnReason { get; set; }

    [SugarColumn(ColumnName = "is_over_return")]
    public bool IsOverReturn { get; set; }

    [SugarColumn(ColumnName = "over_return_approved")]
    public bool OverReturnApproved { get; set; }

    [SugarColumn(ColumnName = "unit_price", Length = 18, DecimalDigits = 6)]
    public decimal UnitPrice { get; set; }

    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 4)]
    public decimal Amount { get; set; }
}

[SugarTable(PurchaseTables.ReturnBarcode)]
public class WmsPurReturnBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
