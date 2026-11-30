using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.LowCode.SystemBinding;

namespace Admin.Server.Features.Documents.SystemBinding;

/// <summary>
/// 将 <see cref="DocTypeDefinition"/> 自动投影为可绑定低代码系统数据源 <see cref="ISystemPageSource"/>。
/// 严格仅依据 <see cref="DocTypeDefinition"/> 声明元数据投影，不含任何具体单据分支判断。
/// </summary>
public sealed class DocumentSystemPageSource : ISystemPageSource
{
    private static readonly IReadOnlyList<SystemFieldDescriptor> BarcodeFieldList =
    [
        new("line_id", "明细行ID", "string", Length: 32, Control: "input", Editable: false, Required: false),
        new("barcode_code", "条码编号", "string", Length: 64, Control: "input", Editable: false, Required: true, Filterable: true, Sortable: true),
        new("qty", "数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false, Required: false),
        new("lot_no", "批号", "string", Length: 64, Control: "input", Editable: false, Required: false, Filterable: true),
        new("warehouse_id", "仓库", "string", Length: 32, Control: "lookup", Editable: false, Required: false),
        new("location_id", "库位", "string", Length: 32, Control: "lookup", Editable: false, Required: false),
        new("action", "条码动作", "string", Length: 32, Control: "input", Editable: false, Required: false),
        new("is_reversed", "是否已冲销", "bool", Control: "switch", Editable: false, Required: false),
        new("remark", "备注", "string", Length: 500, Control: "input", Editable: false, Required: false)
    ];

    public DocumentSystemPageSource(DocTypeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;

        Category = definition.Category switch
        {
            DocCategory.Source => "source",
            DocCategory.Quality => "quality",
            _ => "business"
        };

        AuditMode = definition.AuditMode switch
        {
            DocAuditMode.None => "none",
            _ => "confirmAudit"
        };

        HeaderFields = BuildHeaderFields(definition);

        var lineFields = BuildLineFields(definition);
        var details = new List<SystemDetailDescriptor>
        {
            new("lines", "单据明细", definition.Tables.LineTable, lineFields)
        };
        var detailFieldMap = new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal)
        {
            ["lines"] = lineFields
        };

        if (!string.IsNullOrWhiteSpace(definition.Tables.BarcodeTable))
        {
            details.Add(new SystemDetailDescriptor(
                "barcodes",
                "条码明细",
                definition.Tables.BarcodeTable.Trim(),
                BarcodeFieldList));
            detailFieldMap["barcodes"] = BarcodeFieldList;
        }

        DetailTables = details;
        DetailFieldsByTable = detailFieldMap;
        AllowedActions = BuildAllowedActions(definition);
        StatusFields = ["doc_status"];
        FilterableFields = BuildFilterableFields(HeaderFields);
        SortableFields = BuildSortableFields(HeaderFields);
    }

    public DocTypeDefinition Definition { get; }

    public string Code => Definition.Code;
    public string Name => Definition.Name;
    public string Category { get; }
    public string AuditMode { get; }
    public string HeaderTable => Definition.Tables.HeaderTable;
    public IReadOnlyList<SystemDetailDescriptor> DetailTables { get; }
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable { get; }
    public IReadOnlyList<string> AllowedActions { get; }
    public IReadOnlyList<string> StatusFields { get; }
    public IReadOnlyList<string> FilterableFields { get; }
    public IReadOnlyList<string> SortableFields { get; }

