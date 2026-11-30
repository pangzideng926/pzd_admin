namespace Admin.Framework.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "pzd-admin";
    public string Audience { get; set; } = "pzd-admin-client";
    public string SigningKey { get; set; } = "pzd-admin-dev-signing-key-must-be-at-least-32-chars";
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 7;
}
