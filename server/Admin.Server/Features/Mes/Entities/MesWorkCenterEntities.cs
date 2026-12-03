using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Mes.Entities;

/// <summary>
/// MES 模块权限常量（默认关闭，受 <see cref="System.Tenants.MesFeatureGuard"/> 裁剪）。
/// </summary>
public static class MesPermissions
{
    public const string WorkCenterSelect = "mes:work_center:select";
    public const string WorkCenterCreate = "mes:work_center:create";
    public const string WorkCenterUpdate = "mes:work_center:update";
    public const string WorkCenterDelete = "mes:work_center:delete";

    public const string ShiftSelect = "mes:shift:select";
    public const string ShiftCreate = "mes:shift:create";
    public const string ShiftUpdate = "mes:shift:update";
    public const string ShiftDelete = "mes:shift:delete";
}

/// <summary>
/// 工作中心类型（workshop / line / cell / station）。
/// </summary>
public static class WorkCenterTypes
{
    public const string Workshop = "workshop";
    public const string Line = "line";
    public const string Cell = "cell";
    public const string Station = "station";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Workshop,
        Line,
        Cell,
        Station
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Line;

        var trimmed = value.Trim();
        return All.FirstOrDefault(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase))
               ?? trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// 工作中心 / 产线主数据实体（<c>mes_work_center</c>，S3 B3-03）。
/// </summary>
[SugarTable("mes_work_center")]
public class MesWorkCenter : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>工作中心类型：workshop / line / cell / station。</summary>
    [SugarColumn(ColumnName = "center_type", Length = 32)]
    public string CenterType { get; set; } = WorkCenterTypes.Line;

    /// <summary>默认线边仓 ID。</summary>
    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    /// <summary>默认线边库位 ID。</summary>
    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    /// <summary>日标准产能工时（小时，默认 8）。</summary>
    [SugarColumn(ColumnName = "daily_capacity_hours", Length = 10, DecimalDigits = 2)]
    public decimal DailyCapacityHours { get; set; } = 8m;

    /// <summary>标准小时费率（预留成本核算）。</summary>
    [SugarColumn(ColumnName = "hourly_rate", Length = 12, DecimalDigits = 4, IsNullable = true)]
    public decimal? HourlyRate { get; set; }

    /// <summary>预留绑定设备 ID（供 S9 设备管理使用）。</summary>
    [SugarColumn(ColumnName = "equipment_id", IsNullable = true)]
    public long? EquipmentId { get; set; }

    /// <summary>状态：1=启用，0=停用。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 工作中心与工序绑定关系表（<c>mes_work_center_operation</c>）。
/// </summary>
[SugarTable("mes_work_center_operation")]
public class MesWorkCenterOperation : EntityBase
{
    [SugarColumn(ColumnName = "work_center_id")]
    public long WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "operation_id")]
    public long OperationId { get; set; }

    /// <summary>是否为主工序。</summary>
    [SugarColumn(ColumnName = "is_primary")]
    public bool IsPrimary { get; set; }

    /// <summary>优先级（数值越小优先级越高）。</summary>
    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; } = 10;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 简化班次日历实体（<c>mes_shift_calendar</c>，S3 B3-03）。
/// </summary>
[SugarTable("mes_shift_calendar")]
public class MesShiftCalendar : EntityBase
{
    /// <summary>所属工作中心 ID；<c>null</c> 表示全厂通用班次。</summary>
    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "shift_code", Length = 64)]
    public string ShiftCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "shift_name", Length = 120)]
    public string ShiftName { get; set; } = string.Empty;

    /// <summary>班次开始时间（HH:mm，如 08:00）。</summary>
    [SugarColumn(ColumnName = "start_time", Length = 16)]
    public string StartTime { get; set; } = "08:00";

    /// <summary>班次结束时间（HH:mm，如 17:00）。</summary>
    [SugarColumn(ColumnName = "end_time", Length = 16)]
    public string EndTime { get; set; } = "17:00";

    /// <summary>有效工作分钟数。</summary>
    [SugarColumn(ColumnName = "work_minutes")]
    public int WorkMinutes { get; set; } = 480;

    /// <summary>适用工作日（1~7 逗号分隔，如 1,2,3,4,5）。</summary>
    [SugarColumn(ColumnName = "work_days", Length = 32)]
    public string WorkDays { get; set; } = "1,2,3,4,5";

    /// <summary>状态：1=启用，0=停用。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
