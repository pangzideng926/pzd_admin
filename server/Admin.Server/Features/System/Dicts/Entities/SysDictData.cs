using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Dicts.Entities;

[SugarTable("sys_dict_data")]
public class SysDictData : EntityBase
{
    [SugarColumn(ColumnName = "dict_type_id")]
    public long DictTypeId { get; set; }

    [SugarColumn(ColumnName = "label", Length = 100)]
    public string Label { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "value", Length = 100)]
    public string Value { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "tag_color", Length = 32, IsNullable = true)]
    public string? TagColor { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
