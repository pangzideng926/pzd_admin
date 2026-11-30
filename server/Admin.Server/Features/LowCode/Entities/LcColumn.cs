using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码物理字段元数据实体，对应表 <c>lc_column</c>。
/// </summary>
[SugarTable("lc_column")]
public class LcColumn : EntityBase
{
    /// <summary>所属表元数据 ID。</summary>
    [SugarColumn(ColumnName = "table_id")]
    public long TableId { get; set; }

    /// <summary>字段编码（即物理列名）。</summary>
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    /// <summary>字段显示名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>数据类型（string/text/int/decimal/date/datetime/bool）。</summary>
    [SugarColumn(ColumnName = "data_type", Length = 32)]
    public string DataType { get; set; } = "string";

    /// <summary>字符串长度（仅 string 类型有效）。</summary>
    [SugarColumn(ColumnName = "length", IsNullable = true)]
    public int? Length { get; set; }

    /// <summary>小数总位数（仅 decimal 类型有效）。</summary>
    [SugarColumn(ColumnName = "precision", IsNullable = true)]
    public int? Precision { get; set; }

    /// <summary>小数位数（仅 decimal 类型有效）。</summary>
    [SugarColumn(ColumnName = "scale", IsNullable = true)]
    public int? Scale { get; set; }

    /// <summary>是否必填（物理列非空约束）。</summary>
    [SugarColumn(ColumnName = "required")]
    public bool Required { get; set; }

    /// <summary>是否租户内唯一。</summary>
    [SugarColumn(ColumnName = "is_unique")]
    public bool Unique { get; set; }

    /// <summary>静态默认值序列化文本。</summary>
    [SugarColumn(ColumnName = "default_value", Length = 500, IsNullable = true)]
    public string? DefaultValue { get; set; }

    /// <summary>若数据源为字典，记录字典编码供打印等模块展示。</summary>
    [SugarColumn(ColumnName = "dict_code", Length = 64, IsNullable = true)]
    public string? DictCode { get; set; }

    /// <summary>元数据状态：0=停用，1=启用。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = LcMetaStatus.Active;

    /// <summary>排序号。</summary>
    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }
}
