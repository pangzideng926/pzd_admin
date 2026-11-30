using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码单据/记录挂起实体，对应表 <c>lc_hold</c>（Spec §7.17）。
/// 同一记录在同一时刻至多存在一条有效的挂起记录（<see cref="IsActive"/> = true）。
/// </summary>
[SugarTable("lc_hold")]
public class LcHold : EntityBase
{
    /// <summary>目标页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>目标主表记录 ID。</summary>
    [SugarColumn(ColumnName = "record_id")]
    public long RecordId { get; set; }

    /// <summary>挂起原因。</summary>
    [SugarColumn(ColumnName = "reason", Length = 500)]
    public string Reason { get; set; } = string.Empty;

    /// <summary>挂起人用户 ID。</summary>
    [SugarColumn(ColumnName = "held_by")]
    public long HeldBy { get; set; }

    /// <summary>挂起时间（UTC）。</summary>
    [SugarColumn(ColumnName = "held_at")]
    public DateTime HeldAt { get; set; }

    /// <summary>解除挂起人用户 ID。</summary>
    [SugarColumn(ColumnName = "released_by", IsNullable = true)]
    public long? ReleasedBy { get; set; }

    /// <summary>解除挂起时间（UTC）。</summary>
    [SugarColumn(ColumnName = "released_at", IsNullable = true)]
    public DateTime? ReleasedAt { get; set; }

    /// <summary>解除挂起时登记的处理结果说明。</summary>
    [SugarColumn(ColumnName = "result_note", Length = 500, IsNullable = true)]
    public string? ResultNote { get; set; }

    /// <summary>是否处于生效挂起状态。</summary>
    [SugarColumn(ColumnName = "is_active")]
    public bool IsActive { get; set; } = true;
}
