using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

[SugarTable("lc_column")]
public class LcColumn : EntityBase
{
    [SugarColumn(ColumnName = "table_id")]
    public long TableId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "data_type", Length = 32)]
    public string DataType { get; set; } = "string";

    [SugarColumn(ColumnName = "length", IsNullable = true)]
    public int? Length { get; set; }

    [SugarColumn(ColumnName = "precision", IsNullable = true)]
    public int? Precision { get; set; }

    [SugarColumn(ColumnName = "scale", IsNullable = true)]
    public int? Scale { get; set; }

    [SugarColumn(ColumnName = "required")]
    public bool Required { get; set; }

    [SugarColumn(ColumnName = "is_unique")]
    public bool Unique { get; set; }

    [SugarColumn(ColumnName = "default_value", Length = 500, IsNullable = true)]
    public string? DefaultValue { get; set; }

    [SugarColumn(ColumnName = "dict_code", Length = 64, IsNullable = true)]
    public string? DictCode { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = LcMetaStatus.Active;

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }
}
