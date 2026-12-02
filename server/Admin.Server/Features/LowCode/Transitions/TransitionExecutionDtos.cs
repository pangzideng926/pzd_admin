using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Server.Features.LowCode.Transitions;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 拉单候选查询请求（<c>POST /api/v1/lc/{code}/pull-candidates</c>）。
/// </summary>
public sealed class PullCandidatesRequest
{
    public string? RuleCode { get; set; }
    public string? SourcePage { get; set; }
    public string? Keyword { get; set; }

    private int _page = 1;
    private int _pageSize = 50;

    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 50 : value > 200 ? 200 : value;
    }
}

/// <summary>
/// 单条拉单候选来源行结果。
/// </summary>
public sealed class PullCandidateItemDto
{
    public string RuleCode { get; init; } = string.Empty;
    public string RuleName { get; init; } = string.Empty;
    public string? Pool { get; init; }
    public string SourcePage { get; init; } = string.Empty;
    public string SourceDetail { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public long? SourceLineId { get; init; }
    public string SourceDocNo { get; init; } = string.Empty;
    public int DocStatus { get; init; }
    public Dictionary<string, object?> SourceHeader { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, object?> SourceLine { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SourceLineLabels { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> SourceFieldTitles { get; init; } = new(StringComparer.Ordinal);
    public decimal BaseRemaining { get; init; }
    public IReadOnlyList<decimal> LimitValues { get; init; } = [];
    public decimal EffectiveRemaining { get; init; }
    public string? LimitSummary { get; init; }
    public Dictionary<string, object?> PreviewHead { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, object?> PreviewLine { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 拉单候选清单响应。
/// </summary>
public sealed class PullCandidatesResponse
{
    public IReadOnlyList<PullCandidateItemDto> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
}

/// <summary>
/// 下推选行明细项。
/// </summary>
public sealed class ConvertLineSelection
{
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public decimal? Qty { get; set; }
}

/// <summary>
/// 下推生成目标单据请求（<c>POST /api/v1/lc/{code}/{id}/convert</c>）。
/// </summary>
public sealed class TransitionConvertRequest
{
    public string? TransitionRule { get; set; }
    public string? TargetPage { get; set; }
    public List<ConvertLineSelection>? SelectedLines { get; set; }
    public decimal? TotalQty { get; set; }
    public Dictionary<string, JsonElement>? HeadOverrides { get; set; }
    public List<Dictionary<string, JsonElement>>? LineOverrides { get; set; }
    public string? OverrideReason { get; set; }
    public string? IdempotencyKey { get; set; }
}

/// <summary>
/// 下推生成目标单据响应。
/// </summary>
public sealed class TransitionConvertResponse
{
    public string RuleCode { get; init; } = string.Empty;
    public string TargetPage { get; init; } = string.Empty;
    public long TargetId { get; init; }
    public string? TargetDocNo { get; init; }
    public int TargetDocStatus { get; init; }
    public string? SplitTargetPage { get; init; }
    public long? SplitTargetId { get; init; }
    public string? SplitTargetDocNo { get; init; }
}

/// <summary>
/// 单据上查下查追溯节点。
/// </summary>
public sealed class TraceNodeDto
{
    public string NodeKey { get; init; } = string.Empty;
    public string PageCode { get; init; } = string.Empty;
    public string PageName { get; init; } = string.Empty;
    public long RecordId { get; init; }
    public string DocNo { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public int DocStatus { get; init; }
    public int Progress { get; init; }
    public bool NoSource { get; init; }
    public bool IsSuperseded { get; set; }
    public decimal Qty { get; set; }
    public int Depth { get; init; }
    public string Direction { get; init; } = "root";
}

/// <summary>
/// 单据上查下查追溯连线。
/// </summary>
public sealed class TraceEdgeDto
{
    public string FromPage { get; init; } = string.Empty;
    public long FromId { get; init; }
    public long? FromLineId { get; init; }
    public string ToPage { get; init; } = string.Empty;
    public long ToId { get; init; }
    public long? ToLineId { get; init; }
    public decimal Qty { get; init; }
    public string? RuleCode { get; init; }
    public string Action { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public bool IsSuperseded { get; init; }
}

/// <summary>
/// 按页面分组的追溯结果组。
/// </summary>
public sealed class TracePageGroupDto
{
    public string PageCode { get; init; } = string.Empty;
    public string PageName { get; init; } = string.Empty;
    public int Count { get; init; }
    public IReadOnlyList<TraceNodeDto> Items { get; init; } = [];
}

/// <summary>
/// 单据上查下查完整响应（<c>GET /api/v1/lc/{code}/{id}/trace</c>）。
/// </summary>
public sealed class TraceResponse
{
    public TraceNodeDto Root { get; init; } = new();
    public bool IsNoSource { get; init; }
    public IReadOnlyList<TraceNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<TraceEdgeDto> Edges { get; init; } = [];
    public IReadOnlyDictionary<string, TracePageGroupDto> GroupsByPage { get; init; } =
        new Dictionary<string, TracePageGroupDto>(StringComparer.Ordinal);
}

/// <summary>
/// 自动推单 / 定时流转 Outbox 消息载荷（<c>lc.transition.auto_push</c>）。
/// </summary>
public sealed class AutoPushOutboxPayload
{
    public string RuleCode { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public string Event { get; set; } = string.Empty;
    public int Depth { get; set; } = 1;
    public string? TraceId { get; set; }
    public long? RetryPushLogId { get; set; }
}

/// <summary>
/// 同一异步调用链内的流转执行上下文（传递超额原因、级联深度、草稿降级模式、后台代理身份与待入队操作日志）。
/// </summary>
internal sealed class TransitionRuntimeExecutionState
{
    public string? OverrideReason { get; set; }
    public int Depth { get; set; } = 1;
    public bool AllowIncompleteDraft { get; set; }
    public bool? ForceNoSource { get; set; }
    public long? ActorUserId { get; set; }
    public long? ActorTenantId { get; set; }
    public string? ActorAccount { get; set; }
    public bool SkipPermissionCheck { get; set; }
    public List<OpLogEntry> PendingOpLogs { get; } = [];
}

internal static class TransitionRuntimeExecutionScope
{
    private static readonly AsyncLocal<TransitionRuntimeExecutionState?> CurrentState = new();

    public static TransitionRuntimeExecutionState? Current => CurrentState.Value;

    public static IDisposable Push(TransitionRuntimeExecutionState state)
    {
        var previous = CurrentState.Value;
        CurrentState.Value = state;
        return new ScopeHandle(previous);
    }

    private sealed class ScopeHandle(TransitionRuntimeExecutionState? previous) : IDisposable
    {
        public void Dispose() => CurrentState.Value = previous;
    }
}
