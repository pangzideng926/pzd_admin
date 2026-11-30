using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码单据流转数量回写与反向冲回日志实体，对应表 <c>lc_writeback_log</c>（Spec §7.12）。
/// 以 <c>(tenant_id, unique_key)</c> 防重复累计，并用于扣除已回写量以防余量双倍扣减。
/// </summary>
[SugarTable("lc_writeback_log")]
public class LcWritebackLog : EntityBase
{
    /// <summary>防重放唯一键（如 <c>{ruleCode}:{targetId}:{targetLineId}:{writebackPage}:{writebackLineId}:{field}:{commandId}:{isReversal}</c>）。</summary>
    [SugarColumn(ColumnName = "unique_key", Length = 200)]
    public string UniqueKey { get; set; } = string.Empty;

    /// <summary>所属流转规则编码。</summary>
    [SugarColumn(ColumnName = "rule_code", Length = 64)]
    public string RuleCode { get; set; } = string.Empty;

    /// <summary>下游目标页面编码。</summary>
    [SugarColumn(ColumnName = "target_page", Length = 64)]
    public string TargetPage { get; set; } = string.Empty;

    /// <summary>下游目标单据主表 ID。</summary>
    [SugarColumn(ColumnName = "target_id")]
    public long TargetId { get; set; }

    /// <summary>下游目标明细行 ID（单头回写时可为空）。</summary>
    [SugarColumn(ColumnName = "target_line_id", IsNullable = true)]
    public long? TargetLineId { get; set; }

    /// <summary>被回写的上游页面编码。</summary>
    [SugarColumn(ColumnName = "writeback_page", Length = 64)]
    public string WritebackPage { get; set; } = string.Empty;

    /// <summary>被回写的上游明细编码（单头为 <c>header</c>）。</summary>
    [SugarColumn(ColumnName = "writeback_detail", Length = 64)]
    public string WritebackDetail { get; set; } = string.Empty;

    /// <summary>被回写的上游主表记录 ID。</summary>
    [SugarColumn(ColumnName = "writeback_record_id")]
    public long WritebackRecordId { get; set; }

    /// <summary>被回写的上游明细行 ID（单头回写时为空）。</summary>
    [SugarColumn(ColumnName = "writeback_line_id", IsNullable = true)]
    public long? WritebackLineId { get; set; }

    /// <summary>被回写的上游目标字段编码。</summary>
    [SugarColumn(ColumnName = "writeback_field", Length = 64)]
    public string WritebackField { get; set; } = string.Empty;

    /// <summary>回写操作类型：<c>add</c> / <c>subtract</c> / <c>set</c>。</summary>
    [SugarColumn(ColumnName = "op", Length = 16)]
    public string Op { get; set; } = "add";

    /// <summary>本次回写数量增量（保留 4 位小数）。</summary>
    [SugarColumn(ColumnName = "delta_qty", Length = 18, DecimalDigits = 4)]
    public decimal DeltaQty { get; set; }

    /// <summary>回写前上游字段旧值。</summary>
    [SugarColumn(ColumnName = "old_value", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? OldValue { get; set; }

    /// <summary>回写后上游字段新值。</summary>
    [SugarColumn(ColumnName = "new_value", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? NewValue { get; set; }

    /// <summary>是否为反向冲回记录（取消确认/反审核/撤销明细触发）。</summary>
    [SugarColumn(ColumnName = "is_reversal")]
    public bool IsReversal { get; set; }

    /// <summary>若为冲回记录，指向被冲回的原回写日志 ID。</summary>
    [SugarColumn(ColumnName = "reversal_of_id", IsNullable = true)]
    public long? ReversalOfId { get; set; }

    /// <summary>触发时机：<c>saved</c> / <c>confirmed</c> / <c>audited</c>。</summary>
    [SugarColumn(ColumnName = "triggered_on", Length = 16)]
    public string TriggeredOn { get; set; } = "audited";

    /// <summary>所属命令管线执行标识。</summary>
    [SugarColumn(ColumnName = "command_id", Length = 64)]
    public string CommandId { get; set; } = string.Empty;

    /// <summary>回写执行时间（UTC）。</summary>
    [SugarColumn(ColumnName = "at")]
    public DateTime At { get; set; }
}
