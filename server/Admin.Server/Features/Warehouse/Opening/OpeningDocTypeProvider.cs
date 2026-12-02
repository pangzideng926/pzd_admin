using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Warehouse.Opening.Entities;

namespace Admin.Server.Features.Warehouse.Opening;

/// <summary>
/// 专用期初库存单（<c>inv_opening</c>）单据类型声明。
/// 审核时直接通过库存内核记入 <c>opening_inbound</c>，不再借用 <c>oth_in</c>。
/// </summary>
public sealed class OpeningDocTypeProvider : IDocTypeDefinitionProvider
{
    public IEnumerable<DocTypeDefinition> GetDefinitions()
    {
        yield return new DocTypeDefinition(
            Code: OpeningDocTypes.Opening,
            Name: "期初库存单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                OpeningTables.OpeningHeader,
                OpeningTables.OpeningLine,
                OpeningTables.OpeningBarcode,
                typeof(WmsOpeningHeader),
                typeof(WmsOpeningLine),
                typeof(WmsOpeningBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "期初数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已入账数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(
                    PostingMode: DocPostingMode.StockInbound,
                    ChangeType: InventoryChangeTypes.OpeningInbound,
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
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [],
            AutoAuditParam: OpeningParamKeys.DocAutoAudit,
            NumberRule: OpeningNumberRules.Opening,
            DefaultNumberPattern: OpeningNumberRules.DefaultOpeningPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("opening_date", "期初日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("opening_batch", "期初批次", "string", Length: 64, Control: "input", Filterable: true)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("produce_date", "生产日期", "datetime", Control: "datetime"),
                new DocFieldSpec("expire_date", "有效期", "datetime", Control: "datetime")
            ]);
    }
}
