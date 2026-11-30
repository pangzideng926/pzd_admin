using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码单据操作意见记录实体，对应表 <c>lc_opinion</c>（Spec §7.1 / §7.7）。
/// 用于留存驳回、关闭、重新打开与超额放行等必填意见。
/// </summary>
[SugarTable("lc_opinion")]
public class LcOpinion : EntityBase
{
    /// <summary>目标页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>目标主表记录 ID。</summary>
    [SugarColumn(ColumnName = "record_id")]
    public long RecordId { get; set; }

    /// <summary>意见动作类型：Reject / Close / Reopen / Override。</summary>
    [SugarColumn(ColumnName = "action", Length = 32)]
    public string Action { get; set; } = string.Empty;

    /// <summary>操作意见或原因说明。</summary>
    [SugarColumn(ColumnName = "opinion", Length = 500)]
    public string Opinion { get; set; } = string.Empty;

    /// <summary>操作人用户 ID。</summary>
    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    /// <summary>登记时间（UTC）。</summary>
    [SugarColumn(ColumnName = "at")]
    public DateTime At { get; set; }
}
