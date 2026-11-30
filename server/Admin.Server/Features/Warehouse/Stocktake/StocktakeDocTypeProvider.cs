using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Warehouse.Stocktake.Entities;

namespace Admin.Server.Features.Warehouse.Stocktake;

/// <summary>
/// 盘点管理 3 种通用单据类型声明（Spec §12.6）：
/// 涵盖 <c>stk_plan</c>（盘点计划单）、<c>stk_diff</c>（盘点差异单）、<c>stk_adjust</c>（盘点调整单）。
/// </summary>
public sealed class StocktakeDocTypeProvider : IDocTypeDefinitionProvider
{
    public IEnumerable<DocTypeDefinition> GetDefinitions()
    {
        yield return BuildPlanDefinition();
        yield return BuildDiffDefinition();
        yield return BuildAdjustDefinition();
    }

    private static DocTypeDefinition BuildPlanDefinition()
    {
        var baseStates = StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit);
        var transitions = new Dictionary<DocAction, StateTransitionRule>(baseStates.Transitions)
        {
            // 允许已下发（Audited）盘点单继续保存录入初盘/复盘数量
            [DocAction.Save] = new([DocStatuses.Draft, DocStatuses.Audited], TargetStatus: null)
        };
        transitions.Remove(DocAction.Unexecute);
        transitions.Remove(DocAction.RevokeLine);

