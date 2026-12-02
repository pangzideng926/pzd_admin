using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;

namespace Admin.Server.Features.Warehouse.OtherScrap;

/// <summary>
/// 其他出入库与报废 5 种通用单据类型声明（Spec §12.4）：
/// 涵盖 <c>oth_in_apply</c>、<c>oth_in</c>、<c>oth_out_apply</c>、<c>oth_out</c>、<c>inv_scrap</c>。
/// </summary>
public sealed class OtherScrapDocTypeProvider : IDocTypeDefinitionProvider
{
    public IEnumerable<DocTypeDefinition> GetDefinitions()
    {
        yield return BuildOthInApplyDefinition();
        yield return BuildOthInDefinition();
        yield return BuildOthOutApplyDefinition();
        yield return BuildOthOutDefinition();
        yield return BuildScrapDefinition();
    }

    private static DocTypeDefinition BuildOthInApplyDefinition()
        => new(
            Code: OtherScrapDocTypes.OthInApply,
            Name: "其他入库申请单",
            Category: DocCategory.Source,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                OtherScrapTables.OthInApplyHeader,
                OtherScrapTables.OthInApplyLine,
                OtherScrapTables.OthInApplyBarcode,
                typeof(WmsOthInApplyHeader),
                typeof(WmsOthInApplyLine),
                typeof(WmsOthInApplyBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "申请数量", IsTotalTarget: true),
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
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse)
            ],
            Extensions: [],
            AutoAuditParam: null,
            NumberRule: OtherScrapNumberRules.OthInApply,
            DefaultNumberPattern: OtherScrapNumberRules.DefaultOthInApplyPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("apply_date", "申请日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("biz_reason", "业务原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("dept_id", "申请部门", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("auto_closed", "自动关闭", "bool", Control: "switch", Editable: false)
            ]);

    private static DocTypeDefinition BuildOthInDefinition()
        => new(
            Code: OtherScrapDocTypes.OthIn,
            Name: "其他入库单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                OtherScrapTables.OthInHeader,
                OtherScrapTables.OthInLine,
                OtherScrapTables.OthInBarcode,
                typeof(WmsOthInHeader),
                typeof(WmsOthInLine),
                typeof(WmsOthInBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "入库数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已入库数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(
                    PostingMode: DocPostingMode.StockInbound,
                    ChangeType: InventoryChangeTypes.OtherInbound,
                    BarcodeAction: BarcodePostingActions.Putaway,
                    SupportsAutoAudit: true),
                [DocAction.Execute] = new(
                    PostingMode: DocPostingMode.StockInbound,
                    ChangeType: InventoryChangeTypes.OtherInbound,
                    BarcodeAction: BarcodePostingActions.Putaway),
                [DocAction.Unaudit] = new(ReverseOnAction: true),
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
                new GateBinding(DocGateStage.Save, OtherScrapGateCodes.OthApplyLimit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, OtherScrapGateCodes.OthApplyLimit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, OtherScrapGateCodes.OthApplyLimit),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [OtherScrapExtensionCodes.OthApplyWriteback],
            AutoAuditParam: OtherScrapParamKeys.DocAutoAudit,
            NumberRule: OtherScrapNumberRules.OthIn,
            DefaultNumberPattern: OtherScrapNumberRules.DefaultOthInPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("biz_date", "入库日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("biz_reason", "入库原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("dept_id", "业务部门", "string", Length: 32, Control: "lookup")
            ]);

    private static DocTypeDefinition BuildOthOutApplyDefinition()
        => new(
            Code: OtherScrapDocTypes.OthOutApply,
            Name: "其他出库申请单",
            Category: DocCategory.Source,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                OtherScrapTables.OthOutApplyHeader,
                OtherScrapTables.OthOutApplyLine,
                OtherScrapTables.OthOutApplyBarcode,
                typeof(WmsOthOutApplyHeader),
                typeof(WmsOthOutApplyLine),
                typeof(WmsOthOutApplyBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "申请数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已出库数量", IsExecutionTarget: true)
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
            NumberRule: OtherScrapNumberRules.OthOutApply,
            DefaultNumberPattern: OtherScrapNumberRules.DefaultOthOutApplyPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("apply_date", "申请日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("biz_reason", "业务原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("dept_id", "申请部门", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("auto_closed", "自动关闭", "bool", Control: "switch", Editable: false)
            ]);

    private static DocTypeDefinition BuildOthOutDefinition()
        => new(
            Code: OtherScrapDocTypes.OthOut,
            Name: "其他出库单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                OtherScrapTables.OthOutHeader,
                OtherScrapTables.OthOutLine,
                OtherScrapTables.OthOutBarcode,
                typeof(WmsOthOutHeader),
                typeof(WmsOthOutLine),
                typeof(WmsOthOutBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "出库数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已出库数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(
                    PostingMode: DocPostingMode.StockOutbound,
                    ChangeType: InventoryChangeTypes.OtherOutbound,
                    BarcodeAction: BarcodePostingActions.Issue,
                    SupportsAutoAudit: true),
                [DocAction.Unaudit] = new(ReverseOnAction: true),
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
                new GateBinding(DocGateStage.Save, OtherScrapGateCodes.OthApplyLimit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                new GateBinding(DocGateStage.Audit, OtherScrapGateCodes.OthApplyLimit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, OtherScrapGateCodes.OthApplyLimit),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [OtherScrapExtensionCodes.OthApplyWriteback],
            AutoAuditParam: OtherScrapParamKeys.DocAutoAudit,
            NumberRule: OtherScrapNumberRules.OthOut,
            DefaultNumberPattern: OtherScrapNumberRules.DefaultOthOutPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("biz_date", "出库日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("biz_reason", "出库原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("dept_id", "领用部门", "string", Length: 32, Control: "lookup")
            ]);

    private static DocTypeDefinition BuildScrapDefinition()
        => new(
            Code: OtherScrapDocTypes.Scrap,
            Name: "报废单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                OtherScrapTables.ScrapHeader,
                OtherScrapTables.ScrapLine,
                OtherScrapTables.ScrapBarcode,
                typeof(WmsScrapHeader),
                typeof(WmsScrapLine),
                typeof(WmsScrapBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "报废数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已处置数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(PostingMode: DocPostingMode.None, SupportsAutoAudit: true),
                [DocAction.Unexecute] = new(PostingMode: DocPostingMode.None),
                [DocAction.Unaudit] = new(PostingMode: DocPostingMode.None)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Save, OtherScrapGateCodes.ScrapValidate),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, OtherScrapGateCodes.ScrapValidate),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.NoSourcePermission),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, OtherScrapGateCodes.ScrapValidate),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [OtherScrapExtensionCodes.ScrapLifecycle],
            AutoAuditParam: null,
            NumberRule: OtherScrapNumberRules.Scrap,
            DefaultNumberPattern: OtherScrapNumberRules.DefaultScrapPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("to_warehouse_id", "目标仓库", "string", Length: 32, Control: "lookup", Filterable: true),
                new DocFieldSpec("scrap_date", "报废日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("scrap_type", "报废类型", "string", Length: 32, Control: "select", Required: true, Filterable: true),
                new DocFieldSpec("scrap_reason", "报废原因", "string", Length: 500, Control: "textarea"),
                new DocFieldSpec("dept_id", "责任部门", "string", Length: 32, Control: "lookup"),
                new DocFieldSpec("disposal_mode", "处置方式", "string", Length: 32, Control: "select", Required: true, Filterable: true),
                new DocFieldSpec("lock_posting_id", "锁定过账ID", "string", Length: 32, Control: "input", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("scrap_reason", "报废原因", "string", Length: 500, Control: "input")
            ]);
}
