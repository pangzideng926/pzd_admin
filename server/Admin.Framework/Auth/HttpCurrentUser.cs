using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Admin.Framework.Auth;

public sealed class HttpCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => httpContextAccessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated ?? false;

    public long? UserId => ParseLongClaim("sub") ?? ParseLongClaim(ClaimTypes.NameIdentifier);

    public long? TenantId => ParseLongClaim("tenant_id");

    public long? OrgId => ParseLongClaim("org_id");

    public string? Account => Principal?.FindFirstValue("account");

    public string? Client => Principal?.FindFirstValue("client");

    public bool IsSuperAdmin => ParseBoolClaim("is_super_admin");

    public bool IsTenantAdmin => ParseBoolClaim("is_tenant_admin");

    public string? Jti => Principal?.FindFirstValue(JwtRegisteredClaimNames.Jti) ?? Principal?.FindFirstValue("jti");

    private long? ParseLongClaim(string claimType)
    {
        var value = Principal?.FindFirstValue(claimType);
        return long.TryParse(value, out var parsed) ? parsed : null;
    }

    private bool ParseBoolClaim(string claimType)
    {
        var value = Principal?.FindFirstValue(claimType);
        return bool.TryParse(value, out var parsed) && parsed;
    }
}
