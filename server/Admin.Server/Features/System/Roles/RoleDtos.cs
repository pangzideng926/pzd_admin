using Admin.Framework.DataScope;
using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.System.Roles;

public sealed class RolePageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed class RoleDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public DataScopeType DataScope { get; set; }
    public int Sort { get; set; }
    public int Status { get; set; }
    public string? Remark { get; set; }
    public IReadOnlyList<long>? MenuIds { get; set; }
    public IReadOnlyList<long>? OrgIds { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class RoleSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public DataScopeType DataScope { get; set; } = DataScopeType.Self;
    public int Sort { get; set; }
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
    public List<long>? MenuIds { get; set; }
    public List<long>? OrgIds { get; set; }
}

public sealed class RoleSaveRequestValidator : AbstractValidator<RoleSaveRequest>
{
    public RoleSaveRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("角色名称不能为空")
            .MaximumLength(100).WithMessage("角色名称长度不能超过100个字符");

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("角色编码不能为空")
            .MaximumLength(64).WithMessage("角色编码长度不能超过64个字符");

        RuleFor(x => x.DataScope)
            .IsInEnum().WithMessage("无效的数据权限范围");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}
