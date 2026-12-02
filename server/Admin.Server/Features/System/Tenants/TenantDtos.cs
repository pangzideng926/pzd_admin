using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.System.Tenants;

public sealed class TenantQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed record TenantDto(
    long Id,
    string Name,
    string Code,
    int Status,
    bool EnableMes,
    DateTime? ExpireAt,
    long? AdminUserId,
    DateTime CreatedAt);

public sealed class TenantSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public int Status { get; set; } = 1;
    public bool EnableMes { get; set; }
    public DateTime? ExpireAt { get; set; }
    public string? AdminAccount { get; set; }
    public string? AdminPassword { get; set; }
    public string? AdminName { get; set; }
}

public sealed class TenantSaveRequestValidator : AbstractValidator<TenantSaveRequest>
{
    public TenantSaveRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("租户名称不能为空")
            .MaximumLength(100).WithMessage("租户名称长度不能超过100");

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("租户编码不能为空")
            .MaximumLength(64).WithMessage("租户编码长度不能超过64");

        RuleFor(x => x.Status)
            .Must(s => s is 0 or 1).WithMessage("租户状态只能为 0 或 1");

        RuleFor(x => x.AdminPassword)
            .MinimumLength(6).WithMessage("管理员密码长度至少 6 位")
            .When(x => !string.IsNullOrEmpty(x.AdminPassword));
    }
}

public sealed class SetTenantMenusRequest
{
    public List<long> MenuIds { get; set; } = [];
}

public sealed class SetTenantMenusRequestValidator : AbstractValidator<SetTenantMenusRequest>
{
    public SetTenantMenusRequestValidator()
    {
        RuleFor(x => x.MenuIds)
            .NotNull().WithMessage("菜单ID列表不能为空");
    }
}
