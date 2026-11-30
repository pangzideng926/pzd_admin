using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Roles.Entities;

[SugarTable("sys_role")]
public class SysRole : EntityBase
{
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "data_scope")]
    public DataScopeType DataScope { get; set; } = DataScopeType.Self;

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
