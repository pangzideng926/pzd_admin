using FluentValidation;

namespace Admin.Server.Features.System.Actions;

public sealed record ActionDto(
    long Id,
    string Code,
    string Name,
    int Sort,
    bool IsBuiltin,
    string? Description,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed class ActionSaveRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Sort { get; set; } = 10;
    public string? Description { get; set; }
}

public sealed class ActionSaveRequestValidator : AbstractValidator<ActionSaveRequest>
{
    public ActionSaveRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("动作编码不能为空")
            .MaximumLength(32).WithMessage("动作编码长度不能超过32")
            .Matches("^[a-z][a-z0-9_]{0,31}$").WithMessage("动作编码必须以小写字母开头，仅含小写字母、数字或下划线");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("动作名称不能为空")
            .MaximumLength(64).WithMessage("动作名称长度不能超过64");

        RuleFor(x => x.Description)
            .MaximumLength(200).WithMessage("描述长度不能超过200");
    }
}
