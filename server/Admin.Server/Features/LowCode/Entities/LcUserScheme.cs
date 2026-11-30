using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 用户个人查询方案实体，对应表 <c>lc_user_scheme</c>（按租户与用户双重隔离）。
/// </summary>
[SugarTable("lc_user_scheme")]
public class LcUserScheme : EntityBase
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

    /// <summary>查询方案名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>查询条件 JSON 快照。</summary>
    [SugarColumn(ColumnName = "query_json", ColumnDataType = "text")]
    public string QueryJson { get; set; } = "{}";

    /// <summary>是否为该用户在该页面的默认方案。</summary>
    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    /// <summary>排序号。</summary>
    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }
}
