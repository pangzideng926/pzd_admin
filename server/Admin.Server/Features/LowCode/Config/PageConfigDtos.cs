using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Ddl;
using FluentValidation;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 低代码页面分页查询参数。
/// </summary>
public sealed class PageListQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

/// <summary>
/// 低代码页面详情与列表返回 DTO。
/// </summary>
public sealed class PageDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = "business";
    public string Storage { get; init; } = "auto";
    public string? SystemSource { get; init; }
    public int Status { get; init; }
    public int PublishedVersion { get; init; }
    public string DraftJson { get; init; } = string.Empty;
    public PageConfig? Config { get; init; }
    public DateTime? PublishedAt { get; init; }
    public long? MenuId { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// 低代码页面历史发布版本 DTO。
/// </summary>
public sealed class PageVersionDto
{
    public long Id { get; init; }
    public long PageId { get; init; }
    public int Version { get; init; }
    public string ConfigJson { get; init; } = string.Empty;
    public PageConfig? Config { get; init; }
    public string DdlJson { get; init; } = string.Empty;
    public IReadOnlyList<DdlChangeItem> Changes { get; init; } = [];
    public long PublishedBy { get; init; }
    public DateTime PublishedAt { get; init; }
    public DateTime CreatedAt { get; init; }
}

/// <summary>
/// 新增/保存草稿请求（支持直接传 <see cref="Config"/> 对象或 <see cref="DraftJson"/> 字符串）。
/// </summary>
public sealed class PageSaveRequest
{
    public PageConfig? Config { get; set; }
    public string? DraftJson { get; set; }
}

/// <summary>
/// 页面保存请求验证器。
/// </summary>
public sealed class PageSaveRequestValidator : AbstractValidator<PageSaveRequest>
{
    public PageSaveRequestValidator()
    {
        RuleFor(x => x)
            .Must(x => x.Config is not null || !string.IsNullOrWhiteSpace(x.DraftJson))
            .WithMessage("页面配置 config 或 draftJson 不能为空");
    }
}
