using System.Text.Json;
using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.LowCode.Designs;

public sealed class LowCodeFormPageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed class LowCodeFormDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int Status { get; init; }
    public int Version { get; init; }
    public string DesignJson { get; init; } = string.Empty;
    public string? SchemaJson { get; init; }
    public string? ListJson { get; init; }
    public DateTime? PublishedAt { get; init; }
    public long? MenuId { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class LowCodeFormCreateRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DesignJson { get; set; } = string.Empty;
    public string? SchemaJson { get; set; }
    public string? ListJson { get; set; }
}

public sealed class LowCodeFormUpdateRequest
{
    public string Name { get; set; } = string.Empty;
    public string DesignJson { get; set; } = string.Empty;
    public string? SchemaJson { get; set; }
    public string? ListJson { get; set; }
}

public sealed class LowCodeFormCreateRequestValidator : AbstractValidator<LowCodeFormCreateRequest>
{
    public LowCodeFormCreateRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("表单编码不能为空")
            .MaximumLength(30).WithMessage("表单编码长度不能超过30个字符")
            .Matches(LowCodeMetaValidator.CodePattern).WithMessage("表单编码必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("表单名称不能为空")
            .MaximumLength(100).WithMessage("表单名称长度不能超过100个字符");

        RuleFor(x => x.DesignJson)
            .NotEmpty().WithMessage("设计模型不能为空");
    }
}

public sealed class LowCodeFormUpdateRequestValidator : AbstractValidator<LowCodeFormUpdateRequest>
{
    public LowCodeFormUpdateRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("表单名称不能为空")
            .MaximumLength(100).WithMessage("表单名称长度不能超过100个字符");

        RuleFor(x => x.DesignJson)
            .NotEmpty().WithMessage("设计模型不能为空");
    }
}

public sealed class FormDesignModel
{
    public FormLayoutModel? Layout { get; set; }
    public MainTableDesignModel? Main { get; set; }
    public List<SubTableDesignModel>? Details { get; set; }
    public List<SectionDesignModel>? Sections { get; set; }
}

public sealed class FormLayoutModel
{
    public int Columns { get; set; } = 2;
    public int LabelWidth { get; set; } = 120;
}

public sealed class MainTableDesignModel
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<FieldDesignModel>? Fields { get; set; }
}

public sealed class SubTableDesignModel
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<FieldDesignModel>? Columns { get; set; }
}

public sealed class SectionDesignModel
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int? Sort { get; set; }
}

public sealed class FieldDesignModel
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Widget { get; set; } = "input";
    public string DataType { get; set; } = "string";
    public int? Length { get; set; }
    public int? Precision { get; set; }
    public int? Scale { get; set; }
    public bool Required { get; set; }
    public bool Unique { get; set; }
    public JsonElement? DefaultValue { get; set; }
    public string? DictCode { get; set; }
    public string? Placeholder { get; set; }
    public int? Span { get; set; }
    public string? SectionId { get; set; }
    public FieldListConfigModel? List { get; set; }
}

public sealed class FieldListConfigModel
{
    public bool Show { get; set; }
    public bool Search { get; set; }
    public bool Sortable { get; set; }
    public int? Width { get; set; }
}
