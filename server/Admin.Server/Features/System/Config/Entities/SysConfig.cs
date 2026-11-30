using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Config.Entities;

[SugarTable("sys_config")]
public class SysConfig : EntityBase
{
    [SugarColumn(ColumnName = "config_key", Length = 128)]
    public string ConfigKey { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "config_value", Length = 1000)]
    public string ConfigValue { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
