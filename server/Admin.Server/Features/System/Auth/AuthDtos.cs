using Admin.Framework.Auth;
using Admin.Server.Features.System.Menus;
using FluentValidation;

namespace Admin.Server.Features.System.Auth;

public sealed class LoginRequest
{
    public string TenantCode { get; set; } = string.Empty;
    public string Account { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string? Client { get; set; }
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.TenantCode)
            .NotEmpty().WithMessage("租户编码不能为空");

        RuleFor(x => x.Account)
            .NotEmpty().WithMessage("账号不能为空");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("密码不能为空");

        RuleFor(x => x.Client)
            .Must(c => string.IsNullOrWhiteSpace(c)
                       || string.Equals(c.Trim(), AuthClients.Web, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(c.Trim(), AuthClients.App, StringComparison.OrdinalIgnoreCase))
            .WithMessage("终端类型只能为 web 或 app");
    }
}

public sealed class RefreshTokenRequest
{
    public string RefreshToken { get; set; } = string.Empty;
}

public sealed class RefreshTokenRequestValidator : AbstractValidator<RefreshTokenRequest>
{
    public RefreshTokenRequestValidator()
    {
        RuleFor(x => x.RefreshToken)
            .NotEmpty().WithMessage("刷新令牌不能为空");
    }
}

public sealed class LogoutRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class ChangePasswordRequest
{
    public string OldPassword { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.OldPassword)
            .NotEmpty().WithMessage("原密码不能为空");

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithMessage("新密码不能为空")
            .Must(p => !string.IsNullOrWhiteSpace(p)).WithMessage("新密码不能为空白字符")
            .MinimumLength(6).WithMessage("新密码长度至少 6 位")
            .MaximumLength(128).WithMessage("密码长度不能超过128个字符");
    }
}

public sealed record TokenPairDto(string AccessToken, string RefreshToken, int ExpiresIn);

public sealed record UserProfileDto(
    long Id,
    long TenantId,
    long? OrgId,
    string Account,
    string Name,
    string? Phone,
    string? Email,
    int Status,
    bool IsSuperAdmin,
    bool IsTenantAdmin,
    string? TenantName = null,
    string? TenantCode = null);

public sealed record MeResponseDto(
    UserProfileDto User,
    IReadOnlyList<MenuTreeNodeDto> Menus,
    IReadOnlyList<string> Permissions,
    bool EnableMes = false,
    string? TenantName = null,
    string? TenantCode = null);
