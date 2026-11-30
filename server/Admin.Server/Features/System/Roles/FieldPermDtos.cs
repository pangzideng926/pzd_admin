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

/// <summary>
/// 页面维度“角色 × 字段”权限矩阵中的角色简要 DTO。
/// </summary>
public sealed class PageFieldPermRoleDto
{
    public long RoleId { get; init; }
    public string RoleCode { get; init; } = string.Empty;
    public string RoleName { get; init; } = string.Empty;
}

/// <summary>
/// 页面维度“角色 × 字段”权限矩阵响应 DTO。
/// </summary>
public sealed class PageFieldPermMatrixDto
{
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public string PageName { get; init; } = string.Empty;
    public List<PageFieldPermRoleDto> Roles { get; init; } = [];
    public List<FieldPermGroupDto> Groups { get; init; } = [];

    /// <summary>矩阵映射：外层键为角色 ID 字符串，内层键为字段路径，值为权限模式。</summary>
    public Dictionary<string, Dictionary<string, string>> Matrix { get; init; } =
        new(StringComparer.Ordinal);
}

/// <summary>
/// 保存页面“角色 × 字段”权限矩阵请求。
/// </summary>
public sealed class SavePageFieldPermsRequest
{
    public List<SavePageFieldPermItem> Items { get; set; } = [];
}

/// <summary>
/// 页面维度单条“角色 × 字段”权限配置项。
/// </summary>
public sealed class SavePageFieldPermItem
{
    public long RoleId { get; set; }
    public string FieldPath { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
}

/// <summary>
/// 保存页面“角色 × 字段”权限矩阵请求校验器。
/// </summary>
public sealed class SavePageFieldPermsRequestValidator : AbstractValidator<SavePageFieldPermsRequest>
{
    public SavePageFieldPermsRequestValidator()
    {
        RuleFor(x => x.Items)
            .NotNull().WithMessage("字段权限矩阵配置列表不能为空");

        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.RoleId)
                .GreaterThan(0).WithMessage("角色 ID 无效");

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
