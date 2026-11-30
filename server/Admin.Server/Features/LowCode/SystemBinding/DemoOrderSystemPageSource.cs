namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// <c>demo_order</c> 示例系统单据数据源声明。
/// </summary>
public sealed class DemoOrderSystemPageSource : ISystemPageSource
{
    public const string SourceCode = "demo_order";

    private static readonly IReadOnlyList<SystemFieldDescriptor> HeaderFieldList =
    [
        new(
            Code: "order_no",
            Label: "订单号",
            DataType: "string",
            Length: 64,
            Control: "serial",
            Editable: true,
            Required: true,
            Unique: true,
            Filterable: true,
            Sortable: true),
        new(
            Code: "customer_name",
            Label: "客户名称",
            DataType: "string",
            Length: 120,
            Control: "input",
            Editable: true,
            Required: true,
            Unique: false,
            Filterable: true,
            Sortable: true),
        new(
            Code: "remark",
            Label: "备注",
            DataType: "text",
            Length: 500,
            Control: "textarea",
            Editable: true,
            Required: false,
            Unique: false,
            Filterable: false,
            Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemFieldDescriptor> LineFieldList =
    [
        new(
            Code: "item_name",
            Label: "品名",
            DataType: "string",
            Length: 120,
            Control: "input",
            Editable: true,
            Required: true,
            Unique: false,
            Filterable: false,
            Sortable: false),
        new(
            Code: "qty",
            Label: "数量",
            DataType: "decimal",
            Precision: 18,
            Scale: 4,
            Control: "decimal",
            Editable: true,
            Required: true,
            Unique: false,
            Filterable: false,
            Sortable: false),
        new(
            Code: "unit_price",
            Label: "单价",
            DataType: "decimal",
            Precision: 18,
            Scale: 4,
            Control: "decimal",
            Editable: true,
            Required: true,
            Unique: false,
            Filterable: false,
            Sortable: false),
        new(
            Code: "amount",
            Label: "金额",
            DataType: "decimal",
            Precision: 18,
            Scale: 2,
            Control: "money",
            Editable: false,
            Required: false,
            Unique: false,
            Filterable: false,
            Sortable: false)
    ];

    private static readonly IReadOnlyList<SystemDetailDescriptor> DetailTableList =
    [
        new("lines", "订单明细", "sys_demo_order_line", LineFieldList)
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldMap =
        new Dictionary<string, IReadOnlyList<SystemFieldDescriptor>>(StringComparer.Ordinal)
        {
            ["lines"] = LineFieldList
        };

    public string Code => SourceCode;
    public string Name => "示例销售订单";
    public string Category => "business";
    public string AuditMode => "confirmAudit";
    public string HeaderTable => "sys_demo_order";
    public IReadOnlyList<SystemDetailDescriptor> DetailTables => DetailTableList;
    public IReadOnlyList<SystemFieldDescriptor> HeaderFields => HeaderFieldList;
    public IReadOnlyDictionary<string, IReadOnlyList<SystemFieldDescriptor>> DetailFieldsByTable => DetailFieldMap;

    public IReadOnlyList<string> AllowedActions { get; } =
    [
        "builtin.new",
        "builtin.edit",
        "builtin.view",
        "builtin.delete",
        "builtin.export",
        "builtin.import",
        "builtin.print",
        "builtin.flow.confirm",
        "builtin.flow.unconfirm",
        "builtin.flow.audit",
        "builtin.flow.unaudit",
        "builtin.flow.reject",
        "builtin.flow.close",
        "builtin.flow.reopen",
        "builtin.hold",
        "builtin.release"
    ];

    public IReadOnlyList<string> StatusFields { get; } = ["doc_status"];
    public IReadOnlyList<string> FilterableFields { get; } = ["order_no", "customer_name", "doc_status", "created_at"];
    public IReadOnlyList<string> SortableFields { get; } = ["order_no", "customer_name", "doc_status", "created_at", "updated_at"];
}
