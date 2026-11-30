using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码上下游单据关联实体，对应表 <c>lc_doc_link</c>（Spec §7.1 / §7.12）。
/// 记录来源单据/明细与目标单据/明细之间的流转关系及关联数量。
/// </summary>
[SugarTable("lc_doc_link")]
public class LcDocLink : EntityBase
{
    /// <summary>来源页面编码。</summary>
    [SugarColumn(ColumnName = "from_page", Length = 64)]
    public string FromPage { get; set; } = string.Empty;

    /// <summary>来源单据主表 ID。</summary>
    [SugarColumn(ColumnName = "from_id")]
    public long FromId { get; set; }

    /// <summary>来源明细行 ID（单头关联或无明细时为空）。</summary>
    [SugarColumn(ColumnName = "from_line_id", IsNullable = true)]
    public long? FromLineId { get; set; }

    /// <summary>目标页面编码。</summary>
    [SugarColumn(ColumnName = "to_page", Length = 64)]
    public string ToPage { get; set; } = string.Empty;

    /// <summary>目标单据主表 ID。</summary>
    [SugarColumn(ColumnName = "to_id")]
    public long ToId { get; set; }

    /// <summary>目标明细行 ID（单头关联或无明细时为空）。</summary>
    [SugarColumn(ColumnName = "to_line_id", IsNullable = true)]
    public long? ToLineId { get; set; }

    /// <summary>本次关联数量（保留 4 位小数）。</summary>
    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 4)]
    public decimal Qty { get; set; }

    /// <summary>触发本次关联的流转规则编码（openPage 可为空）。</summary>
    [SugarColumn(ColumnName = "rule_code", Length = 64, IsNullable = true)]
    public string? RuleCode { get; set; }

    /// <summary>关联生成方式：openPage / convert / autoPush / pull。</summary>
    [SugarColumn(ColumnName = "action", Length = 32)]
    public string Action { get; set; } = string.Empty;

    /// <summary>关联是否有效（目标行删除、作废或撤销时置 false 释放余量）。</summary>
    [SugarColumn(ColumnName = "is_active")]
    public bool IsActive { get; set; } = true;

    /// <summary>是否已被同来源行新生成的下游单据替代（<c>supersede: true</c>）。</summary>
    [SugarColumn(ColumnName = "is_superseded")]
    public bool IsSuperseded { get; set; }

    /// <summary>替代本关联记录的新下游单据主表 ID。</summary>
    [SugarColumn(ColumnName = "superseded_by_id", IsNullable = true)]
    public long? SupersededById { get; set; }
}
