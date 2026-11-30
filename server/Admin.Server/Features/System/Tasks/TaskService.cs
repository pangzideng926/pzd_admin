using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Tasks;

public interface ITaskService
{
    Task<PagedResult<TaskDto>> GetPageAsync(TaskPageQuery query, CancellationToken ct = default);
    Task<TaskCountDto> GetMyCountAsync(CancellationToken ct = default);
    Task<TaskDetailDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<TaskDto> CreateAsync(TaskCreateRequest request, CancellationToken ct = default);
    Task<TaskDto> ClaimAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default);
    Task<TaskDto> StartAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default);
    Task<TaskDto> CompleteAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default);
    Task<TaskDto> ReporterConfirmAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default);
    Task<TaskDto> ReporterRejectAsync(long id, TaskRejectRequest request, CancellationToken ct = default);
    Task<TaskDto> AssignAsync(long id, TaskAssignRequest request, CancellationToken ct = default);
    Task<TaskDto> CancelAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default);
    Task<int> AutoCloseBySourceAsync(string sourceType, long sourceId, string? note = null, CancellationToken ct = default);

    Task<PagedResult<TaskGroupDto>> GetGroupsPageAsync(TaskGroupQuery query, CancellationToken ct = default);
    Task<List<TaskGroupDto>> GetAllGroupsAsync(CancellationToken ct = default);
    Task<TaskGroupDetailDto> GetGroupByIdAsync(long id, CancellationToken ct = default);
    Task<TaskGroupDetailDto> CreateGroupAsync(TaskGroupSaveRequest request, CancellationToken ct = default);
    Task<TaskGroupDetailDto> UpdateGroupAsync(long id, TaskGroupSaveRequest request, CancellationToken ct = default);
    Task DeleteGroupAsync(long id, CancellationToken ct = default);
    Task<TaskGroupDetailDto> SetGroupMembersAsync(long id, TaskGroupMembersSaveRequest request, CancellationToken ct = default);

    Task<PagedResult<TaskEscalationDto>> GetEscalationsPageAsync(TaskEscalationQuery query, CancellationToken ct = default);
    Task<TaskEscalationDto> CreateEscalationAsync(TaskEscalationSaveRequest request, CancellationToken ct = default);
    Task<TaskEscalationDto> UpdateEscalationAsync(long id, TaskEscalationSaveRequest request, CancellationToken ct = default);
    Task DeleteEscalationAsync(long id, CancellationToken ct = default);
}

