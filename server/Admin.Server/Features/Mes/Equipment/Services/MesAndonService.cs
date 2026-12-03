using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Equipment.Services;

/// <summary>
/// S9 B9-03 安灯呼叫、三级超时升级链、响应/解决时长统计与 PDA 一键呼叫服务实现。
/// </summary>
public sealed class MesAndonService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    ISerialNumberGenerator serialNumberGenerator,
    ITaskService taskService,
    TimeProvider? timeProvider = null) : IMesAndonService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<PagedResult<MesAndonCallDto>> GetCallsAsync(AndonCallQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesAndonCall>()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(c => c.CallNo.Contains(kw) || (c.Description != null && c.Description.Contains(kw)));
        }

        if (!string.IsNullOrWhiteSpace(query.CallType))
        {
            var ctType = MesAndonCallTypes.Normalize(query.CallType);
            q = q.Where(c => c.CallType == ctType);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!MesAndonStatuses.IsValid(query.Status))
            {
                throw new BizException($"无效的安灯呼叫状态 '{query.Status}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
            var status = MesAndonStatuses.Normalize(query.Status);
            q = q.Where(c => c.Status == status);
        }
        else if (query.OnlyActive)
        {
            q = q.Where(c => c.Status == MesAndonStatuses.Open
                             || c.Status == MesAndonStatuses.Acknowledged
                             || c.Status == MesAndonStatuses.Escalated);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(c => c.WorkCenterId == wcId);
        }

        if (query.EquipmentId is > 0)
        {
            var eqId = query.EquipmentId.Value;
            q = q.Where(c => c.EquipmentId == eqId);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(c => c.ReportedAt)
            .OrderByDescending(c => c.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapCallDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesAndonCallDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<MesAndonCallDto> GetCallByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireCallAsync(tenantId, id, ct);
        var mapped = await MapCallDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<MesAndonCallDto> CreateCallAsync(CreateAndonCallRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (!MesAndonCallTypes.IsValid(request.CallType))
        {
            throw new BizException("安灯呼叫类型只能为 equipment、material、quality、safety 或 other", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var callType = MesAndonCallTypes.Normalize(request.CallType);
        var wc = await db.Queryable<MesWorkCenter>()
            .Where(w => w.Id == request.WorkCenterId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("指定的工作中心不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        MesEquipment? equip = null;
        if (request.EquipmentId is > 0)
        {
            equip = await db.Queryable<MesEquipment>()
                .Where(e => e.Id == request.EquipmentId.Value && e.TenantId == tenantId && !e.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的设备不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        MesWorkOrder? wo = null;
        if (request.WorkOrderId is > 0)
        {
            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == request.WorkOrderId.Value && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("关联生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var timeoutMinutes = request.EscalationTimeoutMinutes ?? 15;
        if (timeoutMinutes < 1 || timeoutMinutes > 1440)
        {
            throw new BizException("安灯升级超时分钟数必须在 1 到 1440 之间", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var chain = ResolveEscalationChain(request.EscalationUserIds, request.EscalationChainJson);
        var fallbackUserId = await ResolveFallbackUserIdAsync(tenantId, ct);
        if (chain.Count == 0 && fallbackUserId > 0)
        {
            chain = [fallbackUserId];
        }

        if (chain.Count > 0)
        {
            var validUsers = (await db.Queryable<SysUser>()
                    .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1 && chain.Contains(u.Id))
                    .Select(u => u.Id)
                    .ToListAsync(ct))
                .ToHashSet();

            var invalidIds = chain.Where(id => !validUsers.Contains(id)).ToList();
            if (invalidIds.Count > 0)
            {
                throw new BizException($"升级链中包含不存在或已停用的责任人：{string.Join(",", invalidIds)}", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var reporterId = currentUser.UserId is > 0 ? currentUser.UserId.Value : fallbackUserId;
        var callId = SnowFlakeSingle.Instance.NextId();
        MesAndonCall? created = null;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var callNo = await serialNumberGenerator.NextAsync(
                tenantId,
                MesEquipmentNumberRules.AndonCall,
                async (candidate, token) => await db.Queryable<MesAndonCall>()
                    .AnyAsync(c => c.TenantId == tenantId && !c.IsDeleted && c.CallNo == candidate, token),
                MesEquipmentNumberRules.AndonCallDefaultPattern,
                ct);

            var level1UserId = chain.Count > 0 ? chain[0] : fallbackUserId;
            var typeLabel = MesAndonCallTypes.GetLabel(callType);
            var contentParts = new List<string>
            {
                $"呼叫单号：{callNo}",
                $"呼叫类型：{typeLabel}",
                $"工作中心：{wc.Code} {wc.Name}"
            };
            if (equip is not null)
                contentParts.Add($"设备：{equip.EquipmentCode} {equip.EquipmentName}");
            if (wo is not null)
                contentParts.Add($"工单：{wo.WoNo}");
            if (!string.IsNullOrWhiteSpace(request.Description))
                contentParts.Add($"问题描述：{request.Description.Trim()}");

            long? taskId = null;
            if (level1UserId > 0)
            {
                var task = await taskService.CreateAsync(new TaskCreateRequest
                {
                    Type = "mes_andon",
                    Title = $"[安灯-{typeLabel}] {wc.Name} ({callNo})",
                    Content = string.Join(" | ", contentParts),
                    LinkPage = "mes/andon-oee",
                    LinkId = callId,
                    AssigneeType = TaskAssigneeTypes.User,
                    AssigneeId = level1UserId,
                    DueAt = now.AddMinutes(timeoutMinutes),
                    SourceType = "mes_andon_call",
                    SourceId = callId,
                    ReporterId = reporterId,
                    RequireReporterConfirm = false
                }, ct);
                taskId = task.Id;
            }

            created = new MesAndonCall
            {
                Id = callId,
                TenantId = tenantId,
                CallNo = callNo,
                CallType = callType,
                WorkCenterId = wc.Id,
                EquipmentId = equip?.Id,
                WorkOrderId = wo?.Id,
                Description = NormalizeOptional(request.Description),
                Status = MesAndonStatuses.Open,
                CurrentLevel = 1,
                EscalationTimeoutMinutes = timeoutMinutes,
                EscalationChainJson = chain.Count > 0 ? JsonSerializer.Serialize(chain) : null,
                TaskId = taskId,
                ReportedBy = reporterId,
                ReportedAt = now,
                CreatedBy = reporterId,
                CreatedAt = now,
                UpdatedBy = reporterId,
                UpdatedAt = now
            };

            await db.Insertable(created).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            // 若是设备安灯呼叫且指定了设备，默认联动记录停机状态与停机日志（除非显式 MarkEquipmentDown=false）
            if (callType == MesAndonCallTypes.Equipment && equip is not null && request.MarkEquipmentDown != false)
            {
                if (!MesEquipmentStatuses.IsDowntimeStatus(equip.Status))
                {
                    equip.Status = MesEquipmentStatuses.Down;
                    equip.UpdatedBy = reporterId;
                    equip.UpdatedAt = now;
                    await db.Updateable(equip)
                        .UpdateColumns(e => new { e.Status, e.UpdatedBy, e.UpdatedAt })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }

                var openLog = await db.Queryable<MesDowntimeLog>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.EquipmentId == equip.Id && l.EndAt == null)
                    .OrderByDescending(l => l.StartAt)
                    .FirstAsync(ct);

                if (openLog is null)
                {
                    await db.Insertable(new MesDowntimeLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        EquipmentId = equip.Id,
                        WorkCenterId = equip.WorkCenterId ?? wc.Id,
                        ReasonCode = MesDowntimeReasonCodes.Breakdown,
                        ReasonName = string.IsNullOrWhiteSpace(request.Description)
                            ? "安灯设备呼叫停机"
                            : $"安灯停机：{request.Description.Trim()}",
                        StartAt = now,
                        EndAt = null,
                        DurationMinutes = 0m,
                        AndonCallId = callId,
                        OperatorId = reporterId > 0 ? reporterId : null,
                        Remark = $"关联安灯单 {callNo}",
                        CreatedBy = reporterId,
                        CreatedAt = now,
                        UpdatedBy = reporterId,
                        UpdatedAt = now
                    }).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
                else if (!openLog.AndonCallId.HasValue)
                {
                    openLog.AndonCallId = callId;
                    openLog.UpdatedBy = reporterId;
                    openLog.UpdatedAt = now;
                    await db.Updateable(openLog)
                        .UpdateColumns(l => new { l.AndonCallId, l.UpdatedBy, l.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }, ct);

        return await GetCallByIdAsync(created!.Id, ct);
    }

    public async Task<MesAndonCallDto> AcknowledgeCallAsync(long id, AndonActionRequest? request = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = request?.OccurredAt ?? _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var call = await RequireCallAsync(tenantId, id, ct);
            if (call.Status is MesAndonStatuses.Resolved or MesAndonStatuses.Closed)
            {
                throw new BizException($"安灯呼叫 '{call.CallNo}' 当前状态为 {call.Status}，不允许再次响应", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (call.Status == MesAndonStatuses.Acknowledged && call.AcknowledgedAt.HasValue)
            {
                throw new BizException($"安灯呼叫 '{call.CallNo}' 已响应，请勿重复操作", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var ackAt = now < call.ReportedAt ? call.ReportedAt : now;
            call.Status = MesAndonStatuses.Acknowledged;
            call.AcknowledgedBy = userId > 0 ? userId : call.ReportedBy;
            call.AcknowledgedAt = ackAt;
            call.ResponseSeconds = Math.Max(0, (int)Math.Round((ackAt - call.ReportedAt).TotalSeconds, MidpointRounding.AwayFromZero));
            call.UpdatedBy = userId;
            call.UpdatedAt = now;

            await db.Updateable(call)
                .UpdateColumns(c => new
                {
                    c.Status,
                    c.AcknowledgedBy,
                    c.AcknowledgedAt,
                    c.ResponseSeconds,
                    c.UpdatedBy,
                    c.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            if (call.TaskId is > 0)
            {
                var task = await db.Queryable<SysTask>()
                    .Where(t => t.Id == call.TaskId.Value && t.TenantId == tenantId && !t.IsDeleted)
                    .FirstAsync(ct);
                if (task is not null && task.Status is TaskStatuses.Open or TaskStatuses.InProgress)
                {
                    task.ClaimedBy ??= userId > 0 ? userId : task.AssigneeId;
                    task.Status = TaskStatuses.InProgress;
                    task.UpdatedBy = userId;
                    task.UpdatedAt = now;
                    await db.Updateable(task)
                        .UpdateColumns(t => new { t.ClaimedBy, t.Status, t.UpdatedBy, t.UpdatedAt })
                        .ExecuteCommandAsync(ct);

                    await db.Insertable(new SysTaskLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        TaskId = task.Id,
                        Action = TaskLogActions.Start,
                        Note = string.IsNullOrWhiteSpace(request?.Note) ? "现场已响应安灯呼叫" : request.Note.Trim(),
                        OperatorId = userId > 0 ? userId : null,
                        At = ackAt,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync(ct);
                }
            }
        }, ct);

        return await GetCallByIdAsync(id, ct);
    }

    public async Task<MesAndonCallDto> ResolveCallAsync(long id, AndonActionRequest? request = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = request?.OccurredAt ?? _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var call = await RequireCallAsync(tenantId, id, ct);
            if (call.Status is MesAndonStatuses.Resolved or MesAndonStatuses.Closed)
            {
                throw new BizException($"安灯呼叫 '{call.CallNo}' 当前状态为 {call.Status}，无需重复解决", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var resolveAt = now < call.ReportedAt ? call.ReportedAt : now;
            var resolveSec = Math.Max(0, (int)Math.Round((resolveAt - call.ReportedAt).TotalSeconds, MidpointRounding.AwayFromZero));

            if (!call.AcknowledgedAt.HasValue)
            {
                call.AcknowledgedBy = userId > 0 ? userId : call.ReportedBy;
                call.AcknowledgedAt = resolveAt;
                call.ResponseSeconds = resolveSec;
            }

            call.Status = MesAndonStatuses.Resolved;
            call.ResolvedBy = userId > 0 ? userId : call.ReportedBy;
            call.ResolvedAt = resolveAt;
            call.ResolveSeconds = resolveSec;
            if (!string.IsNullOrWhiteSpace(request?.Note))
            {
                var note = request.Note.Trim();
                call.Description = string.IsNullOrWhiteSpace(call.Description)
                    ? $"[解决说明] {note}"
                    : $"{call.Description} | [解决说明] {note}";
            }
            call.UpdatedBy = userId;
            call.UpdatedAt = now;

            await db.Updateable(call)
                .UpdateColumns(c => new
                {
                    c.Status,
                    c.AcknowledgedBy,
                    c.AcknowledgedAt,
                    c.ResponseSeconds,
                    c.ResolvedBy,
                    c.ResolvedAt,
                    c.ResolveSeconds,
                    c.Description,
                    c.UpdatedBy,
                    c.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            if (call.TaskId is > 0)
            {
                var task = await db.Queryable<SysTask>()
                    .Where(t => t.Id == call.TaskId.Value && t.TenantId == tenantId && !t.IsDeleted)
                    .FirstAsync(ct);
                if (task is not null && task.Status is not (TaskStatuses.Closed or TaskStatuses.Cancelled))
                {
                    task.Status = TaskStatuses.Done;
                    task.UpdatedBy = userId;
                    task.UpdatedAt = now;
                    await db.Updateable(task)
                        .UpdateColumns(t => new { t.Status, t.UpdatedBy, t.UpdatedAt })
                        .ExecuteCommandAsync(ct);

                    await db.Insertable(new SysTaskLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        TaskId = task.Id,
                        Action = TaskLogActions.Complete,
                        Note = string.IsNullOrWhiteSpace(request?.Note) ? "安灯问题已解决" : request.Note.Trim(),
                        OperatorId = userId > 0 ? userId : null,
                        At = resolveAt,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync(ct);
                }
            }

            if (request?.ResumeEquipment == true && call.EquipmentId is > 0)
            {
                var equip = await db.Queryable<MesEquipment>()
                    .Where(e => e.Id == call.EquipmentId.Value && e.TenantId == tenantId && !e.IsDeleted)
                    .FirstAsync(ct);
                if (equip is not null && MesEquipmentStatuses.IsDowntimeStatus(equip.Status))
                {
                    equip.Status = MesEquipmentStatuses.Running;
                    equip.UpdatedBy = userId;
                    equip.UpdatedAt = now;
                    await db.Updateable(equip)
                        .UpdateColumns(e => new { e.Status, e.UpdatedBy, e.UpdatedAt })
                        .EnableDiffLogEvent()
                        .ExecuteCommandAsync(ct);
                }

                var openLogs = await db.Queryable<MesDowntimeLog>()
                    .Where(l => l.TenantId == tenantId
                                && !l.IsDeleted
                                && l.EquipmentId == call.EquipmentId.Value
                                && l.EndAt == null)
                    .ToListAsync(ct);

                foreach (var log in openLogs)
                {
                    var end = resolveAt < log.StartAt ? log.StartAt : resolveAt;
                    log.EndAt = end;
                    log.DurationMinutes = Math.Round((decimal)(end - log.StartAt).TotalMinutes, 2, MidpointRounding.AwayFromZero);
                    log.UpdatedBy = userId;
                    log.UpdatedAt = now;
                    await db.Updateable(log)
                        .UpdateColumns(l => new { l.EndAt, l.DurationMinutes, l.UpdatedBy, l.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }, ct);

        return await GetCallByIdAsync(id, ct);
    }

    public async Task<MesAndonCallDto> CloseCallAsync(long id, AndonActionRequest? request = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = request?.OccurredAt ?? _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var call = await RequireCallAsync(tenantId, id, ct);
            if (call.Status == MesAndonStatuses.Closed)
            {
                throw new BizException($"安灯呼叫 '{call.CallNo}' 已关闭，请勿重复操作", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (call.Status != MesAndonStatuses.Resolved)
            {
                throw new BizException($"安灯呼叫 '{call.CallNo}' 当前状态为 {call.Status}，需先解决（Resolved）后才能关闭", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            call.Status = MesAndonStatuses.Closed;
            call.ClosedBy = userId > 0 ? userId : call.ReportedBy;
            call.ClosedAt = now;
            call.UpdatedBy = userId;
            call.UpdatedAt = now;

            await db.Updateable(call)
                .UpdateColumns(c => new { c.Status, c.ClosedBy, c.ClosedAt, c.UpdatedBy, c.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await taskService.AutoCloseBySourceAsync(
                "mes_andon_call",
                call.Id,
                string.IsNullOrWhiteSpace(request?.Note) ? "安灯呼叫已闭环关闭" : request.Note.Trim(),
                ct);

            if (call.TaskId is > 0)
            {
                var task = await db.Queryable<SysTask>()
                    .Where(t => t.Id == call.TaskId.Value && t.TenantId == tenantId && !t.IsDeleted)
                    .FirstAsync(ct);
                if (task is not null && task.Status is not (TaskStatuses.Closed or TaskStatuses.Cancelled))
                {
                    task.Status = TaskStatuses.Closed;
                    task.UpdatedBy = userId;
                    task.UpdatedAt = now;
                    await db.Updateable(task)
                        .UpdateColumns(t => new { t.Status, t.UpdatedBy, t.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }, ct);

        return await GetCallByIdAsync(id, ct);
    }

    public async Task<ScanAndonEscalationsResultDto> ScanEscalationsAsync(
        ScanAndonEscalationsRequest? request = null,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var asOf = request?.AsOfTime ?? _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var escalatedEntities = new List<MesAndonCall>();
        var scannedCount = 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var candidates = await db.Queryable<MesAndonCall>()
                .Where(c => c.TenantId == tenantId
                            && !c.IsDeleted
                            && c.CurrentLevel < 3
                            && (c.Status == MesAndonStatuses.Open
                                || c.Status == MesAndonStatuses.Acknowledged
                                || c.Status == MesAndonStatuses.Escalated))
                .OrderBy(c => c.ReportedAt)
                .ToListAsync(ct);

            scannedCount = candidates.Count;
            if (candidates.Count == 0)
                return;

            foreach (var call in candidates)
            {
                var refTime = call.LastEscalatedAt
                    ?? (call.Status == MesAndonStatuses.Acknowledged && call.AcknowledgedAt.HasValue
                        ? call.AcknowledgedAt.Value
                        : call.ReportedAt);

                var deadline = refTime.AddMinutes(Math.Max(1, call.EscalationTimeoutMinutes));
                if (asOf < deadline)
                    continue;

                var nextLevel = Math.Min(3, call.CurrentLevel + 1);
                var chain = ParseEscalationChainJson(call.EscalationChainJson);
                long? nextAssigneeId = null;
                if (chain.Count >= nextLevel)
                {
                    nextAssigneeId = chain[nextLevel - 1];
                }
                else if (chain.Count > 0)
                {
                    nextAssigneeId = chain[^1];
                }

                call.CurrentLevel = nextLevel;
                call.Status = MesAndonStatuses.Escalated;
                call.LastEscalatedAt = asOf;
                call.UpdatedBy = userId;
                call.UpdatedAt = asOf;

                await db.Updateable(call)
                    .UpdateColumns(c => new
                    {
                        c.CurrentLevel,
                        c.Status,
                        c.LastEscalatedAt,
                        c.UpdatedBy,
                        c.UpdatedAt
                    })
                    .EnableDiffLogEvent()
                    .ExecuteCommandAsync(ct);

                if (call.TaskId is > 0)
                {
                    var task = await db.Queryable<SysTask>()
                        .Where(t => t.Id == call.TaskId.Value && t.TenantId == tenantId && !t.IsDeleted)
                        .FirstAsync(ct);

                    if (task is not null && task.Status is not (TaskStatuses.Closed or TaskStatuses.Cancelled))
                    {
                        task.EscalationLevel = nextLevel;
                        task.LastRemindedAt = asOf;
                        task.DueAt = asOf.AddMinutes(Math.Max(1, call.EscalationTimeoutMinutes));
                        if (nextAssigneeId is > 0)
                        {
                            task.AssigneeType = TaskAssigneeTypes.User;
                            task.AssigneeId = nextAssigneeId.Value;
                            task.ClaimedBy = null;
                        }
                        task.UpdatedBy = userId;
                        task.UpdatedAt = asOf;

                        await db.Updateable(task)
                            .UpdateColumns(t => new
                            {
                                t.EscalationLevel,
                                t.LastRemindedAt,
                                t.DueAt,
                                t.AssigneeType,
                                t.AssigneeId,
                                t.ClaimedBy,
                                t.UpdatedBy,
                                t.UpdatedAt
                            })
                            .ExecuteCommandAsync(ct);

                        await db.Insertable(new SysTaskLog
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            TaskId = task.Id,
                            Action = TaskLogActions.Escalate,
                            Note = nextAssigneeId is > 0
                                ? $"安灯呼叫 {call.CallNo} 超时升级至 Level {nextLevel}，并转派给责任人 {nextAssigneeId.Value}"
                                : $"安灯呼叫 {call.CallNo} 超时升级至 Level {nextLevel}",
                            OperatorId = userId > 0 ? userId : null,
                            At = asOf,
                            CreatedAt = asOf,
                            UpdatedAt = asOf
                        }).ExecuteCommandAsync(ct);
                    }
                }

                escalatedEntities.Add(call);
            }
        }, ct);

        var mapped = await MapCallDtosAsync(tenantId, escalatedEntities, ct);
        return new ScanAndonEscalationsResultDto
        {
            AsOfTime = asOf,
            ScannedCount = scannedCount,
            EscalatedCount = mapped.Count,
            EscalatedCalls = mapped
        };
    }

    public async Task<AndonStatsDto> GetStatsAsync(AndonStatsQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var q = db.Queryable<MesAndonCall>()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted);

        if (query.StartDate.HasValue)
        {
            var start = query.StartDate.Value.Date;
            q = q.Where(c => c.ReportedAt >= start);
        }

        if (query.EndDate.HasValue)
        {
            var endExclusive = query.EndDate.Value.Date.AddDays(1);
            q = q.Where(c => c.ReportedAt < endExclusive);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(c => c.WorkCenterId == wcId);
        }

        if (!string.IsNullOrWhiteSpace(query.CallType))
        {
            var type = MesAndonCallTypes.Normalize(query.CallType);
            q = q.Where(c => c.CallType == type);
        }

        var calls = await q.ToListAsync(ct);

        static decimal AvgOrZero(IEnumerable<int?> values)
        {
            var list = values.Where(v => v.HasValue).Select(v => (decimal)v!.Value).ToList();
            return list.Count > 0 ? Math.Round(list.Average(), 2, MidpointRounding.AwayFromZero) : 0m;
        }

        var byType = calls
            .GroupBy(c => c.CallType, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var key = g.Key;
                return new AndonTypeStatDto
                {
                    CallType = key,
                    CallTypeName = MesAndonCallTypes.GetLabel(key),
                    Count = g.Count(),
                    ActiveCount = g.Count(c => c.Status is MesAndonStatuses.Open or MesAndonStatuses.Acknowledged or MesAndonStatuses.Escalated),
                    ResolvedOrClosedCount = g.Count(c => c.Status is MesAndonStatuses.Resolved or MesAndonStatuses.Closed),
                    AvgResponseSeconds = AvgOrZero(g.Select(c => c.ResponseSeconds)),
                    AvgResolveSeconds = AvgOrZero(g.Select(c => c.ResolveSeconds))
                };
            })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.CallType, StringComparer.Ordinal)
            .ToList();

        return new AndonStatsDto
        {
            TotalCalls = calls.Count,
            OpenCalls = calls.Count(c => c.Status == MesAndonStatuses.Open),
            AcknowledgedCalls = calls.Count(c => c.Status == MesAndonStatuses.Acknowledged),
            EscalatedCalls = calls.Count(c => c.Status == MesAndonStatuses.Escalated),
            ResolvedCalls = calls.Count(c => c.Status == MesAndonStatuses.Resolved),
            ClosedCalls = calls.Count(c => c.Status == MesAndonStatuses.Closed),
            AvgResponseSeconds = AvgOrZero(calls.Select(c => c.ResponseSeconds)),
            AvgResolveSeconds = AvgOrZero(calls.Select(c => c.ResolveSeconds)),
            ByType = byType
        };
    }

    public async Task<PdaAndonOptionsDto> GetPdaOptionsAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wcs = await db.Queryable<MesWorkCenter>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.Status == 1)
            .OrderBy(w => w.Code)
            .ToListAsync(ct);

        var equips = await db.Queryable<MesEquipment>()
            .Where(e => e.TenantId == tenantId && !e.IsDeleted && e.Status != MesEquipmentStatuses.Retired)
            .OrderBy(e => e.EquipmentCode)
            .ToListAsync(ct);

        var wcMap = wcs.ToDictionary(w => w.Id);

        var activeCalls = await db.Queryable<MesAndonCall>()
            .Where(c => c.TenantId == tenantId
                        && !c.IsDeleted
                        && (c.Status == MesAndonStatuses.Open
                            || c.Status == MesAndonStatuses.Acknowledged
                            || c.Status == MesAndonStatuses.Escalated))
            .OrderByDescending(c => c.ReportedAt)
            .Take(20)
            .ToListAsync(ct);

        var mappedCalls = await MapCallDtosAsync(tenantId, activeCalls, ct);

        return new PdaAndonOptionsDto
        {
            WorkCenters = wcs.Select(w => new PdaAndonWorkCenterOptionDto
            {
                Id = w.Id,
                Code = w.Code,
                Name = w.Name,
                EquipmentId = w.EquipmentId
            }).ToList(),
            Equipments = equips.Select(e =>
            {
                MesWorkCenter? wc = e.WorkCenterId.HasValue && wcMap.TryGetValue(e.WorkCenterId.Value, out var w) ? w : null;
                return new EquipmentOptionDto
                {
                    Id = e.Id,
                    EquipmentCode = e.EquipmentCode,
                    EquipmentName = e.EquipmentName,
                    WorkCenterId = e.WorkCenterId,
                    WorkCenterName = wc?.Name,
                    Status = e.Status
                };
            }).ToList(),
            ActiveCalls = mappedCalls
        };
    }

    // ==================== 内部辅助 ====================

    private async Task<MesAndonCall> RequireCallAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesAndonCall>()
               .Where(c => c.Id == id && c.TenantId == tenantId && !c.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("安灯呼叫记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<long> ResolveFallbackUserIdAsync(long tenantId, CancellationToken ct)
    {
        if (currentUser.UserId is > 0)
            return currentUser.UserId.Value;

        var admin = await db.Queryable<SysUser>()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
            .OrderBy(u => u.Id)
            .FirstAsync(ct);
        return admin?.Id ?? 0;
    }

    private static List<long> ResolveEscalationChain(List<long>? userIds, string? chainJson)
    {
        if (userIds is { Count: > 0 })
        {
            return userIds.Where(id => id > 0).Take(3).ToList();
        }
        return ParseEscalationChainJson(chainJson);
    }

    private static List<long> ParseEscalationChainJson(string? chainJson)
    {
        if (string.IsNullOrWhiteSpace(chainJson))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(chainJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            var result = new List<long>(3);
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (elem.ValueKind == JsonValueKind.Number && elem.TryGetInt64(out var numId) && numId > 0)
                {
                    result.Add(numId);
                }
                else if (elem.ValueKind == JsonValueKind.String
                         && long.TryParse(elem.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var strId)
                         && strId > 0)
                {
                    result.Add(strId);
                }
            }
            return result.Take(3).ToList();
        }
        catch (JsonException)
        {
            throw new BizException("升级链 JSON 格式无效，应为责任人 ID 数组（如 [101, 102, 103]）", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<List<MesAndonCallDto>> MapCallDtosAsync(
        long tenantId,
        IReadOnlyList<MesAndonCall> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var wcIds = rows.Select(r => r.WorkCenterId).Distinct().ToList();
        var eqIds = rows.Where(r => r.EquipmentId is > 0).Select(r => r.EquipmentId!.Value).Distinct().ToList();
        var woIds = rows.Where(r => r.WorkOrderId is > 0).Select(r => r.WorkOrderId!.Value).Distinct().ToList();

        var userIds = new HashSet<long>();
        foreach (var r in rows)
        {
            if (r.ReportedBy > 0) userIds.Add(r.ReportedBy);
            if (r.AcknowledgedBy is > 0) userIds.Add(r.AcknowledgedBy.Value);
            if (r.ResolvedBy is > 0) userIds.Add(r.ResolvedBy.Value);
            if (r.ClosedBy is > 0) userIds.Add(r.ClosedBy.Value);
        }

        var wcMap = (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var eqMap = eqIds.Count > 0
            ? (await db.Queryable<MesEquipment>()
                .Where(e => e.TenantId == tenantId && !e.IsDeleted && eqIds.Contains(e.Id))
                .ToListAsync(ct))
                .ToDictionary(e => e.Id)
            : new Dictionary<long, MesEquipment>();

        var woMap = woIds.Count > 0
            ? (await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkOrder>();

        var userMap = userIds.Count > 0
            ? (await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && userIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        string ResolveUserName(long? uid)
        {
            if (!uid.HasValue || !userMap.TryGetValue(uid.Value, out var u))
                return string.Empty;
            return string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name;
        }

        return rows.Select(c =>
        {
            wcMap.TryGetValue(c.WorkCenterId, out var wc);
            MesEquipment? eq = c.EquipmentId.HasValue && eqMap.TryGetValue(c.EquipmentId.Value, out var e) ? e : null;
            MesWorkOrder? wo = c.WorkOrderId.HasValue && woMap.TryGetValue(c.WorkOrderId.Value, out var w) ? w : null;
            var chainIds = ParseEscalationChainJson(c.EscalationChainJson);

            return new MesAndonCallDto
            {
                Id = c.Id,
                CallNo = c.CallNo,
                CallType = c.CallType,
                CallTypeName = MesAndonCallTypes.GetLabel(c.CallType),
                WorkCenterId = c.WorkCenterId,
                WorkCenterCode = wc?.Code ?? string.Empty,
                WorkCenterName = wc?.Name ?? string.Empty,
                EquipmentId = c.EquipmentId,
                EquipmentCode = eq?.EquipmentCode,
                EquipmentName = eq?.EquipmentName,
                WorkOrderId = c.WorkOrderId,
                WoNo = wo?.WoNo,
                Description = c.Description,
                Status = c.Status,
                CurrentLevel = c.CurrentLevel,
                EscalationTimeoutMinutes = c.EscalationTimeoutMinutes,
                EscalationChainJson = c.EscalationChainJson,
                EscalationUserIds = chainIds,
                TaskId = c.TaskId,
                ReportedBy = c.ReportedBy,
                ReportedByName = ResolveUserName(c.ReportedBy),
                ReportedAt = c.ReportedAt,
                AcknowledgedBy = c.AcknowledgedBy,
                AcknowledgedByName = c.AcknowledgedBy.HasValue ? ResolveUserName(c.AcknowledgedBy) : null,
                AcknowledgedAt = c.AcknowledgedAt,
                ResolvedBy = c.ResolvedBy,
                ResolvedByName = c.ResolvedBy.HasValue ? ResolveUserName(c.ResolvedBy) : null,
                ResolvedAt = c.ResolvedAt,
                ClosedBy = c.ClosedBy,
                ClosedByName = c.ClosedBy.HasValue ? ResolveUserName(c.ClosedBy) : null,
                ClosedAt = c.ClosedAt,
                ResponseSeconds = c.ResponseSeconds,
                ResolveSeconds = c.ResolveSeconds,
                LastEscalatedAt = c.LastEscalatedAt
            };
        }).ToList();
    }
}
