using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码通用导入字段映射方案实体，对应表 <c>lc_import_mapping</c>（按租户与页面隔离）。
/// </summary>
[SugarTable("lc_import_mapping")]
public class LcImportMapping : EntityBase
{
    /// <summary>所属低代码页面 ID。</summary>
    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    /// <summary>所属低代码页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>映射方案名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>字段映射 JSON（包含 headerMapping / detailCode / detailMapping / groupByColumn）。</summary>
    [SugarColumn(ColumnName = "mapping_json", ColumnDataType = "text")]
    public string MappingJson { get; set; } = "{}";

    /// <summary>是否为当前页面的默认导入映射方案。</summary>
    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    /// <summary>创建人用户 ID。</summary>
    [SugarColumn(ColumnName = "created_by_user_id")]
    public long CreatedByUserId { get; set; }
}
