using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;

namespace Admin.Server.Features.LowCode.Publish;

/// <summary>
/// 发布页面请求体。
/// </summary>
public sealed class PublishPageRequest
{
    /// <summary>是否二次确认执行有损结构变更。</summary>
    public bool ConfirmDestructive { get; set; }
}

/// <summary>
/// 配置级/字段级变更明细项（补充物理 DDL 变更之外的页面配置差异预览）。
/// </summary>
public sealed record ConfigChangeItem(
    string Scope,
    string TargetCode,
    string TargetLabel,
    string ChangeType,
    string FieldLabel,
    string? Before,
    string? After,
    string Description);

/// <summary>
/// 发布预览返回 DTO。
/// </summary>
public sealed class PublishPreviewDto
{
    public bool HasDestructiveChanges { get; init; }
    public IReadOnlyList<DdlChangeItem> Changes { get; init; } = [];
    public bool HasConfigChanges { get; init; }
    public IReadOnlyList<ConfigChangeItem> ConfigChanges { get; init; } = [];
}

/// <summary>
/// 页面发布结果封装（区分“待二次确认”与“发布成功”）。
/// </summary>
public sealed class PublishOutcome
{
    public bool RequiresConfirmation { get; init; }
    public IReadOnlyList<DdlChangeItem> Changes { get; init; } = [];
    public PageDto? Page { get; init; }

    public static PublishOutcome NeedConfirmation(IReadOnlyList<DdlChangeItem> changes)
        => new()
        {
            RequiresConfirmation = true,
            Changes = changes
        };

    public static PublishOutcome Succeeded(PageDto page, IReadOnlyList<DdlChangeItem> changes)
        => new()
        {
            RequiresConfirmation = false,
            Changes = changes,
            Page = page
        };
}
