using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Roles.Entities;

[SugarTable("sys_role_org")]
public class SysRoleOrg : EntityBase
{
    [SugarColumn(ColumnName = "role_id")]
    public long RoleId { get; set; }

    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
