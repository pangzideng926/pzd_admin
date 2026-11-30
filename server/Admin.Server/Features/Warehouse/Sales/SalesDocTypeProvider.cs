using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;

namespace Admin.Server.Features.Warehouse.Sales;

/// <summary>
/// 销售仓储 3 种通用单据类型声明（Spec §12.3）：
/// 涵盖 <c>sal_order</c>、<c>sal_delivery</c>、<c>sal_return</c>。
/// </summary>
public sealed class SalesDocTypeProvider : IDocTypeDefinitionProvider
{
    public IEnumerable<DocTypeDefinition> GetDefinitions()
    {
        yield return BuildOrderDefinition();
        yield return BuildDeliveryDefinition();
        yield return BuildReturnDefinition();
    }

    private static DocTypeDefinition BuildOrderDefinition()
        => new(
            Code: SalesDocTypes.Order,
            Name: "销售订单",
            Category: DocCategory.Source,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                SalesTables.OrderHeader,
                SalesTables.OrderLine,
                SalesTables.OrderBarcode,
                typeof(WmsSalOrderHeader),
                typeof(WmsSalOrderLine),
                typeof(WmsSalOrderBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "订单数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已发货数量", IsExecutionTarget: true),
                new QtySlotSpec("returned_qty", "returned_qty", "已退货数量")
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse)
            ],
            Extensions: [],
            AutoAuditParam: null,
            NumberRule: SalesNumberRules.Order,
            DefaultNumberPattern: SalesNumberRules.DefaultOrderPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("order_date", "订单日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("delivery_date", "预计交期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("total_amount", "订单总额", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: false),
                new DocFieldSpec("auto_closed", "自动关闭", "bool", Control: "switch", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("unit_price", "单价", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("amount", "金额", "decimal", Precision: 18, Scale: 4, Control: "decimal"),
                new DocFieldSpec("delivery_date", "行交期", "datetime", Control: "date")
            ]);

    private static DocTypeDefinition BuildDeliveryDefinition()
        => new(
            Code: SalesDocTypes.Delivery,
            Name: "销售发货单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                SalesTables.DeliveryHeader,
                SalesTables.DeliveryLine,
                SalesTables.DeliveryBarcode,
                typeof(WmsSalDeliveryHeader),
                typeof(WmsSalDeliveryLine),
                typeof(WmsSalDeliveryBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "发货数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已出库数量", IsExecutionTarget: true),
                new QtySlotSpec("returned_qty", "returned_qty", "已退货数量")
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(
                    PostingMode: DocPostingMode.StockOutbound,
                    ChangeType: InventoryChangeTypes.SalesOutbound,
                    BarcodeAction: BarcodePostingActions.Issue,
                    SupportsAutoAudit: true),
                [DocAction.Unexecute] = new(ReverseOnAction: true),
                [DocAction.RevokeLine] = new(ReverseOnAction: true)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Save, SalesGateCodes.DeliveryShippableLimit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Audit, SalesGateCodes.DeliveryShippableLimit),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, SalesGateCodes.DeliveryShippableLimit),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [SalesExtensionCodes.DeliveryWriteback],
            AutoAuditParam: SalesParamKeys.DocAutoAudit,
            NumberRule: SalesNumberRules.Delivery,
            DefaultNumberPattern: SalesNumberRules.DefaultDeliveryPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("delivery_date", "发货日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("carrier", "承运商", "string", Length: 64, Control: "input"),
                new DocFieldSpec("tracking_no", "物流单号", "string", Length: 64, Control: "input", Filterable: true)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("unit_price", "单价", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("amount", "金额", "decimal", Precision: 18, Scale: 4, Control: "decimal")
            ]);

    private static DocTypeDefinition BuildReturnDefinition()
        => new(
            Code: SalesDocTypes.Return,
            Name: "销售退货单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                SalesTables.ReturnHeader,
                SalesTables.ReturnLine,
                SalesTables.ReturnBarcode,
                typeof(WmsSalReturnHeader),
                typeof(WmsSalReturnLine),
                typeof(WmsSalReturnBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "退货数量", IsTotalTarget: true),
                new QtySlotSpec("qualified_qty", "qualified_qty", "合格数量"),
                new QtySlotSpec("unqualified_qty", "unqualified_qty", "不合格数量"),
                new QtySlotSpec("executed_qty", "executed_qty", "已退货入库数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(PostingMode: DocPostingMode.None, SupportsAutoAudit: true),
                [DocAction.Unexecute] = new(ReverseOnAction: true),
                [DocAction.RevokeLine] = new(ReverseOnAction: true)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Save, SalesGateCodes.ReturnLimitAndSource),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Audit, SalesGateCodes.ReturnLimitAndSource),
                new GateBinding(DocGateStage.Audit, SalesGateCodes.ReturnInspect),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, SalesGateCodes.ReturnLimitAndSource),
                new GateBinding(DocGateStage.Execute, SalesGateCodes.ReturnInspect),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [SalesExtensionCodes.ReturnPosting],
            AutoAuditParam: null,
            NumberRule: SalesNumberRules.Return,
            DefaultNumberPattern: SalesNumberRules.DefaultReturnPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("return_date", "退货日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("return_reason", "退货原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("inspect_required", "退货需检", "bool", Control: "switch")
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("inspect_conclusion", "检验结论", "string", Length: 32, Control: "select"),
                new DocFieldSpec("unqualified_mode", "不合格处理方式", "string", Length: 32, Control: "select"),
                new DocFieldSpec("delivery_line_id", "原发货行ID", "string", Length: 32, Control: "input", Editable: false)
            ]);
}
