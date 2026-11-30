using Admin.Server.Features.LowCode.Config;

namespace Admin.Server.Features.LowCode.Rules;

/// <summary>
/// 规则求值扩展上下文（Spec §7.5）：
/// 聚合单头、全部明细、当前行、<c>ref.{field}.*</c> 引用数据、<c>param.{key}</c> 参数快照、当前用户与日期。
/// </summary>
public sealed class RuleEvalContext
{
    public IReadOnlyDictionary<string, object?> Header { get; init; }
        = new Dictionary<string, object?>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, List<Dictionary<string, object?>>> Details { get; init; }
        = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, object?>? CurrentRow { get; init; }

    /// <summary>弹窗引用记录快照（键为本页字段编码，值为来源记录字段字典）。</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? RefData { get; init; }

    /// <summary>本次命令期间冻结的参数中心快照（键为参数编码）。</summary>
    public IReadOnlyDictionary<string, object?>? ParamValues { get; init; }

    /// <summary>当前操作用户上下文（id / account / name / orgId / tenantId / roles 等）。</summary>
    public IReadOnlyDictionary<string, object?>? User { get; init; }

    /// <summary>当天日期（测试或服务端统一注入）。</summary>
    public DateOnly? Today { get; init; }
}

/// <summary>
/// <c>requireLinked</c> 关联单据检查请求契约（Spec §7.5）。
/// </summary>
public sealed record RuleLinkedCheckRequest(
    string RuleId,
    string PageCode,
    long RecordId,
    string? DetailCode,
    long? LineId,
    RequireLinkedConfig Linked,
    string Stage);

/// <summary>
/// 增强版规则校验失败项（在原有 <see cref="RuleValidationViolation"/> 六字段基础上补充 <see cref="Level"/> 与 <see cref="Field"/>，
/// 保持位置构造函数向后兼容以便 Wave 3A-2 与规则引擎统一对齐）。
/// </summary>
public sealed record RuleValidationIssue
{
    public RuleValidationIssue(
        string ruleId,
        string message,
        string scopeKind,
        string? detailCode,
        int? rowIndex,
        string? target)
        : this(ruleId, message, scopeKind, detailCode, rowIndex, target, "error", null)
    {
    }

    public RuleValidationIssue(
        string ruleId,
        string message,
        string scopeKind,
        string? detailCode,
        int? rowIndex,
        string? target,
        string level = "error",
        string? field = null)
    {
        RuleId = ruleId;
        Message = message;
        ScopeKind = scopeKind;
        DetailCode = detailCode;
        RowIndex = rowIndex;
        Target = target;
        Level = string.IsNullOrWhiteSpace(level) ? "error" : level;
        Field = field;
    }

    public string RuleId { get; init; }
    public string Message { get; init; }
    public string ScopeKind { get; init; }
    public string? DetailCode { get; init; }
    public int? RowIndex { get; init; }
    public string? Target { get; init; }

    /// <summary>校验级别：error | warn。</summary>
    public string Level { get; init; }

    /// <summary>定位的前端字段编码（优先于 Target）。</summary>
    public string? Field { get; init; }

    public static RuleValidationIssue FromViolation(
        RuleValidationViolation violation,
        string level = "error",
        string? field = null)
    {
        ArgumentNullException.ThrowIfNull(violation);
        return new RuleValidationIssue(
            violation.RuleId,
            violation.Message,
            violation.ScopeKind,
            violation.DetailCode,
            violation.RowIndex,
            violation.Target,
            level,
            field);
    }

    public RuleValidationViolation ToViolation()
        => new(RuleId, Message, ScopeKind, DetailCode, RowIndex, Target);
}
