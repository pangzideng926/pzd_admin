using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.System.Posts;

public sealed class PostPageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed class PostDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Sort { get; set; }
    public int Status { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class PostSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Sort { get; set; }
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
}

public sealed class PostSaveRequestValidator : AbstractValidator<PostSaveRequest>
{
    public PostSaveRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("岗位名称不能为空")
            .MaximumLength(100).WithMessage("岗位名称长度不能超过100个字符");

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("岗位编码不能为空")
            .MaximumLength(64).WithMessage("岗位编码长度不能超过64个字符");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}
