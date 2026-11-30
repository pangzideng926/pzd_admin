using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Users.Entities;

[SugarTable("sys_user")]
public class SysUser : EntityBase, IOrgScoped
{
    [SugarColumn(ColumnName = "account", Length = 64)]
    public string Account { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "password_hash", Length = 200)]
    public string PasswordHash { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "phone", Length = 32, IsNullable = true)]
    public string? Phone { get; set; }

    [SugarColumn(ColumnName = "email", Length = 128, IsNullable = true)]
    public string? Email { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "is_super_admin")]
    public bool IsSuperAdmin { get; set; }

    [SugarColumn(ColumnName = "is_tenant_admin")]
    public bool IsTenantAdmin { get; set; }

    [SugarColumn(ColumnName = "lockout_end", IsNullable = true)]
    public DateTime? LockoutEnd { get; set; }

    [SugarColumn(ColumnName = "failed_count")]
    public int FailedCount { get; set; }

    [SugarColumn(ColumnName = "token_invalid_before", IsNullable = true)]
    public DateTime? TokenInvalidBefore { get; set; }
}
