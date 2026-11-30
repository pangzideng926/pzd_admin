using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转规则分页查询参数。
/// </summary>
public sealed class TransitionListQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? SourcePage { get; set; }
    public string? TargetPage { get; set; }
    public bool? Enabled { get; set; }
}

/// <summary>
/// 自动推单执行日志分页查询参数。
/// </summary>
public sealed class PushLogListQuery : PageQuery
{
    public string? RuleCode { get; set; }
    public string? Status { get; set; }
    public string? SourcePage { get; set; }
    public string? TargetPage { get; set; }
}

/// <summary>
/// 新增/更新单据流转规则请求（支持传强类型 <see cref="Config"/> 或原始 <see cref="ConfigJson"/>）。
/// </summary>
public sealed class TransitionSaveRequest
{
    public TransitionRuleConfig? Config { get; set; }
    public string? ConfigJson { get; set; }
    public bool? Enabled { get; set; }
    public int? Sort { get; set; }
    public string? Description { get; set; }
}

/// <summary>
/// 流转规则详情与列表 DTO。
/// </summary>
public sealed class TransitionRuleDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string SourcePage { get; init; } = string.Empty;
    public string TargetPage { get; init; } = string.Empty;
    public bool Enabled { get; init; }
    public int Sort { get; init; }
    public string? Description { get; init; }
    public string ConfigJson { get; init; } = string.Empty;
    public TransitionRuleConfig? Config { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// 自动推单执行日志 DTO。
/// </summary>
public sealed class PushLogDto
{
    public long Id { get; init; }
    public string RuleCode { get; init; } = string.Empty;
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public long? SourceLineId { get; init; }
    public string Event { get; init; } = string.Empty;
    public int Depth { get; init; }
    public string Status { get; init; } = string.Empty;
    public string TargetPage { get; init; } = string.Empty;
    public long? TargetId { get; init; }
    public long? TaskId { get; init; }
    public string? Error { get; init; }
    public string? TraceId { get; init; }
    public int Attempts { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// 预留：自动推单失败/草稿日志手工重试处理器（由 Wave 5A-2 注册具体实现）。
/// </summary>
public interface ITransitionPushRetryHandler
{
    Task<object?> RetryAsync(long pushLogId, CancellationToken ct = default);
}

/// <summary>
/// 预留：定时触发流转规则手工扫描处理器（由 Wave 5A-2 注册具体实现）。
/// </summary>
public interface ITransitionScheduleTrigger
{
    Task<object?> ScanAndTriggerAsync(CancellationToken ct = default);
}

/// <summary>
/// 流转规则保存请求验证器。
/// </summary>
public sealed class TransitionSaveRequestValidator : AbstractValidator<TransitionSaveRequest>
{
    public TransitionSaveRequestValidator()
    {
        RuleFor(x => x)
            .Must(x => x.Config is not null || !string.IsNullOrWhiteSpace(x.ConfigJson))
            .WithMessage("流转规则配置 config 或 configJson 不能为空");
    }
}