public sealed class TaskService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    IParamResolver paramResolver) : ITaskService
{
    public async Task<PagedResult<TaskDto>> GetPageAsync(TaskPageQuery query, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var scope = (query.Scope ?? "my").Trim().ToLowerInvariant();
        var keyword = query.Keyword?.Trim();

        var sugarQuery = db.Queryable<SysTask>()
            .WhereIF(!string.IsNullOrWhiteSpace(query.Status), t => t.Status == query.Status!.Trim())
            .WhereIF(!string.IsNullOrWhiteSpace(query.Type), t => t.Type == query.Type!.Trim())
            .WhereIF(!string.IsNullOrEmpty(keyword), t => t.Title.Contains(keyword!) || (t.Content != null && t.Content.Contains(keyword!)));

        if (scope == "reported")
        {
            sugarQuery = sugarQuery.Where(t => t.ReporterId == userId);
        }
        else if (scope == "my")
        {
            var (roleIds, groupIds) = await GetUserMembershipIdsAsync(userId, ct);
            sugarQuery = FilterAssignedToUser(sugarQuery, userId, roleIds, groupIds);
        }
        else if (scope != "all")
        {
            throw new BizException($"不支持的任务范围 '{query.Scope}'");
        }

        RefAsync<int> total = 0;
        var items = await sugarQuery
            .OrderByDescending(t => t.Id)
            .ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<TaskDto>
        {
            Items = items.Select(MapTaskDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<TaskCountDto> GetMyCountAsync(CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var (roleIds, groupIds) = await GetUserMembershipIdsAsync(userId, ct);

        var openCount = await FilterAssignedToUser(db.Queryable<SysTask>(), userId, roleIds, groupIds)
            .Where(t => t.Status == TaskStatuses.Open)
            .CountAsync(ct);

        var inProgressCount = await FilterAssignedToUser(db.Queryable<SysTask>(), userId, roleIds, groupIds)
            .Where(t => t.Status == TaskStatuses.InProgress)
            .CountAsync(ct);

        var pendingConfirmCount = await db.Queryable<SysTask>()
            .Where(t => t.ReporterId == userId && t.Status == TaskStatuses.Done)
            .CountAsync(ct);

        return new TaskCountDto
        {
            Count = openCount + inProgressCount,
            OpenCount = openCount,
            InProgressCount = inProgressCount,
            PendingConfirmCount = pendingConfirmCount
        };
    }

    public async Task<TaskDetailDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var task = await RequireTaskAsync(id, ct);
        var logs = await db.Queryable<SysTaskLog>()
            .Where(l => l.TaskId == id)
            .OrderBy(l => l.At)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        return new TaskDetailDto
        {
            Id = task.Id,
            Type = task.Type,
            Title = task.Title,
            Content = task.Content,
            LinkPage = task.LinkPage,
            LinkId = task.LinkId,
            AssigneeType = task.AssigneeType,
            AssigneeId = task.AssigneeId,
            ClaimedBy = task.ClaimedBy,
            Status = task.Status,
            DueAt = task.DueAt,
            EscalationLevel = task.EscalationLevel,
            LastRemindedAt = task.LastRemindedAt,
            SourceType = task.SourceType,
            SourceId = task.SourceId,
            ReporterId = task.ReporterId,
            RequireReporterConfirm = task.RequireReporterConfirm,
            CreatedAt = task.CreatedAt,
            UpdatedAt = task.UpdatedAt,
            Logs = logs.Select(MapLogDto).ToList()
        };
    }

    public async Task<TaskDto> CreateAsync(TaskCreateRequest request, CancellationToken ct = default)
    {
        await ValidateAssigneeExistsAsync(request.AssigneeType, request.AssigneeId, ct);

        var now = DateTime.UtcNow;
        var dueAt = request.DueAt ?? await ResolveDefaultDueAtAsync(now, ct);
        var reporterId = request.ReporterId is > 0 ? request.ReporterId.Value : (currentUser.UserId ?? 0);

        var entity = new SysTask
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Type = request.Type.Trim(),
            Title = request.Title.Trim(),
            Content = request.Content,
            LinkPage = request.LinkPage?.Trim(),
            LinkId = request.LinkId,
            AssigneeType = request.AssigneeType,
            AssigneeId = request.AssigneeId,
            Status = TaskStatuses.Open,
            DueAt = dueAt,
            EscalationLevel = 0,
            SourceType = request.SourceType?.Trim(),
            SourceId = request.SourceId,
            ReporterId = reporterId,
            RequireReporterConfirm = request.RequireReporterConfirm
        };

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(entity.Id, TaskLogActions.Create, "创建任务", currentUser.UserId, now, ct);
        });

