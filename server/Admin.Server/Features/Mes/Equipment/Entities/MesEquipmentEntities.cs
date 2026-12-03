using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Mes.Equipment.Entities;

/// <summary>
/// S9 设备台账、点检保养、安灯呼叫与简版 OEE 模块权限常量。
/// 全部归属 <c>mes:</c> 前缀，受 <see cref="System.Tenants.MesFeatureGuard"/> 裁剪保护。
/// </summary>
public static class MesEquipmentPermissions
{
    public const string EquipmentSelect = "mes:equipment:select";
    public const string EquipmentCreate = "mes:equipment:create";
    public const string EquipmentUpdate = "mes:equipment:update";
    public const string EquipmentDelete = "mes:equipment:delete";

    public const string AndonSelect = "mes:andon:select";
    public const string AndonCreate = "mes:andon:create";
    public const string AndonAcknowledge = "mes:andon:acknowledge";
    public const string AndonResolve = "mes:andon:resolve";
    public const string AndonClose = "mes:andon:close";
    public const string AndonEscalate = "mes:andon:escalate";

    public const string OeeSelect = "mes:oee:select";
}

/// <summary>
/// S9 单据编号规则常量。
/// </summary>
public static class MesEquipmentNumberRules
{
    public const string MaintenancePlan = "mes_maint_plan_no";
    public const string MaintenancePlanDefaultPattern = "MP-{yyyyMMdd}-{seq:4}";

    public const string AndonCall = "mes_andon_call_no";
    public const string AndonCallDefaultPattern = "AD-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 设备运行状态常量。
/// </summary>
public static class MesEquipmentStatuses
{
    public const string Running = "Running";
    public const string Idle = "Idle";
    public const string Maintenance = "Maintenance";
    public const string Down = "Down";
    public const string Retired = "Retired";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Running,
        Idle,
        Maintenance,
        Down,
        Retired
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static bool IsDowntimeStatus(string? value)
        => string.Equals(value?.Trim(), Down, StringComparison.OrdinalIgnoreCase)
           || string.Equals(value?.Trim(), Maintenance, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Running;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }
}

/// <summary>
/// 设备停机原因编码常量。
/// </summary>
public static class MesDowntimeReasonCodes
{
    public const string Breakdown = "breakdown";
    public const string Maintenance = "maintenance";
    public const string Changeover = "changeover";
    public const string MaterialWait = "material_wait";
    public const string QualityStop = "quality_stop";
    public const string Other = "other";

    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Breakdown] = "设备故障停机",
            [Maintenance] = "计划保养停机",
            [Changeover] = "换型调试停机",
            [MaterialWait] = "待料停机",
            [QualityStop] = "质量异常停机",
            [Other] = "其他停机"
        };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && Labels.ContainsKey(value.Trim());

    public static string Normalize(string? value, string fallback = Breakdown)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var trimmed = value.Trim().ToLowerInvariant();
        return Labels.ContainsKey(trimmed) ? trimmed : fallback;
    }

    public static string GetDefaultName(string reasonCode)
        => Labels.TryGetValue(reasonCode, out var name) ? name : "其他停机";
}

/// <summary>
/// 点检/保养计划类型常量。
/// </summary>
public static class MesMaintenancePlanTypes
{
    public const string Inspect = "inspect";
    public const string Maintain = "maintain";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Inspect,
        Maintain
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Inspect;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant()
               ?? trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// 点检/保养任务执行状态常量。
/// </summary>
public static class MesMaintenanceRecordStatuses
{
    public const string Pending = "Pending";
    public const string Completed = "Completed";
}

/// <summary>
/// 点检/保养执行结论常量。
/// </summary>
public static class MesMaintenanceResults
{
    public const string Normal = "normal";
    public const string Abnormal = "abnormal";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Normal,
        Abnormal
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Normal;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant()
               ?? trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// 安灯呼叫类型常量。
/// </summary>
public static class MesAndonCallTypes
{
    public const string Equipment = "equipment";
    public const string Material = "material";
    public const string Quality = "quality";
    public const string Safety = "safety";
    public const string Other = "other";

    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Equipment] = "设备故障",
            [Material] = "物料短缺",
            [Quality] = "质量异常",
            [Safety] = "安全告警",
            [Other] = "其他呼叫"
        };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && Labels.ContainsKey(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Other;

        var trimmed = value.Trim().ToLowerInvariant();
        return Labels.ContainsKey(trimmed) ? trimmed : trimmed;
    }

