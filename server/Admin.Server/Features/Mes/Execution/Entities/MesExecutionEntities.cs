using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Mes.Execution.Entities;

/// <summary>
/// MES 现场执行与生产看板权限常量（受 <see cref="System.Tenants.MesFeatureGuard"/> 租户开关裁剪）。
/// </summary>
public static class MesExecutionPermissions
{
    public const string DispatchSelect = "mes:dispatch:select";
    public const string DispatchCreate = "mes:dispatch:create";
    public const string DispatchUpdate = "mes:dispatch:update";
    public const string DispatchDelete = "mes:dispatch:delete";

    public const string ReportSelect = "mes:report:select";
    public const string ReportCreate = "mes:report:create";
    public const string ReportReverse = "mes:report:reverse";

    public const string BoardSelect = "mes:board:select";
}

/// <summary>
/// MES 派工与报工编号规则常量。
/// </summary>
public static class MesExecutionNumberRules
{
    public const string Dispatch = "mes_dispatch_no";
    public const string DispatchDefaultPattern = "DP-{yyyyMMdd}-{seq:4}";

    public const string Report = "mes_report_no";
    public const string ReportDefaultPattern = "RP-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 派工单状态常量与规范化辅助。
/// </summary>
public static class MesDispatchStatuses
{
    public const string Dispatched = "Dispatched";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Dispatched,
        InProgress,
        Completed,
        Cancelled
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Dispatched;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }
}

/// <summary>
/// 报工动作类型常量。
/// </summary>
public static class MesReportActionTypes
{
    public const string Start = "start";
    public const string Complete = "complete";
    public const string Reverse = "reverse";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Start,
        Complete,
        Reverse
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Complete;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase))
               ?? trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// 派工与工序排程实体（<c>mes_dispatch</c>，S5 B5-01）。
/// </summary>
[SugarTable("mes_dispatch")]
public class MesDispatch : EntityBase
{
    [SugarColumn(ColumnName = "dispatch_no", Length = 64)]
    public string DispatchNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "wo_operation_id")]
    public long WoOperationId { get; set; }

    [SugarColumn(ColumnName = "step_seq")]
    public int StepSeq { get; set; }

    [SugarColumn(ColumnName = "operation_name", Length = 120)]
    public string OperationName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_center_id")]
    public long WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "assignee_user_id", IsNullable = true)]
    public long? AssigneeUserId { get; set; }

    [SugarColumn(ColumnName = "scheduled_date")]
    public DateTime ScheduledDate { get; set; }

    [SugarColumn(ColumnName = "shift_id", IsNullable = true)]
    public long? ShiftId { get; set; }

    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; } = 50;

    [SugarColumn(ColumnName = "plan_qty", Length = 18, DecimalDigits = 6)]
    public decimal PlanQty { get; set; }

    [SugarColumn(ColumnName = "estimated_hours", Length = 12, DecimalDigits = 2)]
    public decimal EstimatedHours { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesDispatchStatuses.Dispatched;

    [SugarColumn(ColumnName = "over_capacity_warning")]
    public bool OverCapacityWarning { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 工序报工与冲回流水实体（<c>mes_report</c>，S5 B5-02）。
/// </summary>
[SugarTable("mes_report")]
public class MesReport : EntityBase
{
    [SugarColumn(ColumnName = "report_no", Length = 64)]
    public string ReportNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "wo_operation_id")]
    public long WoOperationId { get; set; }

    [SugarColumn(ColumnName = "step_seq")]
    public int StepSeq { get; set; }

    [SugarColumn(ColumnName = "dispatch_id", IsNullable = true)]
    public long? DispatchId { get; set; }

    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    /// <summary>动作类型：start / complete / reverse。</summary>
    [SugarColumn(ColumnName = "action_type", Length = 16)]
    public string ActionType { get; set; } = MesReportActionTypes.Complete;

    [SugarColumn(ColumnName = "good_qty", Length = 18, DecimalDigits = 6)]
    public decimal GoodQty { get; set; }

    [SugarColumn(ColumnName = "ng_qty", Length = 18, DecimalDigits = 6)]
    public decimal NgQty { get; set; }

    [SugarColumn(ColumnName = "scrap_qty", Length = 18, DecimalDigits = 6)]
    public decimal ScrapQty { get; set; }

    [SugarColumn(ColumnName = "work_minutes", Length = 12, DecimalDigits = 2)]
    public decimal WorkMinutes { get; set; }

    [SugarColumn(ColumnName = "barcode_code", Length = 64, IsNullable = true)]
    public string? BarcodeCode { get; set; }

    [SugarColumn(ColumnName = "defect_reason", Length = 500, IsNullable = true)]
    public string? DefectReason { get; set; }

    [SugarColumn(ColumnName = "is_reversed")]
    public bool IsReversed { get; set; }

    [SugarColumn(ColumnName = "reversal_of_id", IsNullable = true)]
    public long? ReversalOfId { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }

    [SugarColumn(ColumnName = "idempotency_key", Length = 128, IsNullable = true)]
    public string? IdempotencyKey { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
