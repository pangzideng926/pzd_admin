using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Roles.Entities;

/// <summary>
/// 角色字段权限实体，对应表 <c>sys_field_perm</c>。
/// </summary>
[SugarTable("sys_field_perm")]
public class SysFieldPerm : EntityBase
{
    [SugarColumn(ColumnName = "role_id")]
    public long RoleId { get; set; }

    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    [SugarColumn(ColumnName = "field_path", Length = 128)]
    public string FieldPath { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "mode", Length = 16)]
    public string Mode { get; set; } = "Editable";
}
