using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 用户个人列展示偏好实体，对应表 <c>lc_user_columns</c>（按租户与用户双重隔离）。
/// </summary>
[SugarTable("lc_user_columns")]
public class LcUserColumns : EntityBase
{
    /// <summary>所属低代码页面 ID。</summary>
    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    /// <summary>所属低代码页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>所属用户 ID。</summary>
    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    /// <summary>列顺序、显隐、宽度与固定位置配置 JSON。</summary>
    [SugarColumn(ColumnName = "columns_json", ColumnDataType = "text")]
    public string ColumnsJson { get; set; } = "[]";

    /// <summary>是否显示系统字段（createdAt / updatedAt 等）。</summary>
    [SugarColumn(ColumnName = "show_system_fields")]
    public bool ShowSystemFields { get; set; }

    /// <summary>是否显示列表“本页合计”（null 表示跟随页面配置默认值）。</summary>
    [SugarColumn(ColumnName = "show_page_summary", IsNullable = true)]
    public bool? ShowPageSummary { get; set; }

    /// <summary>是否显示列表“全部合计”（null 表示跟随页面配置默认值）。</summary>
    [SugarColumn(ColumnName = "show_total_summary", IsNullable = true)]
    public bool? ShowTotalSummary { get; set; }
}
