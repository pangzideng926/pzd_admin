using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Auth;

public sealed class ServerTokenValidator(ISqlSugarClient db, IMemoryCache cache) : ITokenValidator
{
    public async Task<TokenValidationResult> ValidateAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        var userIdRaw = principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
                        ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!long.TryParse(userIdRaw, out var userId))
            return TokenValidationResult.Invalid("无效的用户标识");

        var iatRaw = principal.FindFirstValue(JwtRegisteredClaimNames.Iat)
                     ?? principal.FindFirstValue("iat");
        if (!long.TryParse(iatRaw, out var iatSeconds))
            return TokenValidationResult.Invalid("无效的令牌签发时间");

        var iatUtc = DateTimeOffset.FromUnixTimeSeconds(iatSeconds).UtcDateTime;
        var jti = principal.FindFirstValue(JwtRegisteredClaimNames.Jti)
                  ?? principal.FindFirstValue("jti");

        var effectiveIssuedAt = iatUtc;
        if (!string.IsNullOrWhiteSpace(jti)
            && cache.TryGetValue<DateTime>(PermissionCacheKeys.TokenIssuedKey(jti), out var exactIssuedUtc)
            && exactIssuedUtc > iatUtc)
        {
            effectiveIssuedAt = exactIssuedUtc;
        }

        var client = principal.FindFirstValue("client");
        if (string.IsNullOrWhiteSpace(client))
            return TokenValidationResult.Invalid("缺少终端类型声明");

        if (cache.TryGetValue<DateTime>(PermissionCacheKeys.TokenCutoffKey(userId, client), out var cutoffUtc)
            && effectiveIssuedAt < cutoffUtc)
        {
            return TokenValidationResult.Invalid("当前终端会话已注销");
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .FirstAsync(cancellationToken);

            if (user is null)
                return TokenValidationResult.Invalid("用户不存在");

            if (user.Status != 1)
                return TokenValidationResult.Invalid("用户已被禁用");

            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTime.UtcNow)
                return TokenValidationResult.Invalid("用户已被锁定");

            if (user.TokenInvalidBefore.HasValue && effectiveIssuedAt < user.TokenInvalidBefore.Value)
                return TokenValidationResult.Invalid("令牌已失效，请重新登录");

            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Id == user.TenantId && !t.IsDeleted)
                .FirstAsync(cancellationToken);

            if (tenant is null || tenant.Status != 1)
                return TokenValidationResult.Invalid("所属租户不存在或已禁用");

            if (tenant.ExpireAt.HasValue && tenant.ExpireAt.Value <= DateTime.UtcNow)
                return TokenValidationResult.Invalid("所属租户已过期");

            return TokenValidationResult.Valid();
        }
    }
}
