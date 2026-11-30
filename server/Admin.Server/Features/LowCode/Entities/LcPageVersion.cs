using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码页面发布版本快照实体，对应表 <c>lc_page_version</c>。
/// </summary>
[SugarTable("lc_page_version")]
public class LcPageVersion : EntityBase
{
    /// <summary>所属页面 ID。</summary>
    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    /// <summary>递增版本号（从 1 开始）。</summary>
    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; }

    /// <summary>发布时的 PageConfig 完整快照 JSON。</summary>
    [SugarColumn(ColumnName = "config_json", ColumnDataType = "text")]
    public string ConfigJson { get; set; } = string.Empty;

    /// <summary>本次发布执行的 DDL 变更记录 JSON。</summary>
    [SugarColumn(ColumnName = "ddl_json", ColumnDataType = "text")]
    public string DdlJson { get; set; } = string.Empty;

    /// <summary>发布人用户 ID。</summary>
    [SugarColumn(ColumnName = "published_by")]
    public long PublishedBy { get; set; }

    /// <summary>发布时间（UTC）。</summary>
    [SugarColumn(ColumnName = "published_at")]
    public DateTime PublishedAt { get; set; }
}
