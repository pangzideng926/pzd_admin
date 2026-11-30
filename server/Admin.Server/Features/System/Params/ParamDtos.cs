using FluentValidation;

namespace Admin.Server.Features.System.Params;

public sealed class ParamQuery
{
    public string? Module { get; set; }
    public string? Keyword { get; set; }
}

public sealed class ParamValueDto
{
    public long Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string ScopeType { get; set; } = string.Empty;
    public long ScopeId { get; set; }
    public string Value { get; set; } = string.Empty;
    public long UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class ParamDefWithValuesDto
{
    public long Id { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string ValueType { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public IReadOnlyList<string> Scopes { get; set; } = [];
    public IReadOnlyList<ParamEnumOption>? EnumOptions { get; set; }
    public string? Description { get; set; }
    public string? GlobalValue { get; set; }
    public string EffectiveGlobalValue { get; set; } = string.Empty;
    public int OverrideCount { get; set; }
    public List<ParamValueDto> Values { get; set; } = [];
}

public sealed class ParamModuleGroupDto
{
    public string Module { get; set; } = string.Empty;
    public List<ParamDefWithValuesDto> Items { get; set; } = [];
}

public sealed class ParamValueSaveRequest
{
    public string ScopeType { get; set; } = ParamScopeTypes.Global;
    public long ScopeId { get; set; }
    public string Value { get; set; } = string.Empty;
}

public sealed class ParamValueSaveRequestValidator : AbstractValidator<ParamValueSaveRequest>
{
    public ParamValueSaveRequestValidator()
    {
        RuleFor(x => x.ScopeType)
            .NotEmpty().WithMessage("覆盖维度不能为空")
            .MaximumLength(32).WithMessage("覆盖维度长度不能超过32个字符");

        RuleFor(x => x.Value)
            .NotNull().WithMessage("参数值不能为空")
            .MaximumLength(500).WithMessage("参数值长度不能超过500个字符");
    }
}
