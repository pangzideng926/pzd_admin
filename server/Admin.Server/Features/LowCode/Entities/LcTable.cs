using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

public static class LcTableRole
{
    public const int Main = 1;
    public const int Detail = 2;
}

public static class LcMetaStatus
{
    public const int Disabled = 0;
    public const int Active = 1;
}

[SugarTable("lc_table")]
public class LcTable : EntityBase
{
    [SugarColumn(ColumnName = "form_id")]
    public long FormId { get; set; }

    [SugarColumn(ColumnName = "role")]
    public int Role { get; set; } = LcTableRole.Main;

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "physical_name", Length = 128)]
    public string PhysicalName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = LcMetaStatus.Active;
}