    public static string GetLabel(string callType)
        => Labels.TryGetValue(callType, out var label) ? label : "其他呼叫";
}

/// <summary>
/// 安灯呼叫状态常量。
/// </summary>
public static class MesAndonStatuses
{
    public const string Open = "Open";
    public const string Acknowledged = "Acknowledged";
    public const string Escalated = "Escalated";
    public const string Resolved = "Resolved";
    public const string Closed = "Closed";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Open,
        Acknowledged,
        Escalated,
        Resolved,
        Closed
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Open;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }
}

/// <summary>
/// 设备台账实体（<c>mes_equipment</c>，S9 B9-01）。
/// </summary>
[SugarTable("mes_equipment")]
public class MesEquipment : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "equipment_code", Length = 64)]
    public string EquipmentCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "equipment_name", Length = 120)]
    public string EquipmentName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "category", Length = 64, IsNullable = true)]
    public string? Category { get; set; }

    [SugarColumn(ColumnName = "model", Length = 100, IsNullable = true)]
    public string? Model { get; set; }

    [SugarColumn(ColumnName = "serial_no", Length = 100, IsNullable = true)]
    public string? SerialNo { get; set; }

    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    /// <summary>设备状态：Running / Idle / Maintenance / Down / Retired。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesEquipmentStatuses.Running;

    [SugarColumn(ColumnName = "purchase_date", IsNullable = true)]
    public DateTime? PurchaseDate { get; set; }

    [SugarColumn(ColumnName = "warranty_until", IsNullable = true)]
    public DateTime? WarrantyUntil { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 设备停机记录实体（<c>mes_downtime_log</c>，S9 B9-01）。
/// </summary>
[SugarTable("mes_downtime_log")]
public class MesDowntimeLog : EntityBase
{
    [SugarColumn(ColumnName = "equipment_id")]
    public long EquipmentId { get; set; }

    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    /// <summary>停机原因编码：breakdown / maintenance / changeover / material_wait / quality_stop / other。</summary>
    [SugarColumn(ColumnName = "reason_code", Length = 32)]
    public string ReasonCode { get; set; } = MesDowntimeReasonCodes.Breakdown;

    [SugarColumn(ColumnName = "reason_name", Length = 120)]
    public string ReasonName { get; set; } = "设备故障停机";

    [SugarColumn(ColumnName = "start_at")]
    public DateTime StartAt { get; set; }

    [SugarColumn(ColumnName = "end_at", IsNullable = true)]
    public DateTime? EndAt { get; set; }

    [SugarColumn(ColumnName = "duration_minutes", Length = 12, DecimalDigits = 2)]
    public decimal DurationMinutes { get; set; }

    [SugarColumn(ColumnName = "andon_call_id", IsNullable = true)]
    public long? AndonCallId { get; set; }

    [SugarColumn(ColumnName = "operator_id", IsNullable = true)]
    public long? OperatorId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 点检与保养计划实体（<c>mes_maintenance_plan</c>，S9 B9-02）。
/// </summary>
[SugarTable("mes_maintenance_plan")]
public class MesMaintenancePlan : EntityBase
{
    [SugarColumn(ColumnName = "plan_code", Length = 64)]
    public string PlanCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "plan_name", Length = 120)]
    public string PlanName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "equipment_id")]
    public long EquipmentId { get; set; }

    /// <summary>计划类型：inspect（点检）/ maintain（保养）。</summary>
    [SugarColumn(ColumnName = "plan_type", Length = 32)]
    public string PlanType { get; set; } = MesMaintenancePlanTypes.Inspect;

    [SugarColumn(ColumnName = "cycle_days")]
    public int CycleDays { get; set; } = 7;

    [SugarColumn(ColumnName = "checklist_json", ColumnDataType = "text", IsNullable = true)]
    public string? ChecklistJson { get; set; }

    [SugarColumn(ColumnName = "next_due_date")]
    public DateTime NextDueDate { get; set; }

    [SugarColumn(ColumnName = "last_executed_at", IsNullable = true)]
    public DateTime? LastExecutedAt { get; set; }

    [SugarColumn(ColumnName = "assignee_user_id", IsNullable = true)]
    public long? AssigneeUserId { get; set; }

    [SugarColumn(ColumnName = "enabled")]
    public bool Enabled { get; set; } = true;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 点检与保养执行记录实体（<c>mes_maintenance_record</c>，S9 B9-02）。
