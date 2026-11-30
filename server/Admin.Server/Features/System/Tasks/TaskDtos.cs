using Admin.Framework.Web;
using Admin.Server.Features.System.Tasks.Entities;
using FluentValidation;

namespace Admin.Server.Features.System.Tasks;

public sealed class TaskPageQuery : PageQuery
{
    /// <summary>查询范围：<c>my</c>（我的待办）、<c>reported</c>（我提报的）、<c>all</c>（全部）。</summary>
    public string Scope { get; set; } = "my";
    public string? Status { get; set; }
    public string? Type { get; set; }
    public string? Keyword { get; set; }
}

public sealed class TaskCreateRequest
{
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string? LinkPage { get; set; }
    public long? LinkId { get; set; }
    public string AssigneeType { get; set; } = TaskAssigneeTypes.User;
    public long AssigneeId { get; set; }
    public DateTime? DueAt { get; set; }
    public string? SourceType { get; set; }
    public long? SourceId { get; set; }
    public long? ReporterId { get; set; }
    public bool RequireReporterConfirm { get; set; }
}

public sealed class TaskNoteRequest
{
    public string? Note { get; set; }
}

public sealed class TaskRejectRequest
{
    public string Note { get; set; } = string.Empty;
}

public sealed class TaskAssignRequest
{
    public string AssigneeType { get; set; } = TaskAssigneeTypes.User;
    public long AssigneeId { get; set; }
    public string? Note { get; set; }
}

public sealed class TaskCountDto
{
    public int Count { get; set; }
    public int OpenCount { get; set; }
    public int InProgressCount { get; set; }
    public int PendingConfirmCount { get; set; }
}

public class TaskDto
{
    public long Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Content { get; set; }
    public string? LinkPage { get; set; }
    public long? LinkId { get; set; }
    public string AssigneeType { get; set; } = string.Empty;
    public long AssigneeId { get; set; }
    public long? ClaimedBy { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime? DueAt { get; set; }
    public int EscalationLevel { get; set; }
    public DateTime? LastRemindedAt { get; set; }
    public string? SourceType { get; set; }
    public long? SourceId { get; set; }
    public long ReporterId { get; set; }
    public bool RequireReporterConfirm { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class TaskLogDto
{
    public long Id { get; set; }
    public long TaskId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Note { get; set; }
    public long? OperatorId { get; set; }
    public DateTime At { get; set; }
}

public sealed class TaskDetailDto : TaskDto
{
    public List<TaskLogDto> Logs { get; set; } = [];
}

public sealed class TaskGroupQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? Status { get; set; }
}

public sealed class TaskGroupMemberItem
{
    public long UserId { get; set; }
    public bool IsLeader { get; set; }
}

public sealed class TaskGroupSaveRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? LeaderUserId { get; set; }
    public int Status { get; set; } = 1;
    public List<TaskGroupMemberItem>? Members { get; set; }
}

public sealed class TaskGroupMembersSaveRequest
{
    public List<TaskGroupMemberItem> Members { get; set; } = [];
}

public sealed class TaskGroupMemberDto
{
    public long Id { get; set; }
    public long GroupId { get; set; }
    public long UserId { get; set; }
    public bool IsLeader { get; set; }
}

public class TaskGroupDto
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? LeaderUserId { get; set; }
    public int Status { get; set; }
    public int MemberCount { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class TaskGroupDetailDto : TaskGroupDto
{
    public List<TaskGroupMemberDto> Members { get; set; } = [];
}

public sealed class TaskEscalationQuery : PageQuery
{
    public string? TaskType { get; set; }
}

public sealed class TaskEscalationSaveRequest
{
    public string TaskType { get; set; } = string.Empty;
    public int Level { get; set; } = 1;
    public int AfterMinutes { get; set; } = 30;
    public long ToGroupId { get; set; }
}

public sealed class TaskEscalationDto
{
    public long Id { get; set; }
    public string TaskType { get; set; } = string.Empty;
    public int Level { get; set; }
    public int AfterMinutes { get; set; }
    public long ToGroupId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class TaskCreateRequestValidator : AbstractValidator<TaskCreateRequest>
{
    public TaskCreateRequestValidator()
    {
        RuleFor(x => x.Type)
            .NotEmpty().WithMessage("任务类型不能为空")
            .MaximumLength(64).WithMessage("任务类型长度不能超过64个字符");

        RuleFor(x => x.Title)
            .NotEmpty().WithMessage("任务标题不能为空")
            .MaximumLength(200).WithMessage("任务标题长度不能超过200个字符");

        RuleFor(x => x.AssigneeType)
            .Must(TaskAssigneeTypes.IsValid).WithMessage("指派对象类型必须为 User / Role / Group");

        RuleFor(x => x.AssigneeId)
            .GreaterThan(0).WithMessage("必须指定有效的指派对象");
    }
}

public sealed class TaskRejectRequestValidator : AbstractValidator<TaskRejectRequest>
{
    public TaskRejectRequestValidator()
    {
        RuleFor(x => x.Note)
            .NotEmpty().WithMessage("退回原因不能为空")
            .MaximumLength(1000).WithMessage("退回原因长度不能超过1000个字符");
    }
}

public sealed class TaskAssignRequestValidator : AbstractValidator<TaskAssignRequest>
{
    public TaskAssignRequestValidator()
    {
        RuleFor(x => x.AssigneeType)
            .Must(TaskAssigneeTypes.IsValid).WithMessage("指派对象类型必须为 User / Role / Group");

        RuleFor(x => x.AssigneeId)
            .GreaterThan(0).WithMessage("必须指定有效的指派对象");
    }
}

public sealed class TaskGroupSaveRequestValidator : AbstractValidator<TaskGroupSaveRequest>
{
    public TaskGroupSaveRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("处理组编码不能为空")
            .MaximumLength(64).WithMessage("处理组编码长度不能超过64个字符");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("处理组名称不能为空")
            .MaximumLength(100).WithMessage("处理组名称长度不能超过100个字符");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }
}

public sealed class TaskEscalationSaveRequestValidator : AbstractValidator<TaskEscalationSaveRequest>
{
    public TaskEscalationSaveRequestValidator()
    {
        RuleFor(x => x.TaskType)
            .NotEmpty().WithMessage("任务类型不能为空")
            .MaximumLength(64).WithMessage("任务类型长度不能超过64个字符");

        RuleFor(x => x.Level)
            .GreaterThan(0).WithMessage("升级等级必须大于0");

        RuleFor(x => x.AfterMinutes)
            .GreaterThan(0).WithMessage("超时分钟数必须大于0");

        RuleFor(x => x.ToGroupId)
            .GreaterThan(0).WithMessage("升级目标处理组不能为空");
    }
}