    private static IReadOnlyList<SystemFieldDescriptor> BuildHeaderFields(DocTypeDefinition definition)
    {
        var fields = new List<SystemFieldDescriptor>
        {
            new("doc_no", "单据编号", "string", Length: 64, Control: "serial", Editable: true, Required: true, Unique: true, Filterable: true, Sortable: true),
            new("doc_status", "单据状态", "int", Control: "select", Editable: false, Required: false, Unique: false, Filterable: true, Sortable: true)
        };

        if (definition.SupportsProgress)
        {
            fields.Add(new("progress", "执行进度", "int", Control: "select", Editable: false, Required: false, Unique: false, Filterable: true, Sortable: true));
        }

        fields.Add(new("partner_id", "往来单位", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false));
        fields.Add(new("warehouse_id", "仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false));

        if (UsesTargetWarehouse(definition))
        {
            fields.Add(new("to_warehouse_id", "目标仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false));
        }

        fields.Add(new("source_doc_no", "来源单号", "string", Length: 64, Control: "input", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: true));
        fields.Add(new("no_source", "无来源单据", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: true, Sortable: false));

        if (!string.IsNullOrWhiteSpace(definition.AutoAuditParam)
            || definition.Execution.Values.Any(e => e.SupportsAutoAudit))
        {
            fields.Add(new("auto_audit", "保存即审核", "bool", Control: "switch", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false));
        }

        fields.Add(new("remark", "备注", "text", Length: 500, Control: "textarea", Editable: true, Required: false, Unique: false, Filterable: false, Sortable: false));

        AppendExtraFields(fields, definition.ExtraHeaderFields);
        return fields;
    }

    private static IReadOnlyList<SystemFieldDescriptor> BuildLineFields(DocTypeDefinition definition)
    {
        var fields = new List<SystemFieldDescriptor>
        {
            new("material_id", "物料", "string", Length: 32, Control: "lookup", Editable: true, Required: true, Filterable: true),
            new("uom_id", "计量单位", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
            new("qty", "数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: true, Required: true),
            new("executed_qty", "已执行数量", "decimal", Precision: 18, Scale: 6, Control: "decimal", Editable: false, Required: false),
            new("warehouse_id", "仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
            new("location_id", "库位", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
            new("to_warehouse_id", "目标仓库", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
            new("to_location_id", "目标库位", "string", Length: 32, Control: "lookup", Editable: true, Required: false),
            new("lot_no", "批号", "string", Length: 64, Control: "input", Editable: true, Required: false, Filterable: true),
            new("source_page", "来源页面", "string", Length: 64, Control: "input", Editable: true, Required: false),
            new("source_id", "来源单据ID", "string", Length: 32, Control: "input", Editable: true, Required: false),
            new("source_line_id", "来源明细ID", "string", Length: 32, Control: "input", Editable: true, Required: false),
            new("remark", "备注", "string", Length: 500, Control: "input", Editable: true, Required: false)
        };

        var seen = fields.Select(f => f.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in definition.Slots)
        {
            var colCode = string.IsNullOrWhiteSpace(slot.ColumnName) ? slot.Code : slot.ColumnName.Trim();
            if (string.IsNullOrWhiteSpace(colCode) || !seen.Add(colCode))
            {
                continue;
            }

            fields.Add(new SystemFieldDescriptor(
                Code: colCode,
                Label: string.IsNullOrWhiteSpace(slot.Label) ? colCode : slot.Label.Trim(),
                DataType: "decimal",
                Precision: 18,
                Scale: 6,
                Control: "decimal",
                Editable: slot.IsTotalTarget,
                Required: false));
        }

        AppendExtraFields(fields, definition.ExtraLineFields);
        return fields;
    }

    private static void AppendExtraFields(
        List<SystemFieldDescriptor> target,
        IReadOnlyList<DocFieldSpec>? extras)
    {
        if (extras is null || extras.Count == 0)
        {
            return;
        }

        var seen = target.Select(f => f.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var extra in extras)
        {
            if (string.IsNullOrWhiteSpace(extra.Code))
            {
                continue;
            }

            var code = extra.Code.Trim();
            if (!seen.Add(code))
            {
                continue;
            }

            target.Add(new SystemFieldDescriptor(
                Code: code,
                Label: extra.Label,
                DataType: extra.DataType,
                Length: extra.Length,
                Precision: extra.Precision,
                Scale: extra.Scale,
                Control: extra.Control,
                Editable: extra.Editable,
                Required: extra.Required,
                Unique: extra.Unique,
                Filterable: extra.Filterable,
                Sortable: extra.Sortable));
        }
    }

    private static bool UsesTargetWarehouse(DocTypeDefinition definition)
        => definition.Execution.Values.Any(e =>
            e.PostingMode is DocPostingMode.StockMove
                or DocPostingMode.StockTransitOut
                or DocPostingMode.StockTransitIn);

    private static IReadOnlyList<string> BuildAllowedActions(DocTypeDefinition definition)
    {
        var actions = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddAction(string code)
        {
            if (seen.Add(code))
            {
                actions.Add(code);
            }
        }

        bool IsRuleEnabled(DocAction action)
            => definition.States.TryGetRule(action, out var rule) && rule.Enabled;

        if (IsRuleEnabled(DocAction.Save) || !definition.States.Transitions.ContainsKey(DocAction.Save))
        {
            AddAction("builtin.new");
            AddAction("builtin.edit");
        }

        AddAction("builtin.view");
        if (IsRuleEnabled(DocAction.Delete))
        {
            AddAction("builtin.delete");
        }

        AddAction("builtin.export");
        AddAction("builtin.import");
        AddAction("builtin.print");
        AddAction("builtin.trace");

        if (IsRuleEnabled(DocAction.Confirm))
        {
            AddAction("builtin.flow.confirm");
            AddAction("confirm");
        }
        if (IsRuleEnabled(DocAction.Unconfirm))
        {
            AddAction("builtin.flow.unconfirm");
            AddAction("unconfirm");
        }
        if (IsRuleEnabled(DocAction.Audit))
        {
            AddAction("builtin.flow.audit");
            AddAction("audit");
        }
        if (IsRuleEnabled(DocAction.Unaudit))
        {
            AddAction("builtin.flow.unaudit");
            AddAction("unaudit");
        }
        if (IsRuleEnabled(DocAction.Reject))
        {
            AddAction("builtin.flow.reject");
            AddAction("reject");
        }
        if (IsRuleEnabled(DocAction.Close))
        {
            AddAction("builtin.flow.close");
            AddAction("close");
        }
        if (IsRuleEnabled(DocAction.Reopen))
        {
            AddAction("builtin.flow.reopen");
            AddAction("reopen");
        }
        if (IsRuleEnabled(DocAction.RevokeLine))
        {
            AddAction("builtin.revokeLine");
            AddAction("revokeLine");
        }

        AddAction("builtin.hold");
        AddAction("builtin.release");

        if (IsRuleEnabled(DocAction.Execute))
        {
            AddAction("execute");
        }
        if (IsRuleEnabled(DocAction.Unexecute))
        {
            AddAction("unexecute");
        }

        AddAction("openPage");
        AddAction("convert");

        return actions;
    }

    private static IReadOnlyList<string> BuildFilterableFields(IReadOnlyList<SystemFieldDescriptor> fields)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in fields.Where(f => f.Filterable))
        {
            if (seen.Add(f.Code))
            {
                list.Add(f.Code);
            }
        }

        foreach (var col in new[] { "doc_status", "progress", "created_at" })
        {
            if (seen.Add(col))
            {
                list.Add(col);
            }
        }

        return list;
    }

    private static IReadOnlyList<string> BuildSortableFields(IReadOnlyList<SystemFieldDescriptor> fields)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var f in fields.Where(f => f.Sortable))
        {
            if (seen.Add(f.Code))
            {
                list.Add(f.Code);
            }
        }

        foreach (var col in new[] { "doc_status", "progress", "created_at", "updated_at" })
        {
            if (seen.Add(col))
            {
                list.Add(col);
            }
        }

        return list;
    }
}
