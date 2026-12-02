using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Users.Entities;

/// <summary>
/// 用户负责的仓库关联表（按用户分配仓库权限）。
/// </summary>
[SugarTable("sys_user_warehouse")]
public class SysUserWarehouse : EntityBase
{
    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }
}
