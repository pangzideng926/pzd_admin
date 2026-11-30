using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Tasks.Entities;

/// <summary>任务指派对象类型常量。</summary>
public static class TaskAssigneeTypes
{
    public const string User = "User";
    public const string Role = "Role";
    public const string Group = "Group";

    public static bool IsValid(string? value)
        => value is User or Role or Group;
}

/// <summary>任务状态常量。</summary>
public static class TaskStatuses
{
    public const string Open = "Open";
    public const string InProgress = "InProgress";
    public const string Done = "Done";
    public const string Closed = "Closed";
    public const string Cancelled = "Cancelled";
}

/// <summary>任务流转日志动作常量。</summary>
public static class TaskLogActions
{
    public const string Create = "Create";
    public const string Assign = "Assign";
    public const string Start = "Start";
    public const string Complete = "Complete";
    public const string Confirm = "Confirm";
    public const string Reject = "Reject";
    public const string Escalate = "Escalate";
    public const string Remind = "Remind";
    public const string Cancel = "Cancel";
}

/// <summary>
/// 业务与协作任务实体，对应表 <c>sys_task</c>。
/// </summary>
[SugarTable("sys_task")]
public class SysTask : EntityBase
{
    [SugarColumn(ColumnName = "type", Length = 64)]
    public string Type { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "title", Length = 200)]
    public string Title { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "content", ColumnDataType = "text", IsNullable = true)]
    public string? Content { get; set; }

    [SugarColumn(ColumnName = "link_page", Length = 128, IsNullable = true)]
    public string? LinkPage { get; set; }

    [SugarColumn(ColumnName = "link_id", IsNullable = true)]
    public long? LinkId { get; set; }

    [SugarColumn(ColumnName = "assignee_type", Length = 16)]
    public string AssigneeType { get; set; } = TaskAssigneeTypes.User;

    [SugarColumn(ColumnName = "assignee_id")]
    public long AssigneeId { get; set; }

    [SugarColumn(ColumnName = "claimed_by", IsNullable = true)]
    public long? ClaimedBy { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = TaskStatuses.Open;

    [SugarColumn(ColumnName = "due_at", IsNullable = true)]
    public DateTime? DueAt { get; set; }

    [SugarColumn(ColumnName = "escalation_level")]
    public int EscalationLevel { get; set; }

    [SugarColumn(ColumnName = "last_reminded_at", IsNullable = true)]
    public DateTime? LastRemindedAt { get; set; }

    [SugarColumn(ColumnName = "source_type", Length = 64, IsNullable = true)]
    public string? SourceType { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "reporter_id")]
    public long ReporterId { get; set; }

    [SugarColumn(ColumnName = "require_reporter_confirm")]
    public bool RequireReporterConfirm { get; set; }
}

/// <summary>
/// 任务处理组实体，对应表 <c>sys_task_group</c>。
/// </summary>
[SugarTable("sys_task_group")]
public class SysTaskGroup : EntityBase
{
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "leader_user_id", IsNullable = true)]
    public long? LeaderUserId { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = 1;
}

/// <summary>
/// 任务处理组成员实体，对应表 <c>sys_task_group_member</c>。
/// </summary>
[SugarTable("sys_task_group_member")]
public class SysTaskGroupMember : EntityBase
{
    [SugarColumn(ColumnName = "group_id")]
    public long GroupId { get; set; }

    [SugarColumn(ColumnName = "user_id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnName = "is_leader")]
    public bool IsLeader { get; set; }
}

/// <summary>
/// 任务超时逐级升级规则实体，对应表 <c>sys_task_escalation</c>。
/// </summary>
[SugarTable("sys_task_escalation")]
public class SysTaskEscalation : EntityBase
{
    [SugarColumn(ColumnName = "task_type", Length = 64)]
    public string TaskType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "level")]
    public int Level { get; set; }

    [SugarColumn(ColumnName = "after_minutes")]
    public int AfterMinutes { get; set; }

    [SugarColumn(ColumnName = "to_group_id")]
    public long ToGroupId { get; set; }
}

/// <summary>
/// 任务流转日志实体，对应表 <c>sys_task_log</c>。
/// </summary>
[SugarTable("sys_task_log")]
public class SysTaskLog : EntityBase
{
    [SugarColumn(ColumnName = "task_id")]
    public long TaskId { get; set; }

    [SugarColumn(ColumnName = "action", Length = 32)]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "note", Length = 1000, IsNullable = true)]
    public string? Note { get; set; }

    [SugarColumn(ColumnName = "operator_id", IsNullable = true)]
    public long? OperatorId { get; set; }

    [SugarColumn(ColumnName = "at")]
    public DateTime At { get; set; }
}
