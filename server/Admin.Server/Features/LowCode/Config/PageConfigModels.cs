using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 低代码通用页面完整配置契约（对应前端 <c>PageConfig</c>，camelCase JSON）。
/// </summary>
public sealed class PageConfig
{
    public PageBasicConfig Basic { get; set; } = new();
    public PageHeaderConfig Header { get; set; } = new();
    public List<DetailTableConfig> Details { get; set; } = [];
    public List<StatusFieldConfig>? StatusFields { get; set; }
    public PageActionCollection Actions { get; set; } = [];
    public List<PrintBindingConfig>? Prints { get; set; }
    public List<PageRuleConfig>? Rules { get; set; }
    public PageMenuConfig? Menu { get; set; }
}

/// <summary>
/// 页面基本信息配置。
/// </summary>
public sealed class PageBasicConfig
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>单据身份：master | source | business | quality。</summary>
    public string Category { get; set; } = "business";

    /// <summary>存储方式：auto | system。</summary>
    public string Storage { get; set; } = "auto";

    /// <summary>当 <see cref="Storage"/> 为 <c>system</c> 时绑定的系统数据源编码。</summary>
    public string? SystemSource { get; set; }

    /// <summary>布局模式：single | masterDetail。</summary>
    public string Layout { get; set; } = "single";

    /// <summary>审核流程：none | confirmAudit。</summary>
    public string Audit { get; set; } = "none";

    /// <summary>保存即审核配置：支持布尔值或 <c>{ "param": "&lt;key&gt;" }</c>。</summary>
    public JsonElement? AutoAudit { get; set; }

    /// <summary>详情打开方式：drawer | tab。</summary>
    public string OpenMode { get; set; } = "drawer";

    public DrawerConfig? Drawer { get; set; }

    /// <summary>执行进度完工判定配置。</summary>
    public PageProgressConfig? Progress { get; set; }

    public string? Description { get; set; }

    /// <summary>是否默认显示列表“本页合计”（null 视为 true）。</summary>
    public bool? ShowPageSummary { get; set; }

    /// <summary>是否默认显示列表“全部合计”（null 视为 true）。</summary>
    public bool? ShowTotalSummary { get; set; }
}

/// <summary>
/// 页面执行进度完工判定配置。
/// </summary>
public sealed class PageProgressConfig
{
    /// <summary>完工判定 JSON Logic 公式。</summary>
    public JsonElement? Done { get; set; }
}

/// <summary>
/// 抽屉弹窗配置。
/// </summary>
public sealed class DrawerConfig
{
    /// <summary>抽屉弹出方向：right | left | top | bottom。</summary>
    public string Placement { get; set; } = "right";

    /// <summary>抽屉尺寸百分比（10..100）。</summary>
    public double Size { get; set; } = 60;
}

/// <summary>
/// 单头配置。
/// </summary>
public sealed class PageHeaderConfig
{
    /// <summary>表单栅格列数：1 | 2 | 3 | 4。</summary>
    public int Columns { get; set; } = 2;

    public List<FieldGroupConfig>? Groups { get; set; }
    public List<FieldConfig> Fields { get; set; } = [];
}

/// <summary>
/// 单头字段分组配置。
/// </summary>
public sealed class FieldGroupConfig
{
    public string Code { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
}

/// <summary>
/// 单身明细表配置。
/// </summary>
public sealed class DetailTableConfig
{
    public string Code { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public List<FieldConfig> Fields { get; set; } = [];

    /// <summary>明细表类型：edit（可编辑明细）| record（只追加执行记录表）。</summary>
    public string Kind { get; set; } = "edit";

    public int? MinRows { get; set; }
    public bool AllowAdd { get; set; } = true;
    public bool AllowDelete { get; set; } = true;
    public List<string>? UniqueBy { get; set; }

    /// <summary>新增时默认保留一行空行（默认 true）。</summary>
    public bool? BlankRow { get; set; } = true;
}

/// <summary>
/// 字段定义配置。
/// </summary>
public sealed class FieldConfig
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;

    /// <summary>数据类型：string | text | int | decimal | date | datetime | bool。</summary>
    public string DataType { get; set; } = "string";

