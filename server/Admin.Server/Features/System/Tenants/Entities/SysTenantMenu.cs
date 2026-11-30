using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Tenants.Entities;

[SugarTable("sys_tenant_menu")]
public class SysTenantMenu : EntityBase
{
    [SugarColumn(ColumnName = "menu_id")]
    public long MenuId { get; set; }
}
