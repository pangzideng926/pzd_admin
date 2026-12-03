using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;

namespace Admin.Server.Features.Warehouse.Purchase;

/// <summary>
/// 采购收发 7 种通用单据类型声明（Spec §12.1 &amp; §12.2）：
/// 涵盖 <c>pur_order</c>、<c>pur_delivery</c>、<c>pur_receive</c>、<c>pur_iqc</c>、
/// <c>pur_receipt</c>、<c>pur_temp_receipt</c>、<c>pur_return</c>。
/// </summary>
public sealed class PurchaseDocTypeProvider : IDocTypeDefinitionProvider
{
    public IEnumerable<DocTypeDefinition> GetDefinitions()
    {
        yield return BuildOrderDefinition();
        yield return BuildDeliveryDefinition();
        yield return BuildReceiveDefinition();
        yield return BuildIqcDefinition();
        yield return BuildReceiptDefinition();
        yield return BuildTempReceiptDefinition();
        yield return BuildReturnDefinition();
    }

    private static DocTypeDefinition BuildOrderDefinition()
    {
        var baseStates = StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit);
        var transitions = new Dictionary<DocAction, StateTransitionRule>(baseStates.Transitions)
        {
            // 允许已审核单据进入 Save 阶段以由 gate.pur_order_audited_readonly 执行字段级只读保护与友好中文提示
            [DocAction.Save] = new([DocStatuses.Draft, DocStatuses.Audited], TargetStatus: null)
        };

