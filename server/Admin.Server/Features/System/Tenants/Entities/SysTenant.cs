using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Tenants.Entities;

[SugarTable("sys_tenant")]
public class SysTenant : PlatformEntityBase
{
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "expire_at", IsNullable = true)]
    public DateTime? ExpireAt { get; set; }

    [SugarColumn(ColumnName = "admin_user_id", IsNullable = true)]
    public long? AdminUserId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    /// <summary>是否启用 MES 生产制造模块（默认关闭，按租户开关）。</summary>
    [SugarColumn(ColumnName = "enable_mes", DefaultValue = "0")]
    public bool EnableMes { get; set; }
}