    public int? Length { get; set; }
    public int? Precision { get; set; }
    public int? Scale { get; set; }

    /// <summary>控件类型：input | textarea | int | decimal | money | date | datetime | switch | select | multiSelect | radio | lookup | serial | currentUser | currentOrg | attachment。</summary>
    public string Control { get; set; } = "input";

    public bool Required { get; set; }
    public bool Unique { get; set; }
    public string? Help { get; set; }

    [JsonPropertyName("default")]
    public FieldDefaultConfig? Default { get; set; }

    public DataSourceRef? Source { get; set; }
    public FieldFormConfig? Form { get; set; }

    /// <summary>明细数值字段数量槽标识（如 plan / done / ok / ng / scrap / returned）。</summary>
    public string? Slot { get; set; }

    public FieldListConfig? List { get; set; }
}

/// <summary>
/// 字段默认值配置。
/// </summary>
public sealed class FieldDefaultConfig
{
    /// <summary>默认值类型：const | today | now | currentUser | currentOrg | serial。</summary>
    public string Type { get; set; } = "const";

    public JsonElement? Value { get; set; }
}

/// <summary>
/// 数据源引用配置（覆盖 dict / options / page / entity / sql 五类）。
/// </summary>
public sealed class DataSourceRef
{
    /// <summary>数据源类型：dict | options | page | entity | sql。</summary>
    public string? Type { get; set; }

    public string? DictCode { get; set; }
    public List<DataSourceOptionItem>? Options { get; set; }
    public string? PageCode { get; set; }
    public string? ValueField { get; set; }
    public string? LabelField { get; set; }

    /// <summary>系统实体类型：user | org | post。</summary>
    public string? Entity { get; set; }

    public string? DatasourceCode { get; set; }
    public JsonElement? Params { get; set; }
    public JsonElement? Fill { get; set; }
    public List<string>? DisplayColumns { get; set; }
    public string? PickerMode { get; set; }
    public bool? RequireParams { get; set; }
}

/// <summary>
/// 固定选项项。
/// </summary>
public sealed class DataSourceOptionItem
{
    public JsonElement Value { get; set; }
    public string Label { get; set; } = string.Empty;
}

/// <summary>
/// 字段表单展示属性。
/// </summary>
public sealed class FieldFormConfig
{
    public int? Span { get; set; }
    public string? Group { get; set; }
    public bool? Readonly { get; set; }
    public JsonElement? ReadonlyWhen { get; set; }
    public JsonElement? HiddenWhen { get; set; }
}

/// <summary>
/// 字段列表展示属性。
/// </summary>
public sealed class FieldListConfig
{
    public bool Show { get; set; } = true;
    public int? Width { get; set; }
    public bool? Sortable { get; set; }
    public bool? QuickFilter { get; set; }
    public bool? Condition { get; set; }
    public bool? ColumnFilter { get; set; }

    /// <summary>汇总类型：sum | avg | count。</summary>
    public string? Summary { get; set; }
}

/// <summary>
/// 自定义业务状态字段配置（Spec §7.16）。
/// </summary>
public sealed class StatusFieldConfig
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public List<StatusValueConfig> Values { get; set; } = [];
    public string Initial { get; set; } = string.Empty;
    public List<StatusTransitionConfig> Transitions { get; set; } = [];
}

/// <summary>
/// 自定义业务状态枚举值配置。
/// </summary>
public sealed class StatusValueConfig
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string? Color { get; set; }
}

/// <summary>
/// 自定义业务状态流转规则配置。
/// </summary>
public sealed class StatusTransitionConfig
{
    public List<string> From { get; set; } = [];
    public string To { get; set; } = string.Empty;
    public StatusTransitionTriggerConfig? By { get; set; }
}

/// <summary>
/// 自定义业务状态流转触发条件（由动作触发或由条件表达式触发）。
/// </summary>
public sealed class StatusTransitionTriggerConfig
{
    public string? Action { get; set; }
    public JsonElement? When { get; set; }
}

