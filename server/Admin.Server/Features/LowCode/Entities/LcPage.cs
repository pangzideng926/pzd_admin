using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码页面发布状态常量。
/// </summary>
public static class LcPageStatus
{
    /// <summary>草稿（未发布）。</summary>
    public const int Draft = 0;

    /// <summary>已发布。</summary>
    public const int Published = 1;
}

/// <summary>
/// 低代码通用页面主实体，对应表 <c>lc_page</c>。
/// </summary>
[SugarTable("lc_page")]
public class LcPage : EntityBase
{
    /// <summary>页面编码（租户内唯一，格式 ^[a-z][a-z0-9_]{0,29}$）。</summary>
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    /// <summary>页面显示名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>发布状态：0=草稿，1=已发布。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = LcPageStatus.Draft;

    /// <summary>PageConfig 草稿 JSON。</summary>
    [SugarColumn(ColumnName = "draft_json", ColumnDataType = "text")]
    public string DraftJson { get; set; } = string.Empty;

    /// <summary>当前已发布版本号，未发布时为 0。</summary>
    [SugarColumn(ColumnName = "published_version")]
    public int PublishedVersion { get; set; }

    /// <summary>最近发布时间（UTC）。</summary>
    [SugarColumn(ColumnName = "published_at", IsNullable = true)]
    public DateTime? PublishedAt { get; set; }

    /// <summary>关联发布的系统菜单 ID。</summary>
    [SugarColumn(ColumnName = "menu_id", IsNullable = true)]
    public long? MenuId { get; set; }
}
