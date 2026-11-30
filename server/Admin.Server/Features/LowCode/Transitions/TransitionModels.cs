using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Admin.Server.Features.LowCode.Config;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转规则完整声明契约（Spec §7.12，camelCase JSON）。
/// </summary>
public sealed class TransitionRuleConfig
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>允许的来源页面与明细表引用列表（支持多来源合并流转）。</summary>
    public List<TransitionEndpointRef> Sources { get; set; } = [];

    /// <summary>写入目标单据的页面、明细表与数量槽。</summary>
    public TransitionTargetRef Target { get; set; } = new();

    /// <summary>来源行剩余数量公式（<c>Sum(plus) - Sum(minus) - 未回写关联占用</c>）。</summary>
    public TransitionRemainingFormula Remaining { get; set; } = new();

    /// <summary>额外上限约束列表（取全部上限的最小值）。</summary>
    public List<TransitionLimitSpec>? Limits { get; set; }

    /// <summary>共享余量池标识；同池规则合并计算有效关联占用量。</summary>
    public string? Pool { get; set; }

    /// <summary>触发方式配置（manualPull / convert / autoPush / schedule）。</summary>
    public TransitionTriggerSpec Trigger { get; set; } = new();

    /// <summary>要求来源单据达到的状态：<c>confirmed</c> | <c>audited</c>。</summary>
    public string RequireSourceStatus { get; set; } = "audited";

    /// <summary>触发或可选来源的 JSON Logic 条件表达式。</summary>
    public JsonElement? Condition { get; set; }

    /// <summary>字段映射（支持来源字段名或常量）。</summary>
    public TransitionFieldMap FieldMap { get; set; } = new();

    /// <summary>目标字段缺失时的补齐优先级顺序（<c>source</c> / <c>sceneDefault</c> / <c>targetDefault</c> / <c>const</c>）。</summary>
    public Dictionary<string, List<string>>? Fill { get; set; }

    /// <summary>自动生单或下推后的目标单据状态：<c>draft</c> | <c>confirmed</c> | <c>audited</c>。</summary>
    public string TargetStatus { get; set; } = "draft";

    /// <summary>字段不齐或校验不通过时的处理策略：<c>fail</c> | <c>draftWithTask</c>。</summary>
    public string OnIncomplete { get; set; } = "fail";

    /// <summary>超额流转控制策略。</summary>
    public TransitionOverLimitSpec OverLimit { get; set; } = new();

    /// <summary>是否允许具备独立权限的用户填写原因后超额放行。</summary>
    public bool OverrideWithReason { get; set; }

    /// <summary>目标单是否必须有来源（未关联来源时标记 <c>no_source=1</c>）。</summary>
    public bool SourceRequired { get; set; }

    /// <summary>同一来源行最多触发次数上限（单页自环规则必填）。</summary>
    public int? MaxTimes { get; set; }

    /// <summary>同一来源行再次触发时，是否将旧目标单标记为已被替代。</summary>
    public bool Supersede { get; set; }

    /// <summary>生成草稿或待确认单据时默认派发的任务接收角色 ID。</summary>
    [JsonConverter(typeof(NullableSnowflakeIdJsonConverter))]
    public long? TaskAssigneeRoleId { get; set; }

    /// <summary>生成草稿或待确认单据时默认派发的任务接收用户 ID。</summary>
    [JsonConverter(typeof(NullableSnowflakeIdJsonConverter))]
    public long? TaskAssigneeUserId { get; set; }

    /// <summary>目标单状态变更时对上游单据的回写配置列表。</summary>
    public List<TransitionWritebackSpec> Writebacks { get; set; } = [];
}

/// <summary>
/// 流转来源端点引用（页面编码与明细编码，单头时可为 <c>"header"</c>）。
/// </summary>
public sealed class TransitionEndpointRef
{
    public string Page { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}

/// <summary>
/// 流转目标端点引用（目标页面、明细表与数量槽）。
/// </summary>
public sealed class TransitionTargetRef
{
    public string Page { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Slot { get; set; } = string.Empty;
}

/// <summary>
/// 来源行剩余数量加减公式（引用数量槽或字段名）。
/// </summary>
public sealed class TransitionRemainingFormula
{
    public List<string> Plus { get; set; } = [];
    public List<string> Minus { get; set; } = [];
}

/// <summary>
/// 额外上限约束配置（支持当前来源行或沿关联链回溯至指定起源单据）。
/// </summary>
public sealed class TransitionLimitSpec
{
    public string Page { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public List<string> Plus { get; set; } = [];
    public List<string> Minus { get; set; } = [];

    /// <summary>上限追溯路径：<c>source</c> | <c>origin:{page}</c>。</summary>
    public string Via { get; set; } = "source";
}

/// <summary>
/// 流转触发器配置。
/// </summary>
public sealed class TransitionTriggerSpec
{
    /// <summary>触发模式：<c>manualPull</c> | <c>convert</c> | <c>autoPush</c> | <c>schedule</c>。</summary>
    public string Mode { get; set; } = "manualPull";

    /// <summary>当 <see cref="Mode"/> 为 <c>autoPush</c> 时的触发时机：<c>confirmed</c> | <c>audited</c>。</summary>
    public string? On { get; set; }

    /// <summary>当 <see cref="Mode"/> 为 <c>schedule</c> 时用于计时的日期字段编码。</summary>
    public string? DateField { get; set; }

    /// <summary>当 <see cref="Mode"/> 为 <c>schedule</c> 时经过的天数阈值。</summary>
    public int? AfterDays { get; set; }
}

/// <summary>
/// 单头与明细字段映射表（值可为来源字段名字符串、常量或映射描述对象）。
/// </summary>
public sealed class TransitionFieldMap
{
    public Dictionary<string, JsonElement> Head { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonElement> Line { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 超额流转控制策略。
/// </summary>
public sealed class TransitionOverLimitSpec
{
    /// <summary>模式：<c>forbid</c> | <c>allowPercent</c> | <c>split</c>。</summary>
    public string Mode { get; set; } = "forbid";

    /// <summary>允许超额百分比：数字或 <c>{ "param": "&lt;key&gt;" }</c>。</summary>
    public JsonElement? Percent { get; set; }

    /// <summary>当 <see cref="Mode"/> 为 <c>split</c> 时，超出部分拆单的目标页面编码。</summary>
    public string? ToPage { get; set; }
}

/// <summary>
/// 上游回写规则声明。
/// </summary>
public sealed class TransitionWritebackSpec
{
    public string Page { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string Field { get; set; } = string.Empty;

    /// <summary>追溯路径：<c>source</c> | <c>origin:{page}</c>。</summary>
    public string Via { get; set; } = "source";

    /// <summary>回写操作：<c>add</c> | <c>subtract</c> | <c>set</c>。</summary>
    public string Op { get; set; } = "add";

    /// <summary>来源目标单上的数量槽或字段名。</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>触发回写（及反向冲回）的目标单状态：<c>saved</c> | <c>confirmed</c> | <c>audited</c>。</summary>
    public string On { get; set; } = "audited";
}

/// <summary>
/// 兼容字符串与数字的可空雪花 ID JSON 转换器，序列化始终输出字符串。
/// </summary>
public sealed class NullableSnowflakeIdJsonConverter : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var num))
            return num;

        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            if (long.TryParse(raw.Trim(), out var parsed))
                return parsed;
        }

        throw new JsonException("雪花 ID 必须为整数或数字字符串");
    }

    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
        {
            writer.WriteStringValue(value.Value.ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