/// <summary>
/// 统一页面操作配置模型（Spec §7.7）。
/// 覆盖工具栏、行按钮、批量按钮、详情工具栏以及内置状态流转、下推与插件操作。
/// </summary>
public sealed class PageActionConfig
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Sort { get; set; }

    /// <summary>作用范围：toolbar | row | batch | detailToolbar。</summary>
    public string Scope { get; set; } = "toolbar";

    /// <summary>处理器标识：builtin.* | openPage | convert | plugin.*。</summary>
    public string Handler { get; set; } = string.Empty;

    /// <summary>映射的标准权限动作（select / create / update / delete / import / export / audit / unaudit / other）。</summary>
    public string? Permission { get; set; }

    public bool Standalone { get; set; }
    public bool Enabled { get; set; } = true;
    public bool? BlockedWhenHeld { get; set; }
    public string? TargetPage { get; set; }
    public string? TransitionRule { get; set; }
    public JsonElement? FieldMap { get; set; }
    public JsonElement? Params { get; set; }
    public JsonElement? VisibleWhen { get; set; }
    public JsonElement? EnabledWhen { get; set; }
    public string? DisabledReason { get; set; }
    public string? ConfirmText { get; set; }
    public string? Icon { get; set; }
    public string? Style { get; set; }
}

/// <summary>
/// 统一操作集合，支持同时从新版 <c>PageAction[]</c> 与旧版 <c>{ builtin, custom }</c> 反序列化，
/// 序列化始终输出标准 JSON 数组，并提供 <see cref="Builtin"/> / <see cref="Custom"/> 向后兼容投影属性。
/// </summary>
[JsonConverter(typeof(PageActionsJsonConverter))]
public sealed class PageActionCollection : List<PageActionConfig>
{
    public PageActionCollection()
    {
    }

    public PageActionCollection(IEnumerable<PageActionConfig> items)
        : base(items)
    {
    }

