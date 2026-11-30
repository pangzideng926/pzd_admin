using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

public static class LcFormStatus
{
    public const int Draft = 0;
    public const int Published = 1;
}

[SugarTable("lc_form")]
public class LcForm : EntityBase
{
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = LcFormStatus.Draft;

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; }

    [SugarColumn(ColumnName = "design_json", ColumnDataType = "text")]
    public string DesignJson { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "schema_json", ColumnDataType = "text", IsNullable = true)]
    public string? SchemaJson { get; set; }

    [SugarColumn(ColumnName = "list_json", ColumnDataType = "text", IsNullable = true)]
    public string? ListJson { get; set; }

    [SugarColumn(ColumnName = "published_at", IsNullable = true)]
    public DateTime? PublishedAt { get; set; }

    [SugarColumn(ColumnName = "menu_id", IsNullable = true)]
    public long? MenuId { get; set; }
}
