using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 平台级 SQL 数据源实体，对应表 <c>lc_datasource</c>（不按租户隔离，由超级管理员维护）。
/// </summary>
[SugarTable("lc_datasource")]
public class LcDatasource : PlatformEntityBase
{
    /// <summary>数据源唯一编码（格式 ^[a-z][a-z0-9_]{0,29}$）。</summary>
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    /// <summary>数据源显示名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>仅限 SELECT/WITH 的参数化只读 SQL 语句（必须包含 @tenant_id）。</summary>
    [SugarColumn(ColumnName = "sql_text", ColumnDataType = "text")]
    public string SqlText { get; set; } = string.Empty;

    /// <summary>允许的自定义参数名数组 JSON（string[]）。</summary>
    [SugarColumn(ColumnName = "params_json", ColumnDataType = "text")]
    public string ParamsJson { get; set; } = "[]";

    /// <summary>选项值对应的结果列名。</summary>
    [SugarColumn(ColumnName = "value_field", Length = 64)]
    public string ValueField { get; set; } = string.Empty;

    /// <summary>选项显示标签对应的结果列名。</summary>
    [SugarColumn(ColumnName = "label_field", Length = 64)]
    public string LabelField { get; set; } = string.Empty;

    /// <summary>单次查询最大返回行数（1..200，默认 200）。</summary>
    [SugarColumn(ColumnName = "max_rows")]
    public int MaxRows { get; set; } = 200;

    /// <summary>数据源说明。</summary>
    [SugarColumn(ColumnName = "description", Length = 500, IsNullable = true)]
    public string? Description { get; set; }
}
