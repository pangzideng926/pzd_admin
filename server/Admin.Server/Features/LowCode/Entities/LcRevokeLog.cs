using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码撤销明细冲回记录实体，对应表 <c>lc_revoke_log</c>（Spec §7.7）。
/// 反向操作按原记录写冲回记录而不覆盖原值，保留完整追溯链。
/// </summary>
[SugarTable("lc_revoke_log")]
public class LcRevokeLog : EntityBase
{
    /// <summary>目标页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>目标主表记录 ID。</summary>
    [SugarColumn(ColumnName = "record_id")]
    public long RecordId { get; set; }

    /// <summary>明细表编码。</summary>
    [SugarColumn(ColumnName = "detail_code", Length = 64)]
    public string DetailCode { get; set; } = string.Empty;

    /// <summary>被撤销的明细行主键 ID。</summary>
    [SugarColumn(ColumnName = "line_id")]
    public long LineId { get; set; }

    /// <summary>撤销原因。</summary>
    [SugarColumn(ColumnName = "reason", Length = 500)]
    public string Reason { get; set; } = string.Empty;

    /// <summary>本次反向冲回内容快照 JSON（含回写、关联数量、过账冲回详情）。</summary>
    [SugarColumn(ColumnName = "reversal_json", ColumnDataType = "text")]
    public string ReversalJson { get; set; } = "{}";

    /// <summary>操作人用户 ID。</summary>
    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    /// <summary>撤销时间（UTC）。</summary>
    [SugarColumn(ColumnName = "at")]
    public DateTime At { get; set; }
}