        return new DocTypeDefinition(
            Code: StocktakeDocTypes.Plan,
            Name: "盘点计划单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                StocktakeTables.PlanHeader,
                StocktakeTables.PlanLine,
                StocktakeTables.PlanBarcode,
                typeof(WmsStkPlanHeader),
                typeof(WmsStkPlanLine),
                typeof(WmsStkPlanBarcode)),
            States: new StateMachineSpec(transitions),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "账面数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已执行数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Execute] = new(PostingMode: DocPostingMode.None),
                [DocAction.Unaudit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Close] = new(PostingMode: DocPostingMode.None)
            },
            Gates:
            [
                // Save/Confirm/Audit 允许空行（Audit 下发时自动生成 inv_balance 账面快照）；Execute 提交盘点时校验 LinesNotEmpty
                new GateBinding(DocGateStage.Save, StocktakeGateCodes.PlanValidate),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, StocktakeGateCodes.PlanValidate),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Execute, StocktakeGateCodes.PlanValidate),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse)
            ],
            Extensions: [StocktakeExtensionCodes.PlanLifecycle],
            AutoAuditParam: null,
            NumberRule: StocktakeNumberRules.Plan,
            DefaultNumberPattern: StocktakeNumberRules.DefaultPlanPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("scope", "盘点范围", "string", Length: 16, Control: "select", Required: true, Filterable: true),
                new DocFieldSpec("freeze_enabled", "启用盘点冻结", "bool", Control: "switch"),
                new DocFieldSpec("location_ids_json", "盘点库位", "text", Control: "multiSelect"),
                new DocFieldSpec("plan_date", "计划盘点日期", "datetime", Control: "datetime", Filterable: true, Sortable: true),
                new DocFieldSpec("snapshot_at", "账面快照时间", "datetime", Control: "datetime", Editable: false),
                new DocFieldSpec("diff_doc_id", "差异单ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("is_frozen", "是否已冻结", "bool", Control: "switch", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("book_qty", "账面数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("first_count_qty", "初盘数量", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("recount_qty", "复盘数量", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("final_count_qty", "终盘数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("diff_qty", "差异数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false)
            ]);
    }

    private static DocTypeDefinition BuildDiffDefinition()
    {
        var baseStates = StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit);
        var transitions = new Dictionary<DocAction, StateTransitionRule>(baseStates.Transitions);
        transitions.Remove(DocAction.Execute);
        transitions.Remove(DocAction.Unexecute);
        transitions.Remove(DocAction.RevokeLine);

        return new DocTypeDefinition(
            Code: StocktakeDocTypes.Diff,
            Name: "盘点差异单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                StocktakeTables.DiffHeader,
                StocktakeTables.DiffLine,
                StocktakeTables.DiffBarcode,
                typeof(WmsStkDiffHeader),
                typeof(WmsStkDiffLine),
                typeof(WmsStkDiffBarcode)),
            States: new StateMachineSpec(transitions),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "差异数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已调整数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                [DocAction.Unaudit] = new(PostingMode: DocPostingMode.None)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, StocktakeGateCodes.DiffAuditValidate),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse)
            ],
            Extensions: [StocktakeExtensionCodes.DiffToAdjust],
            AutoAuditParam: null,
            NumberRule: StocktakeNumberRules.Diff,
            DefaultNumberPattern: StocktakeNumberRules.DefaultDiffPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("stocktake_id", "盘点计划单ID", "string", Length: 32, Control: "input", Editable: false, Filterable: true),
                new DocFieldSpec("stocktake_no", "盘点计划单号", "string", Length: 64, Control: "input", Editable: false, Filterable: true),
                new DocFieldSpec("recount_threshold", "复盘差异阈值", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("has_recount_required", "存在需复盘项", "bool", Control: "switch", Editable: false, Filterable: true),
                new DocFieldSpec("adjust_doc_id", "调整单ID", "string", Length: 32, Control: "input", Editable: false)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("book_qty", "账面数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("first_count_qty", "初盘数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("recount_qty", "复盘数量", "decimal", Precision: 18, Scale: 6, Control: "decimal"),
                new DocFieldSpec("final_count_qty", "终盘数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("diff_qty", "差异数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false),
                new DocFieldSpec("diff_type", "差异类型", "string", Length: 16, Control: "select", Editable: false),
                new DocFieldSpec("recount_required", "需复盘", "bool", Control: "switch", Editable: false),
                new DocFieldSpec("diff_reason", "差异原因", "string", Length: 500, Control: "input")
            ]);
    }

    private static DocTypeDefinition BuildAdjustDefinition()
    {
        var baseStates = StateMachineSpec.CreateDefault(DocAuditMode.ConfirmAudit);
        var transitions = new Dictionary<DocAction, StateTransitionRule>(baseStates.Transitions);
        transitions.Remove(DocAction.RevokeLine);

        return new DocTypeDefinition(
            Code: StocktakeDocTypes.Adjust,
            Name: "盘点调整单",
            Category: DocCategory.Business,
            AuditMode: DocAuditMode.ConfirmAudit,
            Tables: new DocTables(
                StocktakeTables.AdjustHeader,
                StocktakeTables.AdjustLine,
                StocktakeTables.AdjustBarcode,
                typeof(WmsStkAdjustHeader),
                typeof(WmsStkAdjustLine),
                typeof(WmsStkAdjustBarcode)),
            States: new StateMachineSpec(transitions),
            Slots:
            [
                new QtySlotSpec("qty", "qty", "调整数量", IsTotalTarget: true),
                new QtySlotSpec("executed_qty", "executed_qty", "已调整数量", IsExecutionTarget: true)
            ],
            Execution: new Dictionary<DocAction, ExecutionSpec>
            {
                [DocAction.Audit] = new(PostingMode: DocPostingMode.None),
                // 盘盈/盘亏混合指令由 StocktakeAdjustPostingExtension 凭 AllowedStocktakeId 原子过账与冲销
                [DocAction.Execute] = new(PostingMode: DocPostingMode.None),
                [DocAction.Unexecute] = new(PostingMode: DocPostingMode.None)
            },
            Gates:
            [
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Save, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Save, StocktakeGateCodes.AdjustValidate),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Audit, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Audit, StocktakeGateCodes.AdjustValidate),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LinesNotEmpty),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.MaterialEnabled),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.UomPrecision),
                new GateBinding(DocGateStage.Execute, DocumentGateCodes.LocationBelongsToWarehouse),
                new GateBinding(DocGateStage.Execute, StocktakeGateCodes.AdjustValidate)
            ],
            Extensions: [StocktakeExtensionCodes.AdjustPosting],
            AutoAuditParam: null,
            NumberRule: StocktakeNumberRules.Adjust,
            DefaultNumberPattern: StocktakeNumberRules.DefaultAdjustPattern,
            SupportsProgress: true,
            ExtraHeaderFields:
            [
                new DocFieldSpec("stocktake_id", "盘点计划单ID", "string", Length: 32, Control: "input", Required: true, Filterable: true),
                new DocFieldSpec("stocktake_no", "盘点计划单号", "string", Length: 64, Control: "input", Editable: false, Filterable: true),
                new DocFieldSpec("diff_doc_id", "差异单ID", "string", Length: 32, Control: "input", Editable: false),
                new DocFieldSpec("adjust_date", "调整日期", "datetime", Control: "datetime", Filterable: true, Sortable: true)
            ],
            ExtraLineFields:
            [
                new DocFieldSpec("diff_type", "差异类型", "string", Length: 16, Control: "select", Required: true),
                new DocFieldSpec("diff_reason", "差异原因", "string", Length: 500, Control: "input")
            ]);
    }
}
