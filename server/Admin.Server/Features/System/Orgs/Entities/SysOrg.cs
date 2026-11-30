using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Orgs.Entities;

[SugarTable("sys_org")]
public class SysOrg : EntityBase
{
    [SugarColumn(ColumnName = "parent_id")]
    public long ParentId { get; set; }

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "type")]
    public int Type { get; set; } = 1;

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "tree_path", Length = 500)]
    public string TreePath { get; set; } = "/";

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;
}