        return new DocTypeDefinition(
            Code: PurchaseDocTypes.Order,
            Name: "采购订单",
            Category: DocCategory.Source,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.OrderHeader,
                PurchaseTables.OrderLine,
                PurchaseTables.OrderBarcode,
                typeof(WmsPurOrderHeader),
                typeof(WmsPurOrderLine),
                typeof(WmsPurOrderBarcode)),
            States: new StateMachineSpec(transitions),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "订单数量", IsTotalTarget: true),
                new QtySlotSpec("received_qty", "received_qty", "已收货数量"),
                new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true),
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
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.OrderAuditedReadonly),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.OrderSupplierNotSuspended)
            ],
            Extensions: [],
            AutoAuditParam: null,
            NumberRule: PurchaseNumberRules.Order,
            DefaultNumberPattern: PurchaseNumberRules.DefaultOrderPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("order_date", "订单日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("delivery_date", "预计交期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("total_amount", "订单总额", "decimal", Precision: 18, Scale: 4, Control: "decimal", Editable: false),
                new DocFieldSpec("tax_rate", "税率(%)", "decimal", Precision: 8, Scale: 4, Control: "decimal"),
                new DocFieldSpec("currency", "币种", "string", Length: 16, Control: "input"),
                new DocFieldSpec("contact_name", "联系人", "string", Length: 64, Control: "input"),
                new DocFieldSpec("contact_phone", "联系电话", "string", Length: 32, Control: "input"),
                new DocFieldSpec("auto_closed", "自动关闭", "bool", Control: "switch", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("unit_price", "单价", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("tax_rate", "税率(%)", "decimal", Precision: 8, Scale: 4, Control: "decimal"),
                new DocFieldSpec("tax_amount", "税额", "decimal", Precision: 18, Scale: 4, Control: "decimal"),
                new DocFieldSpec("amount", "金额", "decimal", Precision: 18, Scale: 4, Control: "decimal"),
                new DocFieldSpec("delivery_date", "行交期", "datetime", Control: "date")
            ]);
    }

    private static DocTypeDefinition BuildDeliveryDefinition()
        => new(
            Code: PurchaseDocTypes.Delivery,
            Name: "采购送货单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.DeliveryHeader,
                PurchaseTables.DeliveryLine,
                PurchaseTables.DeliveryBarcode,
                typeof(WmsPurDeliveryHeader),
                typeof(WmsPurDeliveryLine),
                typeof(WmsPurDeliveryBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "送货数量", IsTotalTarget: true),
                new QtySlotSpec("received_qty", "received_qty", "已暂收数量"),
                new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true)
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
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.OverReceiptCheck),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.OverReceiptCheck),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission)
            ],
            Extensions: [],
            AutoAuditParam: null,
            NumberRule: PurchaseNumberRules.Delivery,
            DefaultNumberPattern: PurchaseNumberRules.DefaultDeliveryPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("delivery_date", "送货日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("carrier", "承运商", "string", Length: 64, Control: "input"),
                new DocFieldSpec("tracking_no", "物流单号", "string", Length: 64, Control: "input", Filterable: true)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("produce_date", "生产日期", "datetime", Control: "date"),
                new DocFieldSpec("expire_date", "有效期至", "datetime", Control: "date")
            ]);

    private static DocTypeDefinition BuildReceiveDefinition()
        => new(
            Code: PurchaseDocTypes.Receive,
            Name: "采购暂收单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.ReceiveHeader,
                PurchaseTables.ReceiveLine,
                PurchaseTables.ReceiveBarcode,
                typeof(WmsPurReceiveHeader),
                typeof(WmsPurReceiveLine),
                typeof(WmsPurReceiveBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "暂收数量", IsTotalTarget: true),
                new QtySlotSpec("received_qty", "received_qty", "已暂收数量"),
                new QtySlotSpec("qualified_qty", "qualified_qty", "合格数量"),
                new QtySlotSpec("unqualified_qty", "unqualified_qty", "不合格数量"),
                new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(
                    PostingMode: DocPostingMode.BarcodeOnly,
                    BarcodeAction: BarcodePostingActions.Receive,
                    BarcodeFlowStatus: BarcodeFlowStatuses.Received,
                    SupportsAutoAudit: true),
                [DocAction.Unaudit] = new(ReverseOnAction: true)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.OverReceiptCheck),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.OverReceiptCheck),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [PurchaseExtensionCodes.ReceiveAutoIqc],
            AutoAuditParam: null,
            NumberRule: PurchaseNumberRules.Receive,
            DefaultNumberPattern: PurchaseNumberRules.DefaultReceivePattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("receive_date", "暂收日期", "datetime", Control: "date", Filterable: true, Sortable: true)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("has_iqc", "已生检验单", "bool", Control: "switch", Editable: false),
                new DocFieldSpec("iqc_id", "检验单ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("iqc_line_id", "检验单行ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("iqc_conclusion", "检验结论", "string", Length: 32, Control: "input", Editable: false)
            ]);

    private static DocTypeDefinition BuildIqcDefinition()
        => new(
            Code: PurchaseDocTypes.Iqc,
            Name: "来料检验单",
            Category: DocCategory.Quality,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.IqcHeader,
                PurchaseTables.IqcLine,
                PurchaseTables.IqcBarcode,
                typeof(WmsPurIqcHeader),
                typeof(WmsPurIqcLine),
                typeof(WmsPurIqcBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "报检数量", IsTotalTarget: true),
                new QtySlotSpec("qualified_qty", "qualified_qty", "合格数量"),
                new QtySlotSpec("unqualified_qty", "unqualified_qty", "不合格数量"),
                new QtySlotSpec("executed_qty", "executed_qty", "已检验入库数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Unaudit] = new(PostingMode: DocPostingMode.None)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.IqcQtyAndRecheck),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.IqcQtyAndRecheck),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission)
            ],
            Extensions: [PurchaseExtensionCodes.IqcSyncReceive],
            AutoAuditParam: null,
            NumberRule: PurchaseNumberRules.Iqc,
            DefaultNumberPattern: PurchaseNumberRules.DefaultIqcPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("inspect_date", "检验日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("inspector_id", "检验员", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("receive_id", "暂收单ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("recheck_count", "复检次数", "int", Control: "int"),
                new DocFieldSpec("conclusion", "检验结论", "string", Length: 32, Control: "select", Filterable: true),
                new DocFieldSpec("defect_category_id", "不良分类", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("defect_id", "不良项", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("defect_desc", "不良说明", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("inspect_plan_id", "检验方案ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("inspect_plan_code", "检验方案编码", "string", Length: 64, Control: "input", Editable: false, Filterable: true),
                new DocFieldSpec("inspect_plan_version", "检验方案版本", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("sampling_mode", "抽样方式", "string", Length: 16, Control: "input", Editable: false),
                new DocFieldSpec("sample_qty", "应抽样数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("aql_code_letter", "样本量字码", "string", Length: 8, Control: "input", Editable: false),
                new DocFieldSpec("aql_ac", "接收数Ac", "int", Control: "int", Editable: false),
                new DocFieldSpec("aql_re", "拒收数Re", "int", Control: "int", Editable: false),
                new DocFieldSpec("aql_severity", "检验严格度", "string", Length: 16, Control: "input", Editable: false),
                new DocFieldSpec("nc_id", "质量异常单ID", "string", Length: 32, Control: "input", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("receive_id", "暂收单ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("receive_line_id", "暂收行ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("inspect_qty", "抽检数量", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("recheck_count", "复检次数", "int", Control: "int"),
                new DocFieldSpec("conclusion", "检验结论", "string", Length: 32, Control: "select", Editable: false),
                new DocFieldSpec("defect_category_id", "不良分类", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("defect_id", "不良项", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("defect_desc", "不良说明", "string", Length: 500, Control: "input")
            ]);

    private static DocTypeDefinition BuildReceiptDefinition()
        => new(
            Code: PurchaseDocTypes.Receipt,
            Name: "采购入库单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.ReceiptHeader,
                PurchaseTables.ReceiptLine,
                PurchaseTables.ReceiptBarcode,
                typeof(WmsPurReceiptHeader),
                typeof(WmsPurReceiptLine),
                typeof(WmsPurReceiptBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "入库数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true),
                new QtySlotSpec("returned_qty", "returned_qty", "已退货数量")
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(
                    PostingMode: DocPostingMode.StockInbound,
                    ChangeType: InventoryChangeTypes.PurchaseInbound,
                    BarcodeAction: BarcodePostingActions.Putaway,
                    SupportsAutoAudit: true),
                [DocAction.Unaudit] = new(ReverseOnAction: true),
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
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.InspectModePath),
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.OverReceiptCheck),
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.ReceiptLimitAndPool),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.InspectModePath),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.OverReceiptCheck),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.ReceiptLimitAndPool),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [PurchaseExtensionCodes.ReceiptChainWriteback],
            AutoAuditParam: PurchaseParamKeys.DocAutoAudit,
            NumberRule: PurchaseNumberRules.Receipt,
            DefaultNumberPattern: PurchaseNumberRules.DefaultReceiptPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("receipt_date", "入库日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("receipt_path", "收货路径", "string", Length: 16, Control: "input", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("unit_price", "单价", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("amount", "金额", "decimal", Precision: 18, Scale: 4, Control: "decimal"),
                new DocFieldSpec("receive_line_id", "暂收行ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("iqc_line_id", "检验行ID", "string", Length: 32, Control: "input", Editable: false)
            ]);

    private static DocTypeDefinition BuildTempReceiptDefinition()
        => new(
            Code: PurchaseDocTypes.TempReceipt,
            Name: "暂收入库单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.TempReceiptHeader,
                PurchaseTables.TempReceiptLine,
                PurchaseTables.TempReceiptBarcode,
                typeof(WmsPurTempReceiptHeader),
                typeof(WmsPurTempReceiptLine),
                typeof(WmsPurTempReceiptBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "入库数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true),
                new QtySlotSpec("returned_qty", "returned_qty", "已退货数量")
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(
                    PostingMode: DocPostingMode.StockInbound,
                    ChangeType: InventoryChangeTypes.TempReceiveInbound,
                    BarcodeAction: BarcodePostingActions.Putaway,
                    SupportsAutoAudit: true),
                [DocAction.Unaudit] = new(ReverseOnAction: true),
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
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.TempReceiptNoIqc),
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.ReceiptLimitAndPool),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.TempReceiptNoIqc),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.ReceiptLimitAndPool),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [PurchaseExtensionCodes.ReceiptChainWriteback],
            AutoAuditParam: PurchaseParamKeys.DocAutoAudit,
            NumberRule: PurchaseNumberRules.TempReceipt,
            DefaultNumberPattern: PurchaseNumberRules.DefaultTempReceiptPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("receipt_date", "入库日期", "datetime", Control: "date", Filterable: true, Sortable: true)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("receive_line_id", "暂收行ID", "string", Length: 32, Control: "input", Editable: false)
            ]);

    private static DocTypeDefinition BuildReturnDefinition()
    {
        var transitions = new Dictionary<DocAction, StateTransitionRule>(StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit).Transitions);
        transitions.Remove(DocAction.Execute);
        transitions.Remove(DocAction.Unexecute);

        return new(
            Code: PurchaseDocTypes.Return,
            Name: "采购退货单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                PurchaseTables.ReturnHeader,
                PurchaseTables.ReturnLine,
                PurchaseTables.ReturnBarcode,
                typeof(WmsPurReturnHeader),
                typeof(WmsPurReturnLine),
                typeof(WmsPurReturnBarcode)),
            States: new StateMachineSpec(transitions),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "退货数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已退货数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(
                    PostingMode: DocPostingMode.StockOutbound,
                    ChangeType: InventoryChangeTypes.PurchaseReturnOutbound,
                    AllowedLockReasons: [InventoryLockReasons.QcUnqualified],
                    BarcodeAction: BarcodePostingActions.Issue,
                    SupportsAutoAudit: true),
                [DocAction.Unaudit] = new(ReverseOnAction: true),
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
                new GateBinding(DocGateStage.Save, PurchaseGateCodes.ReturnLimit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Audit, PurchaseGateCodes.ReturnLimit),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [PurchaseExtensionCodes.ReturnWriteback],
            AutoAuditParam: null,
            NumberRule: PurchaseNumberRules.Return,
            DefaultNumberPattern: PurchaseNumberRules.DefaultReturnPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("return_date", "退货日期", "datetime", Control: "date", Filterable: true, Sortable: true),
                new DocFieldSpec("return_reason", "退货原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("is_over_return", "是否超退", "bool", Control: "switch"),
                new DocFieldSpec("over_return_approved", "超退审批", "bool", Control: "switch")
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("return_reason", "退货原因", "string", Length: 500, Control: "input"),
                new DocFieldSpec("is_over_return", "是否超退", "bool", Control: "switch"),
                new DocFieldSpec("over_return_approved", "超退审批", "bool", Control: "switch"),
                new DocFieldSpec("unit_price", "单价", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("amount", "金额", "decimal", Precision: 18, Scale: 4, Control: "decimal")
            ]);
    }
}
