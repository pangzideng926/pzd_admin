using Admin.Server.Features.Documents.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Sales.Entities;

// ==================== 1. 销售订单 (sal_order) ====================

[SugarTable(SalesTables.OrderHeader)]
public class WmsSalOrderHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "order_date", IsNullable = true)]
    public DateTime? OrderDate { get; set; }

    [SugarColumn(ColumnName = "delivery_date", IsNullable = true)]
    public DateTime? DeliveryDate { get; set; }

    [SugarColumn(ColumnName = "total_amount", Length = 18, DecimalDigits = 4)]
    public decimal TotalAmount { get; set; }

    /// <summary>标记订单是否因所有行发完而自动关闭（用于反执行/撤销时精确恢复为 Audited）。</summary>
    [SugarColumn(ColumnName = "auto_closed")]
    public bool AutoClosed { get; set; }
}

[SugarTable(SalesTables.OrderLine)]
public class WmsSalOrderLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "unit_price", Length = 18, DecimalDigits = 6)]
    public decimal UnitPrice { get; set; }

    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 4)]
    public decimal Amount { get; set; }

    [SugarColumn(ColumnName = "delivery_date", IsNullable = true)]
    public DateTime? DeliveryDate { get; set; }
}

[SugarTable(SalesTables.OrderBarcode)]
public class WmsSalOrderBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 2. 销售发货单 (sal_delivery) ====================

[SugarTable(SalesTables.DeliveryHeader)]
public class WmsSalDeliveryHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "delivery_date", IsNullable = true)]
    public DateTime? DeliveryDate { get; set; }

    [SugarColumn(ColumnName = "carrier", Length = 64, IsNullable = true)]
    public string? Carrier { get; set; }

    [SugarColumn(ColumnName = "tracking_no", Length = 64, IsNullable = true)]
    public string? TrackingNo { get; set; }
}

[SugarTable(SalesTables.DeliveryLine)]
public class WmsSalDeliveryLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "unit_price", Length = 18, DecimalDigits = 6)]
    public decimal UnitPrice { get; set; }

    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 4)]
    public decimal Amount { get; set; }

    /// <summary>标记是否已由领域扩展完成上游订单链路回写。</summary>
    [SugarColumn(ColumnName = "chain_written_back")]
    public bool ChainWrittenBack { get; set; }
}

[SugarTable(SalesTables.DeliveryBarcode)]
public class WmsSalDeliveryBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 3. 销售退货单 (sal_return) ====================

[SugarTable(SalesTables.ReturnHeader)]
public class WmsSalReturnHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "return_date", IsNullable = true)]
    public DateTime? ReturnDate { get; set; }

    [SugarColumn(ColumnName = "return_reason", Length = 500, IsNullable = true)]
    public string? ReturnReason { get; set; }

    [SugarColumn(ColumnName = "inspect_required")]
    public bool InspectRequired { get; set; }
}

[SugarTable(SalesTables.ReturnLine)]
public class WmsSalReturnLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "inspect_conclusion", Length = 32, IsNullable = true)]
    public string? InspectConclusion { get; set; } = SalesReturnInspectConclusions.Pending;

    [SugarColumn(ColumnName = "unqualified_mode", Length = 32, IsNullable = true)]
    public string? UnqualifiedMode { get; set; } = SalesReturnUnqualifiedModes.Lock;

    [SugarColumn(ColumnName = "delivery_line_id", IsNullable = true)]
    public long? DeliveryLineId { get; set; }

    /// <summary>标记是否已由领域扩展完成上游发货/订单链路回写。</summary>
    [SugarColumn(ColumnName = "chain_written_back")]
    public bool ChainWrittenBack { get; set; }
}

[SugarTable(SalesTables.ReturnBarcode)]
public class WmsSalReturnBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