    /// <summary>向后兼容的内置操作投影（无内置条目时返回 null）。</summary>
    [JsonIgnore]
    public BuiltinActionsConfig? Builtin
    {
        get
        {
            var builtins = this
                .Where(a => a.Handler.StartsWith("builtin.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (builtins.Count == 0)
            {
                return null;
            }

            bool IsEnabled(string handler, bool defaultValue = false)
            {
                var matched = builtins.FirstOrDefault(a =>
                    string.Equals(a.Handler, handler, StringComparison.OrdinalIgnoreCase));
                return matched?.Enabled ?? defaultValue;
            }

            return new BuiltinActionsConfig
            {
                Add = IsEnabled("builtin.new"),
                Edit = IsEnabled("builtin.edit"),
                Delete = IsEnabled("builtin.delete"),
                Import = IsEnabled("builtin.import"),
                Export = IsEnabled("builtin.export"),
                Print = IsEnabled("builtin.print"),
                Confirm = IsEnabled("builtin.flow.confirm"),
                Audit = IsEnabled("builtin.flow.audit")
            };
        }
    }

    /// <summary>向后兼容的自定义操作投影（仅包含非 <c>builtin.*</c> 条目）。</summary>
    [JsonIgnore]
    public List<CustomActionConfig>? Custom
    {
        get
        {
            if (Count == 0)
            {
                return null;
            }

            return this
                .Where(a => !a.Handler.StartsWith("builtin.", StringComparison.OrdinalIgnoreCase))
                .Select(a => new CustomActionConfig
                {
                    Code = a.Code,
                    Label = a.Label,
                    ConfirmText = a.ConfirmText,
                    VisibleWhen = a.VisibleWhen,
                    Handler = a.Handler.StartsWith("plugin.", StringComparison.Ordinal)
                        ? a.Handler["plugin.".Length..]
                        : a.Handler,
                    Multiple = a.Scope switch
                    {
                        "row" => false,
                        "batch" => true,
                        _ => (bool?)null
                    },
                    Standalone = a.Standalone
                })
                .ToList();
        }
    }

    public static implicit operator PageActionCollection(PageActionsConfig? legacy)
        => FromLegacy(legacy);

    /// <summary>将旧版 <see cref="PageActionsConfig"/> 转换为规范 <see cref="PageActionCollection"/>（不虚构不存在的内置段）。</summary>
    public static PageActionCollection FromLegacy(PageActionsConfig? legacy, string? audit = null)
    {
        if (legacy is null)
        {
            return [];
        }

        var items = new List<PageActionConfig>();
        var sort = 1;

        if (legacy.Builtin is not null)
        {
            var b = legacy.Builtin;
            items.Add(new PageActionConfig
            {
                Code = "new",
                Label = "新增",
                Sort = sort++,
                Scope = "toolbar",
                Handler = "builtin.new",
                Permission = "create",
                Enabled = b.Add
            });
            items.Add(new PageActionConfig
            {
                Code = "edit",
                Label = "编辑",
                Sort = sort++,
                Scope = "row",
                Handler = "builtin.edit",
                Permission = "update",
                Enabled = b.Edit
            });
            items.Add(new PageActionConfig
            {
                Code = "view",
                Label = "查看",
                Sort = sort++,
                Scope = "row",
                Handler = "builtin.view",
                Permission = "select",
                Enabled = true
            });
            items.Add(new PageActionConfig
            {
                Code = "delete",
                Label = "删除",
                Sort = sort++,
                Scope = "batch",
                Handler = "builtin.delete",
                Permission = "delete",
                Enabled = b.Delete,
                BlockedWhenHeld = true
            });
            items.Add(new PageActionConfig
            {
                Code = "import",
                Label = "导入",
                Sort = sort++,
                Scope = "toolbar",
                Handler = "builtin.import",
                Permission = "import",
                Enabled = b.Import
            });
            items.Add(new PageActionConfig
            {
                Code = "export",
                Label = "导出",
                Sort = sort++,
                Scope = "toolbar",
                Handler = "builtin.export",
                Permission = "export",
                Enabled = b.Export
            });
            items.Add(new PageActionConfig
            {
                Code = "print",
                Label = "打印",
                Sort = sort++,
                Scope = "detailToolbar",
                Handler = "builtin.print",
                Permission = "other",
                Enabled = b.Print
            });

            if (string.Equals(audit, "confirmAudit", StringComparison.Ordinal) || b.Confirm || b.Audit)
            {
                items.Add(new PageActionConfig
                {
                    Code = "confirm",
                    Label = "确认",
                    Sort = sort++,
                    Scope = "batch",
                    Handler = "builtin.flow.confirm",
                    Permission = "audit",
                    Enabled = b.Confirm,
                    BlockedWhenHeld = true
                });
                items.Add(new PageActionConfig
                {
                    Code = "unconfirm",
                    Label = "取消确认",
                    Sort = sort++,
                    Scope = "batch",
                    Handler = "builtin.flow.unconfirm",
                    Permission = "unaudit",
                    Enabled = b.Confirm,
                    BlockedWhenHeld = true
                });
                items.Add(new PageActionConfig
                {
                    Code = "audit",
                    Label = "审核",
                    Sort = sort++,
                    Scope = "batch",
                    Handler = "builtin.flow.audit",
                    Permission = "audit",
                    Enabled = b.Audit,
                    BlockedWhenHeld = true
                });
                items.Add(new PageActionConfig
                {
                    Code = "unaudit",
                    Label = "反审核",
                    Sort = sort++,
                    Scope = "batch",
                    Handler = "builtin.flow.unaudit",
                    Permission = "unaudit",
                    Enabled = b.Audit,
                    BlockedWhenHeld = true
                });
                items.Add(new PageActionConfig
                {
                    Code = "reject",
                    Label = "驳回",
                    Sort = sort++,
                    Scope = "detailToolbar",
                    Handler = "builtin.flow.reject",
                    Permission = "audit",
                    Enabled = b.Confirm || b.Audit,
                    BlockedWhenHeld = true
                });
            }
        }

        foreach (var custom in legacy.Custom ?? [])
        {
            var scope = ResolveLegacyCustomScope(custom);
            var handler = ResolveLegacyCustomHandler(custom);

            items.Add(new PageActionConfig
            {
                Code = custom.Code,
                Label = custom.Label,
                Sort = sort++,
                Scope = scope,
                Handler = handler,
                Permission = "other",
                Standalone = custom.Standalone,
                Enabled = true,
                ConfirmText = custom.ConfirmText,
                VisibleWhen = custom.VisibleWhen
            });
        }

        return new PageActionCollection(items);
    }

    private static string ResolveLegacyCustomScope(CustomActionConfig custom)
    {
        if (custom.Multiple == false)
        {
            return "row";
        }

        if (custom.Multiple == true)
        {
            return "batch";
        }

        if (custom.Position is { ValueKind: JsonValueKind.String } pos)
        {
            var raw = pos.GetString();
            if (raw is "toolbar" or "row" or "batch" or "detailToolbar")
            {
                return raw;
            }
        }

        return "toolbar";
    }

    private static string ResolveLegacyCustomHandler(CustomActionConfig custom)
    {
        if (string.IsNullOrWhiteSpace(custom.Handler))
        {
            return $"plugin.{custom.Code}";
        }

        var trimmed = custom.Handler.Trim();
        if (trimmed.StartsWith("plugin.", StringComparison.Ordinal)
            || trimmed.StartsWith("builtin.", StringComparison.Ordinal)
            || trimmed is "openPage" or "convert")
        {
            return trimmed;
        }

        return $"plugin.{trimmed}";
    }
}

/// <summary>
/// <see cref="PageActionCollection"/> JSON 转换器：兼容读取旧版 <c>{ builtin, custom }</c> 对象与新版 <c>PageAction[]</c> 数组，
/// 序列化始终输出规范 <c>PageAction[]</c> 数组。
/// </summary>
public sealed class PageActionsJsonConverter : JsonConverter<PageActionCollection>
{
    public override PageActionCollection Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return [];
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var list = JsonSerializer.Deserialize<List<PageActionConfig>>(ref reader, options);
            return list is null ? [] : new PageActionCollection(list);
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            var legacy = JsonSerializer.Deserialize<PageActionsConfig>(ref reader, options);
            return PageActionCollection.FromLegacy(legacy);
        }

        using var _ = JsonDocument.ParseValue(ref reader);
        return [];
    }

