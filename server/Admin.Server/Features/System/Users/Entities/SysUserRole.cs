using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Users.Entities;

[SugarTable("sys_user_role")]
public class SysUserRole : EntityBase
{
    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnName = "role_id")]
    public long RoleId { get; set; }
}
