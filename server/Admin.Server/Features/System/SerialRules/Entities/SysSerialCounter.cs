using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.SerialRules.Entities;

/// <summary>
/// 统一编号规则周期计数实体，对应表 <c>sys_serial_counter</c>。
/// </summary>
[SugarTable("sys_serial_counter")]
public class SysSerialCounter : EntityBase
{
    [SugarColumn(ColumnName = "rule_id")]
    public long RuleId { get; set; }

    /// <summary>周期键（如 ALL、20261130、202611、2026）。</summary>
    [SugarColumn(ColumnName = "period", Length = 32)]
    public string Period { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "current")]
    public long Current { get; set; }
}
