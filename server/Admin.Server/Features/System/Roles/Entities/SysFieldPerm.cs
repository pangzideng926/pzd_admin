using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Roles.Entities;

[SugarTable("sys_field_perm")]
public class SysFieldPerm : EntityBase
{
    [SugarColumn(ColumnName = "role_id")]
    public long RoleId { get; set; }

    [SugarColumn(ColumnName = "form_id")]
    public long FormId { get; set; }

    [SugarColumn(ColumnName = "field_path", Length = 128)]
    public string FieldPath { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "mode", Length = 16)]
    public string Mode { get; set; } = "Editable";
}
