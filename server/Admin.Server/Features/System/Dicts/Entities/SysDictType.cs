using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Dicts.Entities;

[SugarTable("sys_dict_type")]
public class SysDictType : EntityBase
{
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
