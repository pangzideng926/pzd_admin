namespace Admin.Framework.Auth;

public interface ICurrentUser
{
    long? UserId { get; }
    long? TenantId { get; }
    long? OrgId { get; }
    string? Account { get; }
    string? Client { get; }
    bool IsAuthenticated { get; }
    bool IsSuperAdmin { get; }
    bool IsTenantAdmin { get; }
    string? Jti { get; }
}
