using Admin.Server.Features.LowCode.Runtime;
using FluentValidation;

namespace Admin.Server.Features.System.Roles;

/// <summary>
/// 角色页面字段权限分组视图 DTO。
/// </summary>
public sealed class FieldPermPageDto
{
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public string PageName { get; init; } = string.Empty;
    public List<FieldPermGroupDto> Groups { get; init; } = [];
}

public sealed class FieldPermGroupDto
{
    public string TableCode { get; init; } = string.Empty;
    public string TableName { get; init; } = string.Empty;
    public int Role { get; init; }
    public List<FieldPermItemDto> Fields { get; init; } = [];
}

public sealed class FieldPermItemDto
{
    public string FieldPath { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public string Mode { get; init; } = FieldPermissionMode.Editable;
}

public sealed class SaveFieldPermsRequest
{
    public List<SaveFieldPermItem> Items { get; set; } = [];
}

public sealed class SaveFieldPermItem
{
    public string FieldPath { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
}

public sealed class SaveFieldPermsRequestValidator : AbstractValidator<SaveFieldPermsRequest>
{
    public SaveFieldPermsRequestValidator()
    {
        RuleFor(x => x.Items)
            .NotNull().WithMessage("字段权限配置列表不能为空");

        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.FieldPath)
                .NotEmpty().WithMessage("字段路径不能为空")
                .MaximumLength(128).WithMessage("字段路径长度不能超过128个字符");

            item.RuleFor(i => i.Mode)
                .Must(m => m is FieldPermissionMode.Hidden
                    or FieldPermissionMode.ReadOnly
                    or FieldPermissionMode.Editable)
                .WithMessage("字段权限模式必须为 Hidden、ReadOnly 或 Editable");
        });
    }
}
