using System.Text.Json;
using FluentValidation;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 用户查询方案响应 DTO。
/// </summary>
public sealed class UserSchemeDto
{
    public long Id { get; init; }
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string QueryJson { get; init; } = "{}";
    public bool IsDefault { get; init; }
    public int Sort { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// 新增或更新查询方案请求。
/// </summary>
public sealed class SaveUserSchemeRequest
{
    /// <summary>方案名称。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>查询条件 JSON 字符串。</summary>
    public string? QueryJson { get; set; }

    /// <summary>可选结构化查询条件对象（当 QueryJson 未传时自动序列化）。</summary>
    public JsonElement? Query { get; set; }

    /// <summary>是否设为默认方案。</summary>
    public bool IsDefault { get; set; }

    /// <summary>排序号。</summary>
    public int Sort { get; set; }
}

/// <summary>
/// 用户列展示单项配置 DTO。
/// </summary>
public sealed class UserColumnItemDto
{
    /// <summary>列字段编码。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>是否可见。</summary>
    public bool Visible { get; set; } = true;

    /// <summary>列宽（像素）。</summary>
    public int? Width { get; set; }

    /// <summary>固定位置：left | right | null。</summary>
    public string? Pin { get; set; }
}

/// <summary>
/// 用户列偏好响应 DTO。
/// </summary>
public sealed class UserColumnsDto
{
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public List<UserColumnItemDto> Columns { get; init; } = [];
    public bool ShowSystemFields { get; init; }

    /// <summary>是否显示列表“本页合计”（null 表示跟随页面配置默认值）。</summary>
    public bool? ShowPageSummary { get; init; }

    /// <summary>是否显示列表“全部合计”（null 表示跟随页面配置默认值）。</summary>
    public bool? ShowTotalSummary { get; init; }
}

/// <summary>
/// 保存用户列偏好请求。
/// </summary>
public sealed class SaveUserColumnsRequest
{
    /// <summary>有序的列偏好列表。</summary>
    public List<UserColumnItemDto>? Columns { get; set; }

    /// <summary>兼容直接传入列配置 JSON 字符串。</summary>
    public string? ColumnsJson { get; set; }

    /// <summary>是否显示系统字段。</summary>
    public bool ShowSystemFields { get; set; }

    /// <summary>是否显示列表“本页合计”（null 表示跟随页面配置默认值）。</summary>
    public bool? ShowPageSummary { get; set; }

    /// <summary>是否显示列表“全部合计”（null 表示跟随页面配置默认值）。</summary>
    public bool? ShowTotalSummary { get; set; }
}

/// <summary>
/// 保存查询方案请求校验器。
/// </summary>
public sealed class SaveUserSchemeRequestValidator : AbstractValidator<SaveUserSchemeRequest>
{
    public SaveUserSchemeRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("查询方案名称不能为空")
            .MaximumLength(100).WithMessage("查询方案名称长度不能超过100个字符");
    }
}

/// <summary>
/// 保存用户列偏好请求校验器。
/// </summary>
public sealed class SaveUserColumnsRequestValidator : AbstractValidator<SaveUserColumnsRequest>
{
    public SaveUserColumnsRequestValidator()
    {
        RuleForEach(x => x.Columns).ChildRules(col =>
        {
            col.RuleFor(c => c.Code)
                .NotEmpty().WithMessage("列编码不能为空")
                .MaximumLength(64).WithMessage("列编码长度不能超过64个字符");

            col.RuleFor(c => c.Width)
                .InclusiveBetween(40, 2000)
                .When(c => c.Width.HasValue)
                .WithMessage("列宽必须在 40 到 2000 之间");

            col.RuleFor(c => c.Pin)
                .Must(p => string.IsNullOrEmpty(p) || p is "left" or "right")
                .WithMessage("列固定方式仅支持 left 或 right");
        });
    }
}
