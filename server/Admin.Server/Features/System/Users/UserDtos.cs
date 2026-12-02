using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.System.Users;

public sealed class UserPageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public long? OrgId { get; set; }
    public int? Status { get; set; }
}

public sealed class UserDto
{
    public long Id { get; set; }
    public long TenantId { get; set; }
    public long? OrgId { get; set; }
    public string? OrgName { get; set; }
    public string Account { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public int Status { get; set; }
    public bool IsSuperAdmin { get; set; }
    public bool IsTenantAdmin { get; set; }
    public IReadOnlyList<long> RoleIds { get; set; } = [];
    public IReadOnlyList<long> PostIds { get; set; } = [];
    public IReadOnlyList<long> WarehouseIds { get; set; } = [];
    public IReadOnlyList<string> WarehouseNames { get; set; } = [];
    public DateTime CreatedAt { get; set; }
}

public sealed class UserSaveRequest
{
    public long? OrgId { get; set; }
    public string Account { get; set; } = string.Empty;
    public string? Password { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public int Status { get; set; } = 1;
    public List<long>? RoleIds { get; set; }
    public List<long>? PostIds { get; set; }
    public List<long>? WarehouseIds { get; set; }
}

public sealed class ResetPasswordRequest
{
    public string Password { get; set; } = string.Empty;
}

public sealed class ForceLogoutRequest
{
    public string? Client { get; set; }
}

public sealed class UserSaveRequestValidator : AbstractValidator<UserSaveRequest>
{
    public UserSaveRequestValidator()
    {
        RuleFor(x => x.Account)
            .NotEmpty().WithMessage("登录账号不能为空")
            .MaximumLength(64).WithMessage("登录账号长度不能超过64个字符");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("用户姓名不能为空")
            .MaximumLength(100).WithMessage("用户姓名长度不能超过100个字符");

        RuleFor(x => x.Phone)
            .MaximumLength(32).WithMessage("手机号长度不能超过32个字符");

        RuleFor(x => x.Email)
            .MaximumLength(128).WithMessage("邮箱长度不能超过128个字符");

        RuleFor(x => x.Password)
            .Must(p => !string.IsNullOrWhiteSpace(p)).WithMessage("密码不能为空白字符")
            .MinimumLength(6).WithMessage("密码长度至少 6 位")
            .MaximumLength(128).WithMessage("密码长度不能超过128个字符")
            .When(x => !string.IsNullOrEmpty(x.Password));

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("新密码不能为空")
            .Must(p => !string.IsNullOrWhiteSpace(p)).WithMessage("新密码不能为空白字符")
            .MinimumLength(6).WithMessage("新密码长度至少 6 位")
            .MaximumLength(128).WithMessage("密码长度不能超过128个字符");
    }
}
