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
    public PageActionsConfig? Actions { get; set; }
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

    /// <summary>布局模式：single | masterDetail。</summary>
    public string Layout { get; set; } = "single";

    /// <summary>审核流程：none | confirmAudit。</summary>
    public string Audit { get; set; } = "none";

    /// <summary>详情打开方式：drawer | tab。</summary>
    public string OpenMode { get; set; } = "drawer";

    public DrawerConfig? Drawer { get; set; }
    public string? Description { get; set; }

    /// <summary>是否默认显示列表“本页合计”（null 视为 true）。</summary>
    public bool? ShowPageSummary { get; set; }

    /// <summary>是否默认显示列表“全部合计”（null 视为 true）。</summary>
    public bool? ShowTotalSummary { get; set; }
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
    public int? MinRows { get; set; }
    public bool AllowAdd { get; set; } = true;
    public bool AllowDelete { get; set; } = true;
    public List<string>? UniqueBy { get; set; }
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

    /// <summary>控件类型：input | textarea | int | decimal | money | date | datetime | switch | select | multiSelect | radio | lookup | serial | currentUser | currentOrg。</summary>
    public string Control { get; set; } = "input";

    public bool Required { get; set; }
    public bool Unique { get; set; }
    public string? Help { get; set; }

    [JsonPropertyName("default")]
    public FieldDefaultConfig? Default { get; set; }

    public DataSourceRef? Source { get; set; }
    public FieldFormConfig? Form { get; set; }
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
/// 页面操作按钮配置。
/// </summary>
public sealed class PageActionsConfig
{
    public BuiltinActionsConfig? Builtin { get; set; }
    public List<CustomActionConfig>? Custom { get; set; }
}

/// <summary>
/// 内置操作开关配置。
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
/// 自定义业务操作配置。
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
/// 计算/校验规则配置。
/// </summary>
public sealed class PageRuleConfig
{
    public string Id { get; set; } = string.Empty;

    /// <summary>规则类型：compute | validate。</summary>
    public string Type { get; set; } = "validate";

    public RuleScope? Scope { get; set; }
    public string? Target { get; set; }
    public JsonElement? Logic { get; set; }
    public string? Message { get; set; }

    /// <summary>触发时机：save | change。</summary>
    public string? Trigger { get; set; }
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
