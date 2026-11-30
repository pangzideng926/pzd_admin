using Admin.Framework.Web;
using Admin.Server.Features.System.SerialRules.Entities;
using FluentValidation;

namespace Admin.Server.Features.System.SerialRules;

public sealed class SerialRulePageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? ResetBy { get; set; }
}

public sealed class SerialRuleDto
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Pattern { get; set; } = string.Empty;
    public string ResetBy { get; set; } = SerialResetBy.Never;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class SerialRuleSaveRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Pattern { get; set; } = string.Empty;
    public string ResetBy { get; set; } = SerialResetBy.Never;
}

public sealed class SerialRulePreviewRequest
{
    public string? Pattern { get; set; }
    public long? Seq { get; set; }
}

public sealed class SerialRulePreviewDto
{
    public string Code { get; set; } = string.Empty;
    public string Pattern { get; set; } = string.Empty;
    public string ResetBy { get; set; } = SerialResetBy.Never;
    public string Period { get; set; } = string.Empty;
    public long NextSeq { get; set; }
    public string Preview { get; set; } = string.Empty;
}

public sealed class SerialRuleSaveRequestValidator : AbstractValidator<SerialRuleSaveRequest>
{
    public SerialRuleSaveRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("规则编码不能为空")
            .MaximumLength(64).WithMessage("规则编码长度不能超过64")
            .Matches("^[a-zA-Z][a-zA-Z0-9_:-]{0,63}$").WithMessage("规则编码必须以字母开头，仅含字母、数字、下划线、冒号或连字符");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("规则名称不能为空")
            .MaximumLength(100).WithMessage("规则名称长度不能超过100");

        RuleFor(x => x.Pattern)
            .NotEmpty().WithMessage("编号格式不能为空")
            .MaximumLength(128).WithMessage("编号格式长度不能超过128")
            .Must(SerialRuleCodeHelper.HasValidSeqToken).WithMessage("编号格式必须包含有效的 {seq} 或 {seq:1-12} 占位符");

        RuleFor(x => x.ResetBy)
            .NotEmpty().WithMessage("重置周期不能为空")
            .Must(r => SerialResetBy.All.Contains(r?.Trim() ?? string.Empty))
            .WithMessage("重置周期必须为 Never、Day、Month 或 Year");
    }
}