        return MapTaskDto(entity);
    }

    public async Task<TaskDto> ClaimAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status != TaskStatuses.Open)
        {
            throw new BizException("仅待处理（Open）状态的任务可认领");
        }

        if (task.ClaimedBy.HasValue && task.ClaimedBy.Value != userId)
        {
            throw new BizException("任务已被其他人认领");
        }

        if (!await CanUserHandleTaskAsync(task, userId, ct))
        {
            throw new BizException("无权认领该任务", 403, 403);
        }

        var now = DateTime.UtcNow;
        task.ClaimedBy = userId;
        task.Status = TaskStatuses.InProgress;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(task.Id, TaskLogActions.Assign, request?.Note ?? "认领任务", userId, now, ct);
            await InsertLogAsync(task.Id, TaskLogActions.Start, "开始处理", userId, now, ct);
        });

        return MapTaskDto(task);
    }

    public async Task<TaskDto> StartAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status != TaskStatuses.Open)
        {
            throw new BizException("仅待处理（Open）状态的任务可开始处理");
        }

        if (!await CanUserHandleTaskAsync(task, userId, ct))
        {
            throw new BizException("无权处理该任务", 403, 403);
        }

        var now = DateTime.UtcNow;
        task.ClaimedBy ??= userId;
        task.Status = TaskStatuses.InProgress;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(task.Id, TaskLogActions.Start, request?.Note ?? "开始处理任务", userId, now, ct);
        });

        return MapTaskDto(task);
    }

    public async Task<TaskDto> CompleteAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status != TaskStatuses.InProgress)
        {
            throw new BizException("仅处理中（InProgress）状态的任务可完成");
        }

        if (!await IsCurrentHandlerAsync(task, userId, ct))
        {
            throw new BizException("仅当前处理人可完成该任务", 403, 403);
        }

        var now = DateTime.UtcNow;
        task.Status = task.RequireReporterConfirm ? TaskStatuses.Done : TaskStatuses.Closed;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(task.Id, TaskLogActions.Complete, request?.Note, userId, now, ct);
        });

        return MapTaskDto(task);
    }

    public async Task<TaskDto> ReporterConfirmAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status != TaskStatuses.Done)
        {
            throw new BizException("仅待提报人确认（Done）的任务可执行确认关闭");
        }

        if (task.ReporterId != userId)
        {
            throw new BizException("仅提报人可确认关闭任务", 403, 403);
        }

        var now = DateTime.UtcNow;
        task.Status = TaskStatuses.Closed;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(task.Id, TaskLogActions.Confirm, request?.Note, userId, now, ct);
        });

        return MapTaskDto(task);
    }

    public async Task<TaskDto> ReporterRejectAsync(long id, TaskRejectRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status != TaskStatuses.Done)
        {
            throw new BizException("仅待提报人确认（Done）的任务可执行退回");
        }

        if (task.ReporterId != userId)
        {
            throw new BizException("仅提报人可退回任务", 403, 403);
        }

        if (string.IsNullOrWhiteSpace(request.Note))
        {
            throw new BizException("退回原因不能为空");
        }

        var now = DateTime.UtcNow;
        task.Status = TaskStatuses.InProgress;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(task.Id, TaskLogActions.Reject, request.Note.Trim(), userId, now, ct);
        });

        return MapTaskDto(task);
    }

    public async Task<TaskDto> AssignAsync(long id, TaskAssignRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status is TaskStatuses.Closed or TaskStatuses.Cancelled)
        {
            throw new BizException("已关闭或已取消的任务不能重新指派");
        }

        await ValidateAssigneeExistsAsync(request.AssigneeType, request.AssigneeId, ct);

        var now = DateTime.UtcNow;
        task.AssigneeType = request.AssigneeType;
        task.AssigneeId = request.AssigneeId;
        task.ClaimedBy = null;
        task.Status = TaskStatuses.Open;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(
                task.Id,
                TaskLogActions.Assign,
                request.Note ?? $"指派给 {request.AssigneeType}:{request.AssigneeId}",
                userId,
                now,
                ct);
        });

        return MapTaskDto(task);
    }

    public async Task<TaskDto> CancelAsync(long id, TaskNoteRequest? request = null, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var task = await RequireTaskAsync(id, ct);

        if (task.Status is TaskStatuses.Closed or TaskStatuses.Cancelled)
        {
            throw new BizException("已关闭或已取消的任务不能取消");
        }

        if (task.ReporterId != userId && !currentUser.IsTenantAdmin && !currentUser.IsSuperAdmin)
        {
            throw new BizException("仅提报人或管理员可取消任务", 403, 403);
        }

        var now = DateTime.UtcNow;
        task.Status = TaskStatuses.Cancelled;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await InsertLogAsync(task.Id, TaskLogActions.Cancel, request?.Note ?? "取消任务", userId, now, ct);
        });

        return MapTaskDto(task);
    }

    public async Task<int> AutoCloseBySourceAsync(
        string sourceType,
        long sourceId,
        string? note = null,
        CancellationToken ct = default)
    {
        var normalizedType = sourceType.Trim();
        var openTasks = await db.Queryable<SysTask>()
            .Where(t => t.SourceType == normalizedType
                        && t.SourceId == sourceId
                        && t.Status != TaskStatuses.Closed
                        && t.Status != TaskStatuses.Cancelled)
            .ToListAsync(ct);

        if (openTasks.Count == 0)
        {
            return 0;
        }

        var now = DateTime.UtcNow;
        var logNote = string.IsNullOrWhiteSpace(note) ? "关联单据处理完成，系统自动关闭" : note.Trim();
        var logs = new List<SysTaskLog>(openTasks.Count);

        foreach (var task in openTasks)
        {
            task.Status = TaskStatuses.Closed;
            logs.Add(new SysTaskLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TaskId = task.Id,
                Action = TaskLogActions.Confirm,
                Note = logNote,
                OperatorId = currentUser.UserId,
                At = now
            });
        }

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(openTasks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await db.Insertable(logs).ExecuteCommandAsync(ct);
        });

        return openTasks.Count;
    }

    // ---------------- Task Groups ----------------

    public async Task<PagedResult<TaskGroupDto>> GetGroupsPageAsync(TaskGroupQuery query, CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<SysTaskGroup>()
            .WhereIF(!string.IsNullOrEmpty(keyword), g => g.Name.Contains(keyword!) || g.Code.Contains(keyword!))
            .WhereIF(query.Status.HasValue, g => g.Status == query.Status!.Value)
            .OrderByDescending(g => g.Id);

        RefAsync<int> total = 0;
        var groups = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var memberCounts = await LoadMemberCountsAsync(groups.Select(g => g.Id).ToList(), ct);

        return new PagedResult<TaskGroupDto>
        {
            Items = groups.Select(g => MapGroupDto(g, memberCounts.GetValueOrDefault(g.Id))).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<TaskGroupDto>> GetAllGroupsAsync(CancellationToken ct = default)
    {
        var groups = await db.Queryable<SysTaskGroup>()
            .Where(g => g.Status == 1)
            .OrderBy(g => g.Code)
            .ToListAsync(ct);

        var memberCounts = await LoadMemberCountsAsync(groups.Select(g => g.Id).ToList(), ct);
        return groups.Select(g => MapGroupDto(g, memberCounts.GetValueOrDefault(g.Id))).ToList();
    }

    public async Task<TaskGroupDetailDto> GetGroupByIdAsync(long id, CancellationToken ct = default)
    {
        var group = await db.Queryable<SysTaskGroup>()
            .Where(g => g.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("任务处理组不存在", 404, 404);

        var members = await db.Queryable<SysTaskGroupMember>()
            .Where(m => m.GroupId == id)
            .OrderByDescending(m => m.IsLeader)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);

        return MapGroupDetailDto(group, members);
    }

    public async Task<TaskGroupDetailDto> CreateGroupAsync(TaskGroupSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysTaskGroup>().AnyAsync(g => g.Code == code, ct);
        if (exists)
        {
            throw new BizException($"处理组编码 '{code}' 已存在");
        }

        var entity = new SysTaskGroup
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = code,
            Name = request.Name.Trim(),
            LeaderUserId = request.LeaderUserId,
            Status = request.Status
        };

        var members = BuildGroupMembers(entity.Id, request.Members);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            if (members.Count > 0)
            {
                await db.Insertable(members).ExecuteCommandAsync(ct);
            }
        });

        return MapGroupDetailDto(entity, members);
    }

    public async Task<TaskGroupDetailDto> UpdateGroupAsync(long id, TaskGroupSaveRequest request, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysTaskGroup>()
            .Where(g => g.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("任务处理组不存在", 404, 404);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<SysTaskGroup>().AnyAsync(g => g.Code == code && g.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"处理组编码 '{code}' 已存在");
        }

        entity.Code = code;
        entity.Name = request.Name.Trim();
        entity.LeaderUserId = request.LeaderUserId;
        entity.Status = request.Status;

        List<SysTaskGroupMember> members;
        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            if (request.Members is not null)
            {
                await db.SoftDeleteAsync<SysTaskGroupMember>(m => m.GroupId == id, currentUser.UserId);
                var toInsert = BuildGroupMembers(id, request.Members);
                if (toInsert.Count > 0)
                {
                    await db.Insertable(toInsert).ExecuteCommandAsync(ct);
                }
            }
        });

        members = await db.Queryable<SysTaskGroupMember>().Where(m => m.GroupId == id).ToListAsync(ct);
        return MapGroupDetailDto(entity, members);
    }

    public async Task DeleteGroupAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysTaskGroup>().AnyAsync(g => g.Id == id, ct);
        if (!exists)
        {
            throw new BizException("任务处理组不存在", 404, 404);
        }

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteByIdAsync<SysTaskGroup>(id, currentUser.UserId);
            await db.SoftDeleteAsync<SysTaskGroupMember>(m => m.GroupId == id, currentUser.UserId);
        });
    }

    public async Task<TaskGroupDetailDto> SetGroupMembersAsync(
        long id,
        TaskGroupMembersSaveRequest request,
        CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysTaskGroup>()
            .Where(g => g.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("任务处理组不存在", 404, 404);

        var members = BuildGroupMembers(id, request.Members);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteAsync<SysTaskGroupMember>(m => m.GroupId == id, currentUser.UserId);
            if (members.Count > 0)
            {
                await db.Insertable(members).ExecuteCommandAsync(ct);
            }
        });

        return MapGroupDetailDto(entity, members);
    }

    // ---------------- Task Escalations ----------------

    public async Task<PagedResult<TaskEscalationDto>> GetEscalationsPageAsync(
        TaskEscalationQuery query,
        CancellationToken ct = default)
    {
        var taskType = query.TaskType?.Trim();
        var sugarQuery = db.Queryable<SysTaskEscalation>()
            .WhereIF(!string.IsNullOrEmpty(taskType), e => e.TaskType == taskType!)
            .OrderBy(e => e.TaskType)
            .OrderBy(e => e.Level);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<TaskEscalationDto>
        {
            Items = items.Select(MapEscalationDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<TaskEscalationDto> CreateEscalationAsync(
        TaskEscalationSaveRequest request,
        CancellationToken ct = default)
    {
        var taskType = request.TaskType.Trim();
        var dup = await db.Queryable<SysTaskEscalation>()
            .AnyAsync(e => e.TaskType == taskType && e.Level == request.Level, ct);
        if (dup)
        {
            throw new BizException($"任务类型 '{taskType}' 的 Level {request.Level} 升级规则已存在");
        }

        await RequireTaskGroupAsync(request.ToGroupId, ct);

        var entity = new SysTaskEscalation
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TaskType = taskType,
            Level = request.Level,
            AfterMinutes = request.AfterMinutes,
            ToGroupId = request.ToGroupId
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapEscalationDto(entity);
    }

    public async Task<TaskEscalationDto> UpdateEscalationAsync(
        long id,
        TaskEscalationSaveRequest request,
        CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysTaskEscalation>()
            .Where(e => e.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("任务升级规则不存在", 404, 404);

        var taskType = request.TaskType.Trim();
        var dup = await db.Queryable<SysTaskEscalation>()
            .AnyAsync(e => e.TaskType == taskType && e.Level == request.Level && e.Id != id, ct);
        if (dup)
        {
            throw new BizException($"任务类型 '{taskType}' 的 Level {request.Level} 升级规则已存在");
        }

        await RequireTaskGroupAsync(request.ToGroupId, ct);

        entity.TaskType = taskType;
        entity.Level = request.Level;
        entity.AfterMinutes = request.AfterMinutes;
        entity.ToGroupId = request.ToGroupId;

        await db.Updateable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapEscalationDto(entity);
    }

    public async Task DeleteEscalationAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysTaskEscalation>().AnyAsync(e => e.Id == id, ct);
        if (!exists)
        {
            throw new BizException("任务升级规则不存在", 404, 404);
        }

        await db.SoftDeleteByIdAsync<SysTaskEscalation>(id, currentUser.UserId);
    }

    // ---------------- Private Helpers ----------------

    private long RequireUserId()
        => currentUser.UserId ?? throw new BizException("未登录或用户信息缺失", 401, 401);

    private async Task<SysTask> RequireTaskAsync(long id, CancellationToken ct)
        => await db.Queryable<SysTask>().Where(t => t.Id == id).FirstAsync(ct)
           ?? throw new BizException("任务不存在", 404, 404);

    private async Task RequireTaskGroupAsync(long groupId, CancellationToken ct)
    {
        var exists = await db.Queryable<SysTaskGroup>().AnyAsync(g => g.Id == groupId, ct);
        if (!exists)
        {
            throw new BizException("目标任务处理组不存在");
        }
    }

    private async Task ValidateAssigneeExistsAsync(string assigneeType, long assigneeId, CancellationToken ct)
    {
        switch (assigneeType)
        {
            case TaskAssigneeTypes.User:
            {
                bool exists;
                using (db.WithoutDataScopeFilter())
                {
                    exists = await db.Queryable<SysUser>().AnyAsync(u => u.Id == assigneeId, ct);
                }
                if (!exists) throw new BizException("指派用户不存在");
                break;
            }
            case TaskAssigneeTypes.Role:
            {
                var exists = await db.Queryable<SysRole>().AnyAsync(r => r.Id == assigneeId, ct);
                if (!exists) throw new BizException("指派角色不存在");
                break;
            }
            case TaskAssigneeTypes.Group:
                await RequireTaskGroupAsync(assigneeId, ct);
                break;
            default:
                throw new BizException($"不支持的指派对象类型 '{assigneeType}'");
        }
    }

    private async Task<DateTime?> ResolveDefaultDueAtAsync(DateTime utcNow, CancellationToken ct)
    {
        try
        {
            var minutes = await paramResolver.GetAsync<int>("sys.task.default_due_minutes", ct: ct);
            return minutes > 0 ? utcNow.AddMinutes(minutes) : null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<(List<long> RoleIds, List<long> GroupIds)> GetUserMembershipIdsAsync(long userId, CancellationToken ct)
    {
        var roleIds = await db.Queryable<SysUserRole>()
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync(ct);

        var groupIds = await db.Queryable<SysTaskGroupMember>()
            .Where(gm => gm.UserId == userId)
            .Select(gm => gm.GroupId)
            .ToListAsync(ct);

        return (roleIds, groupIds);
    }

    private static ISugarQueryable<SysTask> FilterAssignedToUser(
        ISugarQueryable<SysTask> query,
        long userId,
        List<long> roleIds,
        List<long> groupIds)
    {
        return query.Where(t =>
            t.ClaimedBy == userId
            || (t.ClaimedBy == null
                && ((t.AssigneeType == TaskAssigneeTypes.User && t.AssigneeId == userId)
                    || (roleIds.Count > 0 && t.AssigneeType == TaskAssigneeTypes.Role && roleIds.Contains(t.AssigneeId))
                    || (groupIds.Count > 0 && t.AssigneeType == TaskAssigneeTypes.Group && groupIds.Contains(t.AssigneeId)))));
    }

    private async Task<bool> CanUserHandleTaskAsync(SysTask task, long userId, CancellationToken ct)
    {
        return task.AssigneeType switch
        {
            TaskAssigneeTypes.User => task.AssigneeId == userId,
            TaskAssigneeTypes.Role => await db.Queryable<SysUserRole>()
                .AnyAsync(ur => ur.UserId == userId && ur.RoleId == task.AssigneeId, ct),
            TaskAssigneeTypes.Group => await db.Queryable<SysTaskGroupMember>()
                .AnyAsync(gm => gm.GroupId == task.AssigneeId && gm.UserId == userId, ct),
            _ => false
        };
    }

    private async Task<bool> IsCurrentHandlerAsync(SysTask task, long userId, CancellationToken ct)
    {
        if (task.ClaimedBy.HasValue)
        {
            return task.ClaimedBy.Value == userId;
        }

        return await CanUserHandleTaskAsync(task, userId, ct);
    }

    private Task InsertLogAsync(
        long taskId,
        string action,
        string? note,
        long? operatorId,
        DateTime at,
        CancellationToken ct)
    {
        var log = new SysTaskLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TaskId = taskId,
            Action = action,
            Note = note,
            OperatorId = operatorId,
            At = at
        };
        return db.Insertable(log).ExecuteCommandAsync(ct);
    }

    private async Task<Dictionary<long, int>> LoadMemberCountsAsync(List<long> groupIds, CancellationToken ct)
    {
        if (groupIds.Count == 0)
        {
            return [];
        }

        var members = await db.Queryable<SysTaskGroupMember>()
            .Where(m => groupIds.Contains(m.GroupId))
            .Select(m => m.GroupId)
            .ToListAsync(ct);

        return members.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
    }

    private static List<SysTaskGroupMember> BuildGroupMembers(long groupId, IReadOnlyList<TaskGroupMemberItem>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        return items
            .Where(i => i.UserId > 0)
            .GroupBy(i => i.UserId)
            .Select(g => new SysTaskGroupMember
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                GroupId = groupId,
                UserId = g.Key,
                IsLeader = g.Any(x => x.IsLeader)
            })
            .ToList();
    }

    private static TaskDto MapTaskDto(SysTask entity)
        => new()
        {
            Id = entity.Id,
            Type = entity.Type,
            Title = entity.Title,
            Content = entity.Content,
            LinkPage = entity.LinkPage,
            LinkId = entity.LinkId,
            AssigneeType = entity.AssigneeType,
            AssigneeId = entity.AssigneeId,
            ClaimedBy = entity.ClaimedBy,
            Status = entity.Status,
            DueAt = entity.DueAt,
            EscalationLevel = entity.EscalationLevel,
            LastRemindedAt = entity.LastRemindedAt,
            SourceType = entity.SourceType,
            SourceId = entity.SourceId,
            ReporterId = entity.ReporterId,
            RequireReporterConfirm = entity.RequireReporterConfirm,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };

    private static TaskLogDto MapLogDto(SysTaskLog entity)
        => new()
        {
            Id = entity.Id,
            TaskId = entity.TaskId,
            Action = entity.Action,
            Note = entity.Note,
            OperatorId = entity.OperatorId,
            At = entity.At
        };

    private static TaskGroupDto MapGroupDto(SysTaskGroup entity, int memberCount)
        => new()
        {
            Id = entity.Id,
            Code = entity.Code,
            Name = entity.Name,
            LeaderUserId = entity.LeaderUserId,
            Status = entity.Status,
            MemberCount = memberCount,
            CreatedAt = entity.CreatedAt
        };

    private static TaskGroupDetailDto MapGroupDetailDto(SysTaskGroup entity, List<SysTaskGroupMember> members)
        => new()
        {
            Id = entity.Id,
            Code = entity.Code,
            Name = entity.Name,
            LeaderUserId = entity.LeaderUserId,
            Status = entity.Status,
            MemberCount = members.Count,
            CreatedAt = entity.CreatedAt,
            Members = members.Select(m => new TaskGroupMemberDto
            {
                Id = m.Id,
                GroupId = m.GroupId,
                UserId = m.UserId,
                IsLeader = m.IsLeader
            }).ToList()
        };

    private static TaskEscalationDto MapEscalationDto(SysTaskEscalation entity)
        => new()
        {
            Id = entity.Id,
            TaskType = entity.TaskType,
            Level = entity.Level,
            AfterMinutes = entity.AfterMinutes,
            ToGroupId = entity.ToGroupId,
            CreatedAt = entity.CreatedAt
        };
}
