using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Admin.Framework.Auth;

public sealed record JwtUserClaims(
    long UserId,
    long TenantId,
    long OrgId,
    string Account,
    string Client,
    bool IsSuperAdmin,
    bool IsTenantAdmin);

public sealed record AccessTokenResult(string Token, string Jti, DateTime ExpiresAt);

public sealed class JwtTokenService(IOptions<JwtOptions> options)
{
    private readonly JwtOptions _options = options.Value;

    public AccessTokenResult CreateAccessToken(JwtUserClaims user)
    {
        var now = DateTime.UtcNow;
        var expiresAt = now.AddMinutes(_options.AccessTokenMinutes);
        var jti = Guid.NewGuid().ToString("N");
        var iat = new DateTimeOffset(now).ToUnixTimeSeconds();

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.UserId.ToString(CultureInfo.InvariantCulture)),
            new("tenant_id", user.TenantId.ToString(CultureInfo.InvariantCulture)),
            new("org_id", user.OrgId.ToString(CultureInfo.InvariantCulture)),
            new("account", user.Account),
            new("client", user.Client),
            new("is_super_admin", user.IsSuperAdmin ? "true" : "false"),
            new("is_tenant_admin", user.IsTenantAdmin ? "true" : "false"),
            new(JwtRegisteredClaimNames.Jti, jti),
            new(JwtRegisteredClaimNames.Iat, iat.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now,
            expires: expiresAt,
            signingCredentials: creds);

        var tokenString = new JwtSecurityTokenHandler().WriteToken(token);
        return new AccessTokenResult(tokenString, jti, expiresAt);
    }

    public static string GenerateRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncoder.Encode(bytes);
    }

    public static string HashRefreshToken(string rawToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(rawToken);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexStringLower(hash);
    }
}
