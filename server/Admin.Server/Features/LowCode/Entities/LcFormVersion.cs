using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

[SugarTable("lc_form_version")]
public class LcFormVersion : EntityBase
{
    [SugarColumn(ColumnName = "form_id")]
    public long FormId { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; }

    [SugarColumn(ColumnName = "design_json", ColumnDataType = "text")]
    public string DesignJson { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "meta_json", ColumnDataType = "text")]
    public string MetaJson { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "published_by")]
    public long PublishedBy { get; set; }

    [SugarColumn(ColumnName = "published_at")]
    public DateTime PublishedAt { get; set; }
}