    public override void Write(
        Utf8JsonWriter writer,
        PageActionCollection value,
        JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value)
        {
            JsonSerializer.Serialize(writer, item, options);
        }
        writer.WriteEndArray();
    }
}

/// <summary>
/// 旧版页面操作按钮配置（向后兼容保留）。
/// </summary>
public sealed class PageActionsConfig
{
    public BuiltinActionsConfig? Builtin { get; set; }
    public List<CustomActionConfig>? Custom { get; set; }
}

/// <summary>
/// 旧版内置操作开关配置（向后兼容保留）。
/// </summary>
public sealed class BuiltinActionsConfig
{
    public bool Add { get; set; } = true;
    public bool Edit { get; set; } = true;
    public bool Delete { get; set; } = true;
    public bool Import { get; set; } = true;
    public bool Export { get; set; }
    public bool Print { get; set; }
    public bool Confirm { get; set; }
    public bool Audit { get; set; }
}

/// <summary>
/// 旧版自定义业务操作配置（向后兼容保留）。
/// </summary>
public sealed class CustomActionConfig
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public JsonElement? Position { get; set; }
    public string? ConfirmText { get; set; }
    public JsonElement? VisibleWhen { get; set; }
    public string? Handler { get; set; }
    public bool? Multiple { get; set; }
    public bool Standalone { get; set; }
}

/// <summary>
/// 打印模板绑定配置。
/// </summary>
public sealed class PrintBindingConfig
{
    public string TemplateCode { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}

/// <summary>
/// 计算 / 校验 / 关联单据校验规则配置。
/// </summary>
public sealed class PageRuleConfig
{
    public string Id { get; set; } = string.Empty;

    /// <summary>规则类型：compute | validate | requireLinked。</summary>
    public string Type { get; set; } = "validate";

    public RuleScope? Scope { get; set; }
    public string? Target { get; set; }

    /// <summary>校验失败时定位的字段编码。</summary>
    public string? Field { get; set; }

    public JsonElement? Logic { get; set; }

    /// <summary>校验级别：error | warn（warn 允许前端二次确认后放行）。</summary>
    public string Level { get; set; } = "error";