/// </summary>
[SugarTable("mes_maintenance_record")]
public class MesMaintenanceRecord : EntityBase
{
    [SugarColumn(ColumnName = "plan_id")]
    public long PlanId { get; set; }

    [SugarColumn(ColumnName = "equipment_id")]
    public long EquipmentId { get; set; }

    [SugarColumn(ColumnName = "plan_type", Length = 32)]
    public string PlanType { get; set; } = MesMaintenancePlanTypes.Inspect;

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "due_date")]
    public DateTime DueDate { get; set; }

    /// <summary>任务状态：Pending / Completed。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesMaintenanceRecordStatuses.Pending;

    /// <summary>执行结论：normal / abnormal。</summary>
    [SugarColumn(ColumnName = "result", Length = 32, IsNullable = true)]
    public string? Result { get; set; }

    [SugarColumn(ColumnName = "checklist_result_json", ColumnDataType = "text", IsNullable = true)]
    public string? ChecklistResultJson { get; set; }

    [SugarColumn(ColumnName = "executed_by", IsNullable = true)]
    public long? ExecutedBy { get; set; }

    [SugarColumn(ColumnName = "executed_at", IsNullable = true)]
    public DateTime? ExecutedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 安灯呼叫记录实体（<c>mes_andon_call</c>，S9 B9-03）。
/// </summary>
[SugarTable("mes_andon_call")]
public class MesAndonCall : EntityBase
{
    [SugarColumn(ColumnName = "call_no", Length = 64)]
    public string CallNo { get; set; } = string.Empty;

    /// <summary>呼叫类型：equipment / material / quality / safety / other。</summary>
    [SugarColumn(ColumnName = "call_type", Length = 32)]
    public string CallType { get; set; } = MesAndonCallTypes.Equipment;

    [SugarColumn(ColumnName = "work_center_id")]
    public long WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "equipment_id", IsNullable = true)]
    public long? EquipmentId { get; set; }

    [SugarColumn(ColumnName = "work_order_id", IsNullable = true)]
    public long? WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "description", Length = 1000, IsNullable = true)]
    public string? Description { get; set; }

    /// <summary>状态：Open / Acknowledged / Escalated / Resolved / Closed。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesAndonStatuses.Open;

    [SugarColumn(ColumnName = "current_level")]
    public int CurrentLevel { get; set; } = 1;

    [SugarColumn(ColumnName = "escalation_timeout_minutes")]
    public int EscalationTimeoutMinutes { get; set; } = 15;

    /// <summary>升级链责任人 ID JSON 数组（[level1UserId, level2UserId, level3UserId]）。</summary>
    [SugarColumn(ColumnName = "escalation_chain_json", ColumnDataType = "text", IsNullable = true)]
    public string? EscalationChainJson { get; set; }

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "reported_by")]
    public long ReportedBy { get; set; }

    [SugarColumn(ColumnName = "reported_at")]
    public DateTime ReportedAt { get; set; }

    [SugarColumn(ColumnName = "acknowledged_by", IsNullable = true)]
    public long? AcknowledgedBy { get; set; }

    [SugarColumn(ColumnName = "acknowledged_at", IsNullable = true)]
    public DateTime? AcknowledgedAt { get; set; }

    [SugarColumn(ColumnName = "resolved_by", IsNullable = true)]
    public long? ResolvedBy { get; set; }

    [SugarColumn(ColumnName = "resolved_at", IsNullable = true)]
    public DateTime? ResolvedAt { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }

    [SugarColumn(ColumnName = "response_seconds", IsNullable = true)]
    public int? ResponseSeconds { get; set; }

    [SugarColumn(ColumnName = "resolve_seconds", IsNullable = true)]
    public int? ResolveSeconds { get; set; }

    [SugarColumn(ColumnName = "last_escalated_at", IsNullable = true)]
    public DateTime? LastEscalatedAt { get; set; }
}
