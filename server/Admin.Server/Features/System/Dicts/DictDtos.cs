using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.System.Dicts;

public sealed class DictPageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed class DictTypeDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Status { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class DictTypeSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
}

public sealed class DictDataDto
{
    public long Id { get; set; }
    public long DictTypeId { get; set; }
    public string DictCode { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Color { get; set; }
    public int Sort { get; set; }
    public int Status { get; set; }
    public string? Remark { get; set; }
}

public sealed class DictDataSaveRequest
{
    public long DictTypeId { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Color { get; set; }
    public int Sort { get; set; }
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
}

public sealed class DictTypeSaveRequestValidator : AbstractValidator<DictTypeSaveRequest>
{
    public DictTypeSaveRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("字典名称不能为空")
            .MaximumLength(100).WithMessage("字典名称长度不能超过100个字符");

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("字典编码不能为空")
            .MaximumLength(64).WithMessage("字典编码长度不能超过64个字符");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}

public sealed class DictDataSaveRequestValidator : AbstractValidator<DictDataSaveRequest>
{
    public DictDataSaveRequestValidator()
    {
        RuleFor(x => x.DictTypeId)
            .GreaterThan(0).WithMessage("字典类型不能为空");

        RuleFor(x => x.Label)
            .NotEmpty().WithMessage("字典标签不能为空")
            .MaximumLength(100).WithMessage("字典标签长度不能超过100个字符");

        RuleFor(x => x.Value)
            .NotEmpty().WithMessage("字典键值不能为空")
            .MaximumLength(100).WithMessage("字典键值长度不能超过100个字符");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}
