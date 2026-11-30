using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Users.Entities;

[SugarTable("sys_user_post")]
public class SysUserPost : EntityBase
{
    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnName = "post_id")]
    public long PostId { get; set; }
}
