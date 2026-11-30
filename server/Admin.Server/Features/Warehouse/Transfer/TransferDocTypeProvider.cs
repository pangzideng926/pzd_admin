using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;

namespace Admin.Server.Features.Warehouse.Transfer;

/// <summary>
/// 调拨移库 2 种通用单据类型声明（Spec §12.5）：
/// 涵盖 <c>inv_move</c>（同仓移库单）与 <c>inv_transfer</c>（仓间调拨单）。
/// </summary>
public sealed class TransferDocTypeProvider : IDocTypeDefinitionProvider
{
    public IEnumerable<DocTypeDefinition> GetDefinitions()
    {
        yield return BuildMoveDefinition();
        yield return BuildTransferDefinition();
    }

    private static DocTypeDefinition BuildMoveDefinition()
        => new(
            Code: TransferDocTypes.Move,
            Name: "同仓移库单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                TransferTables.MoveHeader,
                TransferTables.MoveLine,
                TransferTables.MoveBarcode,
                typeof(WmsMoveHeader),
                typeof(WmsMoveLine),
                typeof(WmsMoveBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "移库数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已移库数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(
                    PostingMode: DocPostingMode.StockMove,
                    ChangeType: InventoryChangeTypes.MoveOut,
                    BarcodeAction: BarcodePostingActions.Move,
                    SupportsAutoAudit: true,
                    AutoCloseOnComplete: true),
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
                new GateBinding(DocGateStage.Save, DocumentGateCodes.SameWarehouseOnly),
                new GateBinding(DocGateStage.Save, TransferGateCodes.MoveDiffLocation),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.SameWarehouseOnly),
                new GateBinding(DocGateStage.Audit, TransferGateCodes.MoveDiffLocation),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.SameWarehouseOnly),
                new GateBinding(DocGateStage.Execute, TransferGateCodes.MoveDiffLocation),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [],
            AutoAuditParam: TransferParamKeys.DocAutoAudit,
            NumberRule: TransferNumberRules.Move,
            DefaultNumberPattern: TransferNumberRules.DefaultMovePattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("move_date", "移库日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("move_reason", "移库原因", "string", Length: 500, Control: "textarea")
            ],
            ExtraLineFields: []);

    private static DocTypeDefinition BuildTransferDefinition()
        => new(
            Code: TransferDocTypes.Transfer,
            Name: "仓间调拨单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                TransferTables.TransferHeader,
                TransferTables.TransferLine,
                TransferTables.TransferBarcode,
                typeof(WmsTransferHeader),
                typeof(WmsTransferLine),
                typeof(WmsTransferBarcode)),
            States: StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "调拨数量", IsTotalTarget: true),
                new QtySlotSpec("out_qty", "out_qty", "已调出数量"),
                new QtySlotSpec("in_qty", "in_qty", "已调入数量"),
                new QtySlotSpec("executed_qty", "executed_qty", "已执行数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Unaudit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(PostingMode: DocPostingMode.None, AutoCloseOnComplete: true)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.DiffWarehouseRequired),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.DiffWarehouseRequired),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.StockAvailableWarnOnAudit),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.BarcodeMatchesLine),
                new GateBinding(DocGateStage.Unaudit, TransferGateCodes.TrfUnauditGuard),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.DiffWarehouseRequired),
                new GateBinding(DocGateStage.Execute, TransferGateCodes.TrfReceiverConfirm),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.LotRequired),
                new GateBinding(DocGateStage.Scan, DocumentGateCodes.BarcodeMatchesLine)
            ],
            Extensions: [TransferExtensionCodes.TransferLifecycle],
            AutoAuditParam: null,
            NumberRule: TransferNumberRules.Transfer,
            DefaultNumberPattern: TransferNumberRules.DefaultTransferPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("to_warehouse_id", "调入仓库", "string", Length: 32, Control: "lookup", Filterable: true),
                new DocFieldSpec("transfer_date", "调拨日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("receiver_user_id", "调入接收人", "string", Length: 32, Control: "lookup", Filterable: true),
                new DocFieldSpec("receiver_role_id", "调入接收角色", "string", Length: 32, Control: "input", Filterable: true),
                new DocFieldSpec("transfer_status", "调拨状态", "string", Length: 32, Control: "select", Editable: false, Filterable: true),
                new DocFieldSpec("out_posting_id", "调出过账ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("in_posting_id", "调入过账ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("short_reason", "少收差异原因", "string", Length: 500, Control: "textarea")
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("out_qty", "已调出数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("in_qty", "已调入数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("short_reason", "少收差异原因", "string", Length: 500, Control: "input")
            ]);
}