    public string? Message { get; set; }

    /// <summary>触发时机：save | change。</summary>
    public string? Trigger { get; set; }

    /// <summary>生效阶段：save | confirm | audit | unaudit | delete | action。</summary>
    public List<string>? Stages { get; set; }

    /// <summary><c>requireLinked</c> 规则的关联单据约束。</summary>
    public RequireLinkedConfig? Linked { get; set; }
}

/// <summary>
/// 必须存在关联单据规则的关联目标声明（Spec §7.5）。
/// </summary>
public sealed class RequireLinkedConfig
{
    public string Page { get; set; } = string.Empty;

    /// <summary>要求关联单据达到的状态：confirmed | audited。</summary>
    public string Status { get; set; } = "audited";

    /// <summary>关联方向：up（上游）| down（下游）。</summary>
    public string Direction { get; set; } = "up";
}

/// <summary>
/// 规则作用域：支持字符串 <c>"header"</c> 或对象 <c>{ "detail": "&lt;code&gt;" }</c>。
/// </summary>
[JsonConverter(typeof(RuleScopeJsonConverter))]
public sealed class RuleScope
{
    public string Kind { get; init; } = "header";
    public string? Detail { get; init; }

    [JsonIgnore]
    public bool IsHeader => string.Equals(Kind, "header", StringComparison.Ordinal);

    [JsonIgnore]
    public bool IsDetail => string.Equals(Kind, "detail", StringComparison.Ordinal);

    public static RuleScope ForHeader() => new() { Kind = "header" };
    public static RuleScope ForDetail(string detailCode) => new() { Kind = "detail", Detail = detailCode };
    public static RuleScope Invalid(string? raw = null) => new() { Kind = "invalid", Detail = raw };
}

/// <summary>
/// 菜单发布配置。
/// </summary>
public sealed class PageMenuConfig
{
    /// <summary>上级菜单雪花 ID（字符串形式，避免 JS 精度丢失）。</summary>
    [JsonConverter(typeof(FlexibleStringIdJsonConverter))]
    public string ParentId { get; set; } = "0";

    public string? Icon { get; set; }
    public int Sort { get; set; } = 1;

    /// <summary>适用终端：Web | Mobile | All。</summary>
    public string Client { get; set; } = "All";
}

/// <summary>
/// 兼容字符串与数字形式的雪花 ID 转换器，序列化始终输出字符串。
/// </summary>
public sealed class FlexibleStringIdJsonConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetString() ?? "0";

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var number))
            return number.ToString(CultureInfo.InvariantCulture);

        if (reader.TokenType == JsonTokenType.Null)
            return "0";

        using var _ = JsonDocument.ParseValue(ref reader);
        return "0";
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        => writer.WriteStringValue(value ?? "0");
}

/// <summary>
/// <see cref="RuleScope"/> JSON 转换器：兼容 <c>"header"</c> 与 <c>{ "detail": "code" }</c>。
/// </summary>
public sealed class RuleScopeJsonConverter : JsonConverter<RuleScope>
{
    public override RuleScope? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            return string.Equals(text, "header", StringComparison.Ordinal)
                ? RuleScope.ForHeader()
                : RuleScope.Invalid(text);
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "detail", StringComparison.OrdinalIgnoreCase)
                    && prop.Value.ValueKind == JsonValueKind.String)
                {
                    var detail = prop.Value.GetString();
                    return !string.IsNullOrWhiteSpace(detail)
                        ? RuleScope.ForDetail(detail)
                        : RuleScope.Invalid();
                }
            }

            return RuleScope.Invalid();
        }

        using var _ = JsonDocument.ParseValue(ref reader);
        return RuleScope.Invalid();
    }

    public override void Write(Utf8JsonWriter writer, RuleScope value, JsonSerializerOptions options)
    {
        if (value.IsHeader)
        {
            writer.WriteStringValue("header");
            return;
        }

        if (value.IsDetail)
        {
            writer.WriteStartObject();
            writer.WriteString("detail", value.Detail);
            writer.WriteEndObject();
            return;
        }

        writer.WriteNullValue();
    }
}
