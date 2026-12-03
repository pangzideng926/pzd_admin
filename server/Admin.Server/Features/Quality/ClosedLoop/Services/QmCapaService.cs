using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// CAPA / 8D 闭环与任务中心超期升级服务实现（S8 B8-02）。
/// </summary>
public sealed class QmCapaService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDbLockManager dbLockManager,
    ISerialNumberGenerator serialGenerator,
    ITaskService taskService,
    TimeProvider? timeProvider = null) : IQmCapaService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;
    private long ResolveUserId() => currentUser.UserId ?? throw new UnauthorizedAccessException("未识别当前登录用户");

    public async Task<PagedResult<CapaDto>> GetPageAsync(CapaPageQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : QmsCapaStatuses.Normalize(query.Status);
        var keyword = query.Keyword?.Trim();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var sugarQuery = db.Queryable<QmCapa>()
            .Where(c => c.TenantId == tenantId && !c.IsDeleted)
            .WhereIF(!string.IsNullOrEmpty(status), c => c.Status == status)
            .WhereIF(query.NcId is > 0, c => c.NcId == query.NcId!.Value)
            .WhereIF(query.OwnerUserId is > 0, c => c.OwnerUserId == query.OwnerUserId!.Value)
            .WhereIF(query.Escalated.HasValue, c => c.Escalated == query.Escalated!.Value)
            .WhereIF(query.OverdueOnly == true, c => c.DueDate != null && c.DueDate < now && c.Status != QmsCapaStatuses.Closed)
            .WhereIF(!string.IsNullOrEmpty(keyword), c =>
                c.CapaNo.Contains(keyword!)
                || c.Title.Contains(keyword!)
                || (c.RootCause != null && c.RootCause.Contains(keyword!)))
            .OrderByDescending(c => c.CreatedAt)
            .OrderByDescending(c => c.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(page, pageSize, total, ct);
        var items = await MapDtosAsync(rows, tenantId, ct);

        return new PagedResult<CapaDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<CapaDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var entity = await RequireCapaAsync(id, tenantId, ct);
        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<CapaDto> CreateAsync(CreateCapaRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
            throw new BizException("CAPA 标题不能为空", 422, 422);

        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var orgId = currentUser.OrgId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (request.NcId is > 0)
        {
            var ncExists = await db.Queryable<QmNonconformance>()
                .AnyAsync(n => n.Id == request.NcId.Value && n.TenantId == tenantId && !n.IsDeleted, ct);
            if (!ncExists)
                throw new BizException($"关联的质量异常单 {request.NcId.Value} 不存在", 422, 422);
        }

        QmCapa created = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var capaNo = string.IsNullOrWhiteSpace(request.CapaNo)
                ? await serialGenerator.NextAsync(
                    tenantId,
                    QmsClosedLoopNumberRules.CapaNo,
                    (code, token) => db.Queryable<QmCapa>().AnyAsync(x => x.TenantId == tenantId && x.CapaNo == code && !x.IsDeleted, token),
                    QmsClosedLoopNumberRules.DefaultCapaPattern,
                    ct)
                : request.CapaNo.Trim();

            var duplicate = await db.Queryable<QmCapa>()
                .AnyAsync(x => x.TenantId == tenantId && x.CapaNo == capaNo && !x.IsDeleted, ct);
            if (duplicate)
                throw new BizException($"CAPA 单号 '{capaNo}' 已存在", 422, 422);

            var ownerId = request.OwnerUserId is > 0 ? request.OwnerUserId : userId;

            created = new QmCapa
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                CapaNo = capaNo,
                NcId = request.NcId is > 0 ? request.NcId : null,
                Title = request.Title.Trim(),
                ProblemDesc = NormalizeOptional(request.ProblemDesc),
                ContainmentAction = NormalizeOptional(request.ContainmentAction),
                RootCause = NormalizeOptional(request.RootCause),
                CorrectivePlan = NormalizeOptional(request.CorrectivePlan),
                PreventivePlan = NormalizeOptional(request.PreventivePlan),
                VerificationResult = NormalizeOptional(request.VerificationResult),
                AttachmentsJson = SerializeAttachments(request.Attachments),
                Status = QmsCapaStatuses.Open,
                OwnerUserId = ownerId,
                DueDate = request.DueDate,
                Escalated = false
            };

            await db.Insertable(created).ExecuteCommandAsync(ct);

            if (ownerId is > 0)
            {
                var task = await taskService.CreateAsync(new TaskCreateRequest
                {
                    Type = "QMS_CAPA",
                    Title = $"[CAPA] {created.CapaNo} {created.Title}",
                    Content = created.ProblemDesc ?? $"请推进 CAPA/8D 调查与整改：{created.Title}",
                    LinkPage = "/qms/nc-capa",
                    LinkId = created.Id,
                    AssigneeType = TaskAssigneeTypes.User,
                    AssigneeId = ownerId.Value,
                    DueAt = created.DueDate,
                    SourceType = "qm_capa",
                    SourceId = created.Id,
                    ReporterId = userId,
                    RequireReporterConfirm = false
                }, ct);

                created.TaskId = task.Id;
                await db.Updateable(created)
                    .UpdateColumns(x => new { x.TaskId })
                    .ExecuteCommandAsync(ct);
            }

            if (request.Actions is { Count: > 0 })
            {
                foreach (var actReq in request.Actions)
                {
                    await InsertActionInternalAsync(created, actReq, tenantId, userId, now, ct);
                }
            }
        }, ct);

        return (await MapDtosAsync([created], tenantId, ct))[0];
    }

    public async Task<CapaDto> UpdateAsync(long id, UpdateCapaRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmCapa entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_capa", [id], ct);
            entity = await RequireCapaAsync(id, tenantId, ct);

            if (entity.Status == QmsCapaStatuses.Closed)
                throw new BizException($"CAPA「{entity.CapaNo}」已关闭，不可修改", 422, 422);

            if (!string.IsNullOrWhiteSpace(request.Title))
                entity.Title = request.Title.Trim();
            if (request.ProblemDesc is not null)
                entity.ProblemDesc = NormalizeOptional(request.ProblemDesc);
            if (request.ContainmentAction is not null)
                entity.ContainmentAction = NormalizeOptional(request.ContainmentAction);
            if (request.RootCause is not null)
                entity.RootCause = NormalizeOptional(request.RootCause);
            if (request.CorrectivePlan is not null)
                entity.CorrectivePlan = NormalizeOptional(request.CorrectivePlan);
            if (request.PreventivePlan is not null)
                entity.PreventivePlan = NormalizeOptional(request.PreventivePlan);
            if (request.VerificationResult is not null)
                entity.VerificationResult = NormalizeOptional(request.VerificationResult);
            if (request.Attachments is not null)
                entity.AttachmentsJson = SerializeAttachments(request.Attachments);
            if (request.OwnerUserId is > 0)
                entity.OwnerUserId = request.OwnerUserId;
            if (request.DueDate.HasValue)
                entity.DueDate = request.DueDate;

            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity).ExecuteCommandAsync(ct);
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public Task<CapaDto> StartInvestigationAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default)
        => TransitionStageAsync(id, QmsCapaStatuses.Open, QmsCapaStatuses.Investigating, request, ct);

    public Task<CapaDto> StartActioningAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default)
        => TransitionStageAsync(id, QmsCapaStatuses.Investigating, QmsCapaStatuses.Actioning, request, ct);

    public Task<CapaDto> SubmitVerificationAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default)
        => TransitionStageAsync(id, QmsCapaStatuses.Actioning, QmsCapaStatuses.Verifying, request, ct);

    public Task<CapaDto> CloseAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default)
        => TransitionStageAsync(id, QmsCapaStatuses.Verifying, QmsCapaStatuses.Closed, request, ct);

    private async Task<CapaDto> TransitionStageAsync(
        long id,
        string expectedCurrentStatus,
        string targetStatus,
        AdvanceCapaStageRequest? request,
        CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmCapa entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_capa", [id], ct);
            entity = await RequireCapaAsync(id, tenantId, ct);

            if (!string.Equals(entity.Status, expectedCurrentStatus, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException(
                    $"CAPA「{entity.CapaNo}」当前状态为 {entity.Status}，必须处于 {expectedCurrentStatus} 才可流转至 {targetStatus}",
                    422,
                    422);
            }

            if (request is not null)
            {
                if (request.ProblemDesc is not null) entity.ProblemDesc = NormalizeOptional(request.ProblemDesc);
                if (request.ContainmentAction is not null) entity.ContainmentAction = NormalizeOptional(request.ContainmentAction);
                if (request.RootCause is not null) entity.RootCause = NormalizeOptional(request.RootCause);
                if (request.CorrectivePlan is not null) entity.CorrectivePlan = NormalizeOptional(request.CorrectivePlan);
                if (request.PreventivePlan is not null) entity.PreventivePlan = NormalizeOptional(request.PreventivePlan);
                if (request.VerificationResult is not null) entity.VerificationResult = NormalizeOptional(request.VerificationResult);
                if (request.Attachments is not null) entity.AttachmentsJson = SerializeAttachments(request.Attachments);
            }

            if (targetStatus == QmsCapaStatuses.Closed)
            {
                if (string.IsNullOrWhiteSpace(entity.RootCause))
                    throw new BizException("关闭 CAPA 前必须填写根本原因分析（D4 RootCause）", 422, 422);
                if (string.IsNullOrWhiteSpace(entity.CorrectivePlan))
                    throw new BizException("关闭 CAPA 前必须填写纠正措施方案（D5 CorrectivePlan）", 422, 422);
                if (string.IsNullOrWhiteSpace(entity.PreventivePlan))
                    throw new BizException("关闭 CAPA 前必须填写预防措施方案（D7 PreventivePlan）", 422, 422);
                if (string.IsNullOrWhiteSpace(entity.VerificationResult))
                    throw new BizException("关闭 CAPA 前必须填写效果验证结论（D6/D8 VerificationResult）", 422, 422);

                var actions = await db.Queryable<QmCapaAction>()
                    .Where(a => a.CapaId == entity.Id && a.TenantId == tenantId && !a.IsDeleted)
                    .ToListAsync(ct);

                if (actions.Any(a => !QmsCapaActionStatuses.IsFinished(a.Status)))
                {
                    throw new BizException("关闭 CAPA 前所有措施项均须完成或验证（Done / Verified）", 422, 422);
                }

                entity.VerifiedBy ??= userId;
                entity.VerifiedAt ??= now;
                entity.ClosedBy = userId;
                entity.ClosedAt = now;
            }
            else if (targetStatus == QmsCapaStatuses.Verifying && !string.IsNullOrWhiteSpace(entity.VerificationResult))
            {
                entity.VerifiedBy = userId;
                entity.VerifiedAt = now;
            }

            entity.Status = targetStatus;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity).ExecuteCommandAsync(ct);

            if (targetStatus == QmsCapaStatuses.Closed)
            {
                await taskService.AutoCloseBySourceAsync("qm_capa", entity.Id, $"CAPA {entity.CapaNo} 已闭环关闭", ct);
                await taskService.AutoCloseBySourceAsync("qm_capa_overdue", entity.Id, $"CAPA {entity.CapaNo} 已闭环关闭", ct);
            }
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<CapaActionDto> AddActionAsync(long capaId, CreateCapaActionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        QmCapaAction action = default!;
        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_capa", [capaId], ct);
            var capa = await RequireCapaAsync(capaId, tenantId, ct);

            if (capa.Status == QmsCapaStatuses.Closed)
                throw new BizException($"CAPA「{capa.CapaNo}」已关闭，不可新增措施", 422, 422);

            action = await InsertActionInternalAsync(capa, request, tenantId, userId, now, ct);
        }, ct);

        return (await MapActionDtosAsync([action], ct))[0];
    }

    public Task<CapaActionDto> CompleteActionAsync(long capaId, long actionId, CompleteCapaActionRequest? request = null, CancellationToken ct = default)
        => FinishActionAsync(capaId, actionId, QmsCapaActionStatuses.Done, request, ct);

    public Task<CapaActionDto> VerifyActionAsync(long capaId, long actionId, CompleteCapaActionRequest? request = null, CancellationToken ct = default)
        => FinishActionAsync(capaId, actionId, QmsCapaActionStatuses.Verified, request, ct);

    private async Task<CapaActionDto> FinishActionAsync(
        long capaId,
        long actionId,
        string targetActionStatus,
        CompleteCapaActionRequest? request,
        CancellationToken ct)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        QmCapaAction action = default!;
        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_capa_action", [actionId], ct);
            var capa = await RequireCapaAsync(capaId, tenantId, ct);
            if (capa.Status == QmsCapaStatuses.Closed)
                throw new BizException($"CAPA「{capa.CapaNo}」已关闭，不可变更措施状态", 422, 422);

            action = await db.Queryable<QmCapaAction>()
                .Where(a => a.Id == actionId && a.CapaId == capaId && a.TenantId == tenantId && !a.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"CAPA 措施 {actionId} 不存在", 404, 404);

            action.Status = targetActionStatus;
            action.CompletedAt ??= now;
            if (request?.EvidenceAttachments is not null)
            {
                action.EvidenceAttachmentsJson = SerializeAttachments(request.EvidenceAttachments);
            }
            action.UpdatedBy = userId;
            action.UpdatedAt = now;

            await db.Updateable(action).ExecuteCommandAsync(ct);

            await taskService.AutoCloseBySourceAsync(
                "qm_capa_action",
                action.Id,
                request?.Note ?? $"CAPA 措施已标记为 {targetActionStatus}",
                ct);
            await taskService.AutoCloseBySourceAsync(
                "qm_capa_action_overdue",
                action.Id,
                request?.Note ?? $"CAPA 措施已标记为 {targetActionStatus}",
                ct);
        }, ct);

        return (await MapActionDtosAsync([action], ct))[0];
    }

    public async Task<CapaOverdueScanResult> ScanOverdueAsync(ScanCapaOverdueRequest? request = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var operatorId = currentUser.UserId ?? 0;
        var now = request?.UtcNow ?? _timeProvider.GetUtcNow().UtcDateTime;

        var escalatedCapaIds = new List<long>();
        var escalatedActionIds = new List<long>();
        var createdWarningTaskCount = 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var defaultAdminId = await ResolveFallbackAdminUserIdAsync(tenantId, ct);

            var overdueCapas = await db.Queryable<QmCapa>()
                .Where(c => c.TenantId == tenantId
                         && !c.IsDeleted
                         && c.Status != QmsCapaStatuses.Closed
                         && c.DueDate != null
                         && c.DueDate < now)
                .OrderBy(c => c.Id)
                .ToListAsync(ct);

            foreach (var capa in overdueCapas)
            {
                var changed = false;
                if (!capa.Escalated)
                {
                    capa.Escalated = true;
                    capa.UpdatedBy = operatorId > 0 ? operatorId : capa.UpdatedBy;
                    capa.UpdatedAt = now;
                    await db.Updateable(capa)
                        .UpdateColumns(x => new { x.Escalated, x.UpdatedBy, x.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                    escalatedCapaIds.Add(capa.Id);
                    changed = true;
                }

                if (capa.TaskId is > 0)
                {
                    await EscalateExistingTaskAsync(capa.TaskId.Value, $"CAPA {capa.CapaNo} 已超期（截止 {capa.DueDate:yyyy-MM-dd HH:mm}），系统自动升级", operatorId, now, ct);
                }

                var hasWarningTask = await db.Queryable<SysTask>()
                    .AnyAsync(t => t.TenantId == tenantId
                                && !t.IsDeleted
                                && t.SourceType == "qm_capa_overdue"
                                && t.SourceId == capa.Id
                                && t.Status != TaskStatuses.Closed
                                && t.Status != TaskStatuses.Cancelled, ct);

                if (!hasWarningTask)
                {
                    var assigneeId = capa.OwnerUserId is > 0 ? capa.OwnerUserId.Value : defaultAdminId;
                    if (assigneeId > 0)
                    {
                        await taskService.CreateAsync(new TaskCreateRequest
                        {
                            Type = "QMS_CAPA_OVERDUE",
                            Title = $"[CAPA超期预警] {capa.CapaNo} - {capa.Title}",
                            Content = $"CAPA {capa.CapaNo} 已超过截止时间 {capa.DueDate:yyyy-MM-dd HH:mm}，当前状态 {capa.Status}，请立即升级处理。",
                            LinkPage = "/qms/nc-capa",
                            LinkId = capa.Id,
                            AssigneeType = TaskAssigneeTypes.User,
                            AssigneeId = assigneeId,
                            DueAt = now.AddHours(24),
                            SourceType = "qm_capa_overdue",
                            SourceId = capa.Id,
                            ReporterId = operatorId > 0 ? operatorId : assigneeId
                        }, ct);
                        createdWarningTaskCount++;
                    }
                }

                if (!changed && !escalatedCapaIds.Contains(capa.Id))
                {
                    // already escalated previously
                }
            }

            var overdueActions = await db.Queryable<QmCapaAction, QmCapa>((a, c) => a.CapaId == c.Id)
                .Where((a, c) => a.TenantId == tenantId
                              && !a.IsDeleted
                              && !c.IsDeleted
                              && c.Status != QmsCapaStatuses.Closed
                              && a.Status == QmsCapaActionStatuses.Pending
                              && a.DueDate != null
                              && a.DueDate < now)
                .Select((a, c) => new { Action = a, Capa = c })
                .ToListAsync(ct);

            foreach (var pair in overdueActions)
            {
                var action = pair.Action;
                var capa = pair.Capa;

                if (!capa.Escalated)
                {
                    capa.Escalated = true;
                    capa.UpdatedBy = operatorId > 0 ? operatorId : capa.UpdatedBy;
                    capa.UpdatedAt = now;
                    await db.Updateable(capa)
                        .UpdateColumns(x => new { x.Escalated, x.UpdatedBy, x.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                    if (!escalatedCapaIds.Contains(capa.Id))
                    {
                        escalatedCapaIds.Add(capa.Id);
                    }
                }

                if (action.TaskId is > 0)
                {
                    await EscalateExistingTaskAsync(action.TaskId.Value, $"CAPA {capa.CapaNo} 措施项超期，自动升级预警", operatorId, now, ct);
                }

                var hasActionWarning = await db.Queryable<SysTask>()
                    .AnyAsync(t => t.TenantId == tenantId
                                && !t.IsDeleted
                                && t.SourceType == "qm_capa_action_overdue"
                                && t.SourceId == action.Id
                                && t.Status != TaskStatuses.Closed
                                && t.Status != TaskStatuses.Cancelled, ct);

                if (!hasActionWarning)
                {
                    var assigneeId = action.AssigneeUserId is > 0
                        ? action.AssigneeUserId.Value
                        : (capa.OwnerUserId is > 0 ? capa.OwnerUserId.Value : defaultAdminId);

                    if (assigneeId > 0)
                    {
                        await taskService.CreateAsync(new TaskCreateRequest
                        {
                            Type = "QMS_CAPA_ACTION_OVERDUE",
                            Title = $"[CAPA措施超期] {capa.CapaNo} - {action.ActionType}",
                            Content = $"CAPA {capa.CapaNo} 措施项「{action.Description}」已超期（截止 {action.DueDate:yyyy-MM-dd HH:mm}），请尽快闭环。",
                            LinkPage = "/qms/nc-capa",
                            LinkId = capa.Id,
                            AssigneeType = TaskAssigneeTypes.User,
                            AssigneeId = assigneeId,
                            DueAt = now.AddHours(12),
                            SourceType = "qm_capa_action_overdue",
                            SourceId = action.Id,
                            ReporterId = operatorId > 0 ? operatorId : assigneeId
                        }, ct);
                        createdWarningTaskCount++;
                    }
                }

                escalatedActionIds.Add(action.Id);
            }
        }, ct);

        return new CapaOverdueScanResult
        {
            ScannedAt = now,
            EscalatedCapaCount = escalatedCapaIds.Count,
            EscalatedActionCount = escalatedActionIds.Count,
            CreatedWarningTaskCount = createdWarningTaskCount,
            EscalatedCapaIds = escalatedCapaIds,
            EscalatedActionIds = escalatedActionIds
        };
    }

    private async Task<QmCapaAction> InsertActionInternalAsync(
        QmCapa capa,
        CreateCapaActionRequest request,
        long tenantId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Description))
            throw new BizException("CAPA 措施描述不能为空", 422, 422);

        var actionType = QmsCapaActionTypes.Normalize(request.ActionType);
        if (!QmsCapaActionTypes.IsValid(actionType))
            throw new BizException($"无效的措施类型 '{request.ActionType}'，仅支持 containment / corrective / preventive", 422, 422);

        var assigneeId = request.AssigneeUserId is > 0 ? request.AssigneeUserId : capa.OwnerUserId;

        var action = new QmCapaAction
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            CapaId = capa.Id,
            ActionType = actionType,
            Description = request.Description.Trim(),
            AssigneeUserId = assigneeId,
            DueDate = request.DueDate ?? capa.DueDate,
            Status = QmsCapaActionStatuses.Pending,
            EvidenceAttachmentsJson = SerializeAttachments(request.EvidenceAttachments)
        };

        await db.Insertable(action).ExecuteCommandAsync(ct);

        if (assigneeId is > 0)
        {
            var task = await taskService.CreateAsync(new TaskCreateRequest
            {
                Type = "QMS_CAPA_ACTION",
                Title = $"[CAPA措施] {capa.CapaNo} ({actionType})",
                Content = action.Description,
                LinkPage = "/qms/nc-capa",
                LinkId = capa.Id,
                AssigneeType = TaskAssigneeTypes.User,
                AssigneeId = assigneeId.Value,
                DueAt = action.DueDate,
                SourceType = "qm_capa_action",
                SourceId = action.Id,
                ReporterId = userId,
                RequireReporterConfirm = false
            }, ct);

            action.TaskId = task.Id;
            await db.Updateable(action)
                .UpdateColumns(x => new { x.TaskId })
                .ExecuteCommandAsync(ct);
        }

        return action;
    }

    private async Task EscalateExistingTaskAsync(long taskId, string note, long operatorId, DateTime now, CancellationToken ct)
    {
        var task = await db.Queryable<SysTask>()
            .Where(t => t.Id == taskId && !t.IsDeleted)
            .FirstAsync(ct);

        if (task is null || task.Status is TaskStatuses.Closed or TaskStatuses.Cancelled)
            return;

        task.EscalationLevel += 1;
        task.LastRemindedAt = now;
        task.UpdatedAt = now;

        await db.Updateable(task)
            .UpdateColumns(t => new { t.EscalationLevel, t.LastRemindedAt, t.UpdatedAt })
            .ExecuteCommandAsync(ct);

        await db.Insertable(new SysTaskLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = task.TenantId,
            TaskId = task.Id,
            Action = TaskLogActions.Escalate,
            Note = note,
            OperatorId = operatorId > 0 ? operatorId : null,
            At = now
        }).ExecuteCommandAsync(ct);
    }

    private async Task<long> ResolveFallbackAdminUserIdAsync(long tenantId, CancellationToken ct)
    {
        using (db.WithoutDataScopeFilter())
        {
            return await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
                .OrderByDescending(u => u.IsTenantAdmin)
                .OrderBy(u => u.Id)
                .Select(u => u.Id)
                .FirstAsync(ct);
        }
    }

    private async Task<QmCapa> RequireCapaAsync(long id, long tenantId, CancellationToken ct)
        => await db.Queryable<QmCapa>()
               .Where(c => c.Id == id && c.TenantId == tenantId && !c.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException($"CAPA 单 {id} 不存在", 404, 404);

    private async Task<List<CapaDto>> MapDtosAsync(List<QmCapa> rows, long tenantId, CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var capaIds = rows.Select(c => c.Id).ToList();
        var ncIds = rows.Where(c => c.NcId is > 0).Select(c => c.NcId!.Value).Distinct().ToList();
        var userIds = rows.Where(c => c.OwnerUserId is > 0).Select(c => c.OwnerUserId!.Value).ToHashSet();

        var actions = await db.Queryable<QmCapaAction>()
            .Where(a => capaIds.Contains(a.CapaId) && a.TenantId == tenantId && !a.IsDeleted)
            .OrderBy(a => a.Id)
            .ToListAsync(ct);

        foreach (var act in actions)
        {
            if (act.AssigneeUserId is > 0) userIds.Add(act.AssigneeUserId.Value);
        }

        var ncMap = ncIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<QmNonconformance>().Where(n => ncIds.Contains(n.Id) && n.TenantId == tenantId && !n.IsDeleted).ToListAsync(ct))
                .ToDictionary(n => n.Id, n => n.NcNo);

        Dictionary<long, string> userMap;
        using (db.WithoutDataScopeFilter())
        {
            userMap = userIds.Count == 0
                ? new Dictionary<long, string>()
                : (await db.Queryable<SysUser>().Where(u => userIds.Contains(u.Id) && !u.IsDeleted).ToListAsync(ct))
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }

        var actionsByCapa = actions
            .GroupBy(a => a.CapaId)
            .ToDictionary(g => g.Key, g => g.Select(a => MapActionDto(a, userMap)).ToList());

        return rows.Select(c => new CapaDto
        {
            Id = c.Id,
            CapaNo = c.CapaNo,
            NcId = c.NcId,
            NcNo = c.NcId is > 0 && ncMap.TryGetValue(c.NcId.Value, out var ncNo) ? ncNo : null,
            Title = c.Title,
            ProblemDesc = c.ProblemDesc,
            ContainmentAction = c.ContainmentAction,
            RootCause = c.RootCause,
            CorrectivePlan = c.CorrectivePlan,
            PreventivePlan = c.PreventivePlan,
            VerificationResult = c.VerificationResult,
            Attachments = DeserializeAttachments(c.AttachmentsJson),
            Status = c.Status,
            OwnerUserId = c.OwnerUserId,
            OwnerUserName = c.OwnerUserId is > 0 && userMap.TryGetValue(c.OwnerUserId.Value, out var un) ? un : null,
            DueDate = c.DueDate,
            Escalated = c.Escalated,
            TaskId = c.TaskId,
            VerifiedBy = c.VerifiedBy,
            VerifiedAt = c.VerifiedAt,
            ClosedBy = c.ClosedBy,
            ClosedAt = c.ClosedAt,
            CreatedAt = c.CreatedAt,
            UpdatedAt = c.UpdatedAt,
            Actions = actionsByCapa.TryGetValue(c.Id, out var list) ? list : []
        }).ToList();
    }

    private async Task<List<CapaActionDto>> MapActionDtosAsync(List<QmCapaAction> actions, CancellationToken ct)
    {
        var userIds = actions.Where(a => a.AssigneeUserId is > 0).Select(a => a.AssigneeUserId!.Value).Distinct().ToList();
        Dictionary<long, string> userMap;
        using (db.WithoutDataScopeFilter())
        {
            userMap = userIds.Count == 0
                ? new Dictionary<long, string>()
                : (await db.Queryable<SysUser>().Where(u => userIds.Contains(u.Id) && !u.IsDeleted).ToListAsync(ct))
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }
        return actions.Select(a => MapActionDto(a, userMap)).ToList();
    }

    private static CapaActionDto MapActionDto(QmCapaAction a, IReadOnlyDictionary<long, string> userMap)
        => new()
        {
            Id = a.Id,
            CapaId = a.CapaId,
            ActionType = a.ActionType,
            Description = a.Description,
            AssigneeUserId = a.AssigneeUserId,
            AssigneeUserName = a.AssigneeUserId is > 0 && userMap.TryGetValue(a.AssigneeUserId.Value, out var name) ? name : null,
            DueDate = a.DueDate,
            Status = a.Status,
            EvidenceAttachments = DeserializeAttachments(a.EvidenceAttachmentsJson),
            TaskId = a.TaskId,
            CompletedAt = a.CompletedAt,
            CreatedAt = a.CreatedAt
        };

    private static string SerializeAttachments(List<QmsAttachmentItem>? items)
        => items is { Count: > 0 } ? JsonSerializer.Serialize(items, JsonOptions) : "[]";

    private static List<QmsAttachmentItem> DeserializeAttachments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<QmsAttachmentItem>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
