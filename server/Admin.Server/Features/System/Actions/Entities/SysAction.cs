using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Actions.Entities;

/// <summary>
/// 系统权限动作字典实体（内置 9 动作及超管扩展动作）。
/// </summary>
[SugarTable("sys_action")]
public class SysAction : PlatformEntityBase
{
    [SugarColumn(ColumnName = "code", Length = 32)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 64)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "is_builtin")]
    public bool IsBuiltin { get; set; }

    [SugarColumn(ColumnName = "description", Length = 200, IsNullable = true)]
    public string? Description { get; set; }
}
