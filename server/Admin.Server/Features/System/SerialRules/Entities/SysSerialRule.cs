using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.SerialRules.Entities;

public static class SerialResetBy
{
    public const string Never = "Never";
    public const string Day = "Day";
    public const string Month = "Month";
    public const string Year = "Year";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Never,
        Day,
        Month,
        Year
    };
}

/// <summary>
/// 统一编号规则实体，对应表 <c>sys_serial_rule</c>。
/// </summary>
[SugarTable("sys_serial_rule")]
public class SysSerialRule : EntityBase
{
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "pattern", Length = 128)]
    public string Pattern { get; set; } = string.Empty;

    /// <summary>周期重置策略：Never | Day | Month | Year。</summary>
    [SugarColumn(ColumnName = "reset_by", Length = 16)]
    public string ResetBy { get; set; } = SerialResetBy.Never;
}
