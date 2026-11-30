using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码自动流水号序列计数实体，对应表 <c>lc_serial_seq</c>。
/// 按租户 + 页面编码 + 字段编码 + 周期键递增。
/// </summary>
[SugarTable("lc_serial_seq")]
public class LcSerialSeq : EntityBase
{
    /// <summary>页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>字段编码。</summary>
    [SugarColumn(ColumnName = "field_code", Length = 64)]
    public string FieldCode { get; set; } = string.Empty;

    /// <summary>周期键（如 20261130、202611、2026 或 ALL）。</summary>
    [SugarColumn(ColumnName = "period_key", Length = 32)]
    public string PeriodKey { get; set; } = string.Empty;

    /// <summary>当前已分配序号值。</summary>
    [SugarColumn(ColumnName = "current_value")]
    public long CurrentValue { get; set; }
}
