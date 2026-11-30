using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码单据流转规则配置实体，对应表 <c>lc_transition</c>（Spec §7.12）。
/// </summary>
[SugarTable("lc_transition")]
public class LcTransition : EntityBase
{
    /// <summary>流转规则编码（租户内唯一，格式 ^[a-z][a-z0-9_]{0,29}$）。</summary>
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    /// <summary>流转规则名称。</summary>
    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>主来源页面编码（多来源时取首个来源页面，用于列表检索）。</summary>
    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    /// <summary>目标页面编码。</summary>
    [SugarColumn(ColumnName = "target_page", Length = 64)]
    public string TargetPage { get; set; } = string.Empty;

    /// <summary>完整流转规则 JSON（<c>TransitionRuleConfig</c>）。</summary>
    [SugarColumn(ColumnName = "config_json", ColumnDataType = "text")]
    public string ConfigJson { get; set; } = string.Empty;

    /// <summary>是否启用。</summary>
    [SugarColumn(ColumnName = "enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>排序号。</summary>
    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    /// <summary>规则说明。</summary>
    [SugarColumn(ColumnName = "description", Length = 500, IsNullable = true)]
    public string? Description { get; set; }
}
