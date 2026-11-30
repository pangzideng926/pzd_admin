using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Roles.Entities;

[SugarTable("sys_role_menu")]
public class SysRoleMenu : EntityBase
{
    [SugarColumn(ColumnName = "role_id")]
    public long RoleId { get; set; }

    [SugarColumn(ColumnName = "menu_id")]
    public long MenuId { get; set; }
}
