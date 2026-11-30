using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Auth.Entities;

[SugarTable("sys_refresh_token")]
public class SysRefreshToken : EntityBase
{
    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnName = "client", Length = 32)]
    public string Client { get; set; } = AuthClients.Web;

    [SugarColumn(ColumnName = "token_hash", Length = 128)]
    public string TokenHash { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "expire_at")]
    public DateTime ExpireAt { get; set; }

    [SugarColumn(ColumnName = "revoked_at", IsNullable = true)]
    public DateTime? RevokedAt { get; set; }

    [SugarColumn(ColumnName = "replaced_by", Length = 128, IsNullable = true)]
    public string? ReplacedBy { get; set; }

    [SugarColumn(ColumnName = "family_id", Length = 64)]
    public string FamilyId { get; set; } = string.Empty;
}
