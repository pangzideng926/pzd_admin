using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Tasks;

public sealed record TaskTimeoutScanResult(int RemindedCount, int EscalatedCount);

/// <summary>
/// 任务超时扫描服务：触发首次超时提醒（抄送处理组长/机构管理员）并按 <c>sys_task_escalation</c> 逐级/跃迁升级与转组。
/// </summary>
public sealed class TaskTimeoutScanService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ITaskNotificationPublisher notificationPublisher)
{
    public async Task<TaskTimeoutScanResult> ScanAllTenantsAsync(
        DateTime? utcNow = null,
        CancellationToken ct = default)
    {
        List<long> tenantIds;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted && t.Status == 1)
                .Select(t => t.Id)
                .ToListAsync(ct);
        }

        var remindedTotal = 0;
        var escalatedTotal = 0;
        foreach (var tenantId in tenantIds)
        {
            var result = await ScanTenantAsync(tenantId, utcNow, ct);
            remindedTotal += result.RemindedCount;
            escalatedTotal += result.EscalatedCount;
        }

        return new TaskTimeoutScanResult(remindedTotal, escalatedTotal);
    }

    public async Task<TaskTimeoutScanResult> ScanTenantAsync(
        long tenantId,
        DateTime? utcNow = null,
        CancellationToken ct = default)
    {
        using (currentTenant.Change(tenantId))
        {
            return await ScanCurrentTenantAsync(utcNow, ct);
        }
    }

    public async Task<TaskTimeoutScanResult> ScanCurrentTenantAsync(
        DateTime? utcNow = null,
        CancellationToken ct = default)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var tenantId = currentTenant.TenantId ?? 0;

        var overdueTasks = await db.Queryable<SysTask>()
            .Where(t => t.DueAt != null
                        && t.DueAt <= now
                        && t.Status != TaskStatuses.Closed
                        && t.Status != TaskStatuses.Cancelled)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        if (overdueTasks.Count == 0)
        {
            return new TaskTimeoutScanResult(0, 0);
        }

        var rules = await db.Queryable<SysTaskEscalation>()
            .OrderBy(e => e.Level)
            .ToListAsync(ct);

        var rulesByType = rules
            .GroupBy(r => r.TaskType, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var remindedCount = 0;
        var escalatedCount = 0;

        foreach (var task in overdueTasks)
        {
            var logs = new List<SysTaskLog>();
            TaskTimeoutReminderNotification? pendingReminder = null;
            TaskEscalatedNotification? pendingEscalation = null;

            if (!task.LastRemindedAt.HasValue)
            {
                var (recipients, ccUsers) = await ResolveRecipientsAndLeadersAsync(task, ct);
                task.LastRemindedAt = now;
                logs.Add(new SysTaskLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TaskId = task.Id,
                    Action = TaskLogActions.Remind,
                    Note = "任务已超时，发送超时提醒并抄送主管",
                    OperatorId = null,
                    At = now
                });
                pendingReminder = new TaskTimeoutReminderNotification(
                    TenantId: tenantId,
                    TaskId: task.Id,
                    TaskType: task.Type,
                    Title: task.Title,
                    DueAt: task.DueAt!.Value,
                    RecipientUserIds: recipients,
                    CcUserIds: ccUsers);
            }

            if (rulesByType.TryGetValue(task.Type, out var typeRules))
            {
                var targetRule = typeRules
                    .Where(r => r.Level > task.EscalationLevel
                                && now >= task.DueAt!.Value.AddMinutes(r.AfterMinutes))
                    .OrderByDescending(r => r.Level)
                    .ThenByDescending(r => r.AfterMinutes)
                    .FirstOrDefault();

                if (targetRule is not null)
                {
                    var fromLevel = task.EscalationLevel;
                    task.EscalationLevel = targetRule.Level;
                    task.AssigneeType = TaskAssigneeTypes.Group;
                    task.AssigneeId = targetRule.ToGroupId;
                    task.ClaimedBy = null;
                    if (task.Status == TaskStatuses.InProgress)
                    {
                        task.Status = TaskStatuses.Open;
                    }

                    logs.Add(new SysTaskLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TaskId = task.Id,
                        Action = TaskLogActions.Escalate,
                        Note = $"任务超时升级（Level {fromLevel} -> Level {targetRule.Level}），转交处理组 {targetRule.ToGroupId}",
                        OperatorId = null,
                        At = now
                    });

                    var (newRecipients, newCcUsers) = await ResolveRecipientsAndLeadersAsync(task, ct);
                    pendingEscalation = new TaskEscalatedNotification(
                        TenantId: tenantId,
                        TaskId: task.Id,
                        TaskType: task.Type,
                        Title: task.Title,
                        FromLevel: fromLevel,
                        ToLevel: targetRule.Level,
                        ToGroupId: targetRule.ToGroupId,
                        RecipientUserIds: newRecipients,
                        CcUserIds: newCcUsers);
                }
            }

            if (logs.Count == 0)
            {
                continue;
            }

            await DbTransactionHelper.ExecuteAsync(db, async () =>
            {
                await db.Updateable(task).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                await db.Insertable(logs).ExecuteCommandAsync(ct);
            });

            if (pendingReminder is not null)
            {
                await notificationPublisher.PublishTimeoutReminderAsync(pendingReminder, ct);
                remindedCount++;
            }

            if (pendingEscalation is not null)
            {
                await notificationPublisher.PublishEscalatedAsync(pendingEscalation, ct);
                escalatedCount++;
            }
        }

        return new TaskTimeoutScanResult(remindedCount, escalatedCount);
    }

    private async Task<(IReadOnlyList<long> Recipients, IReadOnlyList<long> CcLeaders)> ResolveRecipientsAndLeadersAsync(
        SysTask task,
        CancellationToken ct)
    {
        var recipients = new HashSet<long>();
        var leaders = new HashSet<long>();

        if (task.ClaimedBy is > 0)
        {
            recipients.Add(task.ClaimedBy.Value);
        }
        else
        {
            switch (task.AssigneeType)
            {
                case TaskAssigneeTypes.User when task.AssigneeId > 0:
                    recipients.Add(task.AssigneeId);
                    break;

                case TaskAssigneeTypes.Role when task.AssigneeId > 0:
                    var roleUserIds = await db.Queryable<SysUserRole>()
                        .Where(ur => ur.RoleId == task.AssigneeId)
                        .Select(ur => ur.UserId)
                        .ToListAsync(ct);
                    foreach (var uid in roleUserIds) recipients.Add(uid);
                    break;

                case TaskAssigneeTypes.Group when task.AssigneeId > 0:
                    var group = await db.Queryable<SysTaskGroup>()
                        .Where(g => g.Id == task.AssigneeId)
                        .FirstAsync(ct);
                    if (group?.LeaderUserId is > 0)
                    {
                        leaders.Add(group.LeaderUserId.Value);
                    }

                    var members = await db.Queryable<SysTaskGroupMember>()
                        .Where(m => m.GroupId == task.AssigneeId)
                        .ToListAsync(ct);
                    foreach (var m in members)
                    {
                        recipients.Add(m.UserId);
                        if (m.IsLeader)
                        {
                            leaders.Add(m.UserId);
                        }
                    }
                    break;
            }
        }

        // Fallback: if no group leader found, locate leaders of groups containing the recipients or tenant admin.
        if (leaders.Count == 0 && recipients.Count > 0)
        {
            var memberGroupIds = await db.Queryable<SysTaskGroupMember>()
                .Where(m => recipients.Contains(m.UserId))
                .Select(m => m.GroupId)
                .Distinct()
                .ToListAsync(ct);

            if (memberGroupIds.Count > 0)
            {
                var groups = await db.Queryable<SysTaskGroup>()
                    .Where(g => memberGroupIds.Contains(g.Id) && g.LeaderUserId != null)
                    .ToListAsync(ct);
                foreach (var g in groups)
                {
                    if (g.LeaderUserId is > 0) leaders.Add(g.LeaderUserId.Value);
                }

                var groupLeaders = await db.Queryable<SysTaskGroupMember>()
                    .Where(m => memberGroupIds.Contains(m.GroupId) && m.IsLeader)
                    .Select(m => m.UserId)
                    .ToListAsync(ct);
                foreach (var lid in groupLeaders) leaders.Add(lid);
            }
        }

        if (leaders.Count == 0)
        {
            using (db.WithoutDataScopeFilter())
            {
                var tenantAdminIds = await db.Queryable<SysUser>()
                    .Where(u => u.IsTenantAdmin && u.Status == 1)
                    .Select(u => u.Id)
                    .ToListAsync(ct);
                foreach (var adminId in tenantAdminIds) leaders.Add(adminId);
            }
        }

        return (recipients.ToList(), leaders.ToList());
    }
}
