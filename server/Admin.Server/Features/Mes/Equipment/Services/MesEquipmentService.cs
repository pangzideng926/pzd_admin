using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Equipment.Services;

/// <summary>
/// S9 B9-01（设备台账/状态/工作中心绑定/停机记录）与 B9-02（点检保养计划与任务闭环）服务实现。
/// </summary>
public sealed class MesEquipmentService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    ISerialNumberGenerator serialNumberGenerator,
    ITaskService taskService,
    TimeProvider? timeProvider = null) : IMesEquipmentService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    // ==================== B9-01 设备台账 ====================

    public async Task<PagedResult<MesEquipmentDto>> GetEquipmentsAsync(EquipmentQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesEquipment>()
            .Where(e => e.TenantId == tenantId && !e.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(e => e.EquipmentCode.Contains(kw)
                             || e.EquipmentName.Contains(kw)
                             || (e.Model != null && e.Model.Contains(kw))
                             || (e.SerialNo != null && e.SerialNo.Contains(kw)));
        }

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            var cat = query.Category.Trim();
            q = q.Where(e => e.Category == cat);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!MesEquipmentStatuses.IsValid(query.Status))
            {
                throw new BizException($"无效的设备状态 '{query.Status}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
            var status = MesEquipmentStatuses.Normalize(query.Status);
            q = q.Where(e => e.Status == status);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(e => e.WorkCenterId == wcId);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(e => e.EquipmentCode)
            .OrderByDescending(e => e.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapEquipmentDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesEquipmentDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<IReadOnlyList<EquipmentOptionDto>> GetEquipmentOptionsAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var rows = await db.Queryable<MesEquipment>()
            .Where(e => e.TenantId == tenantId && !e.IsDeleted && e.Status != MesEquipmentStatuses.Retired)
            .OrderBy(e => e.EquipmentCode)
            .ToListAsync(ct);

        var wcIds = rows.Where(r => r.WorkCenterId is > 0).Select(r => r.WorkCenterId!.Value).Distinct().ToList();
        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        return rows.Select(e =>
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
        }).ToList();
    }

    public async Task<MesEquipmentDto> GetEquipmentByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireEquipmentAsync(tenantId, id, ct);
        var mapped = await MapEquipmentDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<MesEquipmentDto> CreateEquipmentAsync(SaveEquipmentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var (code, name, status, wcId) = await ValidateEquipmentRequestAsync(tenantId, null, request, ct);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var entity = new MesEquipment
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            OrgId = currentUser.OrgId ?? 0,
            EquipmentCode = code,
            EquipmentName = name,
            Category = NormalizeOptional(request.Category),
            Model = NormalizeOptional(request.Model),
            SerialNo = NormalizeOptional(request.SerialNo),
            WorkCenterId = wcId,
            Status = status,
            PurchaseDate = request.PurchaseDate?.Date,
            WarrantyUntil = request.WarrantyUntil?.Date,
            Remark = NormalizeOptional(request.Remark),
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (wcId.HasValue)
            {
                await SyncWorkCenterBindingInLockAsync(tenantId, entity.Id, wcId.Value, userId, now, ct);
            }

            if (MesEquipmentStatuses.IsDowntimeStatus(entity.Status))
            {
                await OpenDowntimeLogInLockAsync(
                    tenantId,
                    entity,
                    reasonCode: entity.Status == MesEquipmentStatuses.Maintenance ? MesDowntimeReasonCodes.Maintenance : MesDowntimeReasonCodes.Breakdown,
                    reasonName: null,
                    startAt: now,
                    andonCallId: null,
                    operatorId: userId > 0 ? userId : null,
                    remark: entity.Remark,
                    now: now,
                    ct: ct);
            }
        }, ct);

        return await GetEquipmentByIdAsync(entity.Id, ct);
    }

    public async Task<MesEquipmentDto> UpdateEquipmentAsync(long id, SaveEquipmentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireEquipmentAsync(tenantId, id, ct);
        var (code, name, nextStatus, nextWcId) = await ValidateEquipmentRequestAsync(tenantId, id, request, ct);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var previousWcId = entity.WorkCenterId;
        var previousStatus = entity.Status;

        entity.EquipmentCode = code;
        entity.EquipmentName = name;
        entity.Category = NormalizeOptional(request.Category);
        entity.Model = NormalizeOptional(request.Model);
        entity.SerialNo = NormalizeOptional(request.SerialNo);
        entity.WorkCenterId = nextWcId;
        entity.Status = nextStatus;
        entity.PurchaseDate = request.PurchaseDate?.Date;
        entity.WarrantyUntil = request.WarrantyUntil?.Date;
        entity.Remark = NormalizeOptional(request.Remark);
        entity.UpdatedBy = userId;
        entity.UpdatedAt = now;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await db.Updateable(entity)
                .UpdateColumns(e => new
                {
                    e.EquipmentCode,
                    e.EquipmentName,
                    e.Category,
                    e.Model,
                    e.SerialNo,
                    e.WorkCenterId,
                    e.Status,
                    e.PurchaseDate,
                    e.WarrantyUntil,
                    e.Remark,
                    e.UpdatedBy,
                    e.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            if (previousWcId != nextWcId)
            {
                await ClearOldWorkCenterBindingInLockAsync(tenantId, entity.Id, nextWcId, userId, now, ct);
                if (nextWcId.HasValue)
                {
                    await SyncWorkCenterBindingInLockAsync(tenantId, entity.Id, nextWcId.Value, userId, now, ct);
                }
            }

            if (!string.Equals(previousStatus, nextStatus, StringComparison.OrdinalIgnoreCase))
            {
                await HandleStatusTransitionDowntimeInLockAsync(
                    tenantId,
                    entity,
                    nextStatus,
                    reasonCode: null,
                    reasonName: null,
                    startAt: now,
                    endAt: now,
                    operatorId: userId > 0 ? userId : null,
                    remark: null,
                    now: now,
                    ct: ct);
            }
        }, ct);

        return await GetEquipmentByIdAsync(entity.Id, ct);
    }

    public async Task DeleteEquipmentAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireEquipmentAsync(tenantId, id, ct);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await CloseOpenDowntimeLogsInLockAsync(tenantId, entity.Id, now, userId, now, ct);
            await ClearOldWorkCenterBindingInLockAsync(tenantId, entity.Id, keepWorkCenterId: null, userId, now, ct);
            await db.SoftDeleteByIdAsync<MesEquipment>(entity.Id, currentUser.UserId);
        }, ct);
    }

    public async Task<MesEquipmentDto> BindWorkCenterAsync(long id, long? workCenterId, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireEquipmentAsync(tenantId, id, ct);
        long? normalizedWcId = workCenterId is > 0 ? workCenterId.Value : null;
        if (normalizedWcId.HasValue)
        {
            await RequireWorkCenterAsync(tenantId, normalizedWcId.Value, ct);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            entity.WorkCenterId = normalizedWcId;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;
            await db.Updateable(entity)
                .UpdateColumns(e => new { e.WorkCenterId, e.UpdatedBy, e.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await ClearOldWorkCenterBindingInLockAsync(tenantId, entity.Id, normalizedWcId, userId, now, ct);
            if (normalizedWcId.HasValue)
            {
                await SyncWorkCenterBindingInLockAsync(tenantId, entity.Id, normalizedWcId.Value, userId, now, ct);
            }
        }, ct);

        return await GetEquipmentByIdAsync(entity.Id, ct);
    }

    public async Task<MesEquipmentDto> ChangeStatusAsync(long id, ChangeEquipmentStatusRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (!MesEquipmentStatuses.IsValid(request.Status))
        {
            throw new BizException("设备状态只能为 Running、Idle、Maintenance、Down 或 Retired", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var nextStatus = MesEquipmentStatuses.Normalize(request.Status);
        var entity = await RequireEquipmentAsync(tenantId, id, ct);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            entity.Status = nextStatus;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;
            await db.Updateable(entity)
                .UpdateColumns(e => new { e.Status, e.UpdatedBy, e.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await HandleStatusTransitionDowntimeInLockAsync(
                tenantId,
                entity,
                nextStatus,
                reasonCode: request.ReasonCode,
                reasonName: request.ReasonName,
                startAt: request.StartAt ?? now,
                endAt: request.EndAt ?? now,
                operatorId: userId > 0 ? userId : null,
                remark: NormalizeOptional(request.Remark),
                now: now,
                ct: ct);
        }, ct);

        return await GetEquipmentByIdAsync(entity.Id, ct);
    }

    // ==================== 停机日志 ====================

    public async Task<PagedResult<MesDowntimeLogDto>> GetDowntimeLogsAsync(DowntimeLogQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesDowntimeLog>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted);

        if (query.EquipmentId is > 0)
        {
            var eqId = query.EquipmentId.Value;
            q = q.Where(l => l.EquipmentId == eqId);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(l => l.WorkCenterId == wcId);
        }

        if (!string.IsNullOrWhiteSpace(query.ReasonCode))
        {
            var rc = MesDowntimeReasonCodes.Normalize(query.ReasonCode);
            q = q.Where(l => l.ReasonCode == rc);
        }

        if (query.StartDate.HasValue)
        {
            var start = query.StartDate.Value.Date;
            q = q.Where(l => l.StartAt >= start || l.EndAt == null || l.EndAt >= start);
        }

        if (query.EndDate.HasValue)
        {
            var endExclusive = query.EndDate.Value.Date.AddDays(1);
            q = q.Where(l => l.StartAt < endExclusive);
        }

        if (query.OnlyOpen)
        {
            q = q.Where(l => l.EndAt == null);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(l => l.StartAt)
            .OrderByDescending(l => l.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapDowntimeDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesDowntimeLogDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<MesDowntimeLogDto> CreateDowntimeLogAsync(CreateDowntimeLogRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var equip = await RequireEquipmentAsync(tenantId, request.EquipmentId, ct);
        if (request.EndAt.HasValue && request.EndAt.Value < request.StartAt)
        {
            throw new BizException("停机结束时间不能早于开始时间", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var reasonCode = MesDowntimeReasonCodes.Normalize(request.ReasonCode);
        var reasonName = string.IsNullOrWhiteSpace(request.ReasonName)
            ? MesDowntimeReasonCodes.GetDefaultName(reasonCode)
            : request.ReasonName.Trim();
        var duration = request.EndAt.HasValue
            ? ComputeDurationMinutes(request.StartAt, request.EndAt.Value)
            : 0m;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var entity = new MesDowntimeLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            EquipmentId = equip.Id,
            WorkCenterId = equip.WorkCenterId,
            ReasonCode = reasonCode,
            ReasonName = reasonName,
            StartAt = request.StartAt,
            EndAt = request.EndAt,
            DurationMinutes = duration,
            OperatorId = userId > 0 ? userId : null,
            Remark = NormalizeOptional(request.Remark),
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        var mapped = await MapDowntimeDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    // ==================== B9-02 点检/保养计划与任务 ====================

    public async Task<PagedResult<MesMaintenancePlanDto>> GetMaintenancePlansAsync(MaintenancePlanQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesMaintenancePlan>()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(p => p.PlanCode.Contains(kw) || p.PlanName.Contains(kw));
        }

        if (query.EquipmentId is > 0)
        {
            var eqId = query.EquipmentId.Value;
            q = q.Where(p => p.EquipmentId == eqId);
        }

        if (!string.IsNullOrWhiteSpace(query.PlanType))
        {
            var pt = MesMaintenancePlanTypes.Normalize(query.PlanType);
            q = q.Where(p => p.PlanType == pt);
        }

        if (query.Enabled.HasValue)
        {
            var enabled = query.Enabled.Value;
            q = q.Where(p => p.Enabled == enabled);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(p => p.NextDueDate)
            .OrderByDescending(p => p.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapPlanDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesMaintenancePlanDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<MesMaintenancePlanDto> GetMaintenancePlanByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequirePlanAsync(tenantId, id, ct);
        var mapped = await MapPlanDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<MesMaintenancePlanDto> CreateMaintenancePlanAsync(SaveMaintenancePlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var (planCode, planName, planType, cycleDays, nextDueDate, assigneeId) =
            await ValidateMaintenancePlanRequestAsync(tenantId, null, request, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var entity = new MesMaintenancePlan
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PlanCode = planCode,
            PlanName = planName,
            EquipmentId = request.EquipmentId,
            PlanType = planType,
            CycleDays = cycleDays,
            ChecklistJson = NormalizeOptional(request.ChecklistJson),
            NextDueDate = nextDueDate,
            AssigneeUserId = assigneeId,
            Enabled = request.Enabled,
            Remark = NormalizeOptional(request.Remark),
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return await GetMaintenancePlanByIdAsync(entity.Id, ct);
    }

    public async Task<MesMaintenancePlanDto> UpdateMaintenancePlanAsync(long id, SaveMaintenancePlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequirePlanAsync(tenantId, id, ct);
        var (planCode, planName, planType, cycleDays, nextDueDate, assigneeId) =
            await ValidateMaintenancePlanRequestAsync(tenantId, id, request, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        entity.PlanCode = planCode;
        entity.PlanName = planName;
        entity.EquipmentId = request.EquipmentId;
        entity.PlanType = planType;
        entity.CycleDays = cycleDays;
        entity.ChecklistJson = NormalizeOptional(request.ChecklistJson);
        entity.NextDueDate = nextDueDate;
        entity.AssigneeUserId = assigneeId;
        entity.Enabled = request.Enabled;
        entity.Remark = NormalizeOptional(request.Remark);
        entity.UpdatedBy = userId;
        entity.UpdatedAt = now;

        await db.Updateable(entity)
            .UpdateColumns(p => new
            {
                p.PlanCode,
                p.PlanName,
                p.EquipmentId,
                p.PlanType,
                p.CycleDays,
                p.ChecklistJson,
                p.NextDueDate,
                p.AssigneeUserId,
                p.Enabled,
                p.Remark,
                p.UpdatedBy,
                p.UpdatedAt
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetMaintenancePlanByIdAsync(entity.Id, ct);
    }

    public async Task DeleteMaintenancePlanAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequirePlanAsync(tenantId, id, ct);
        await db.SoftDeleteByIdAsync<MesMaintenancePlan>(entity.Id, currentUser.UserId);
    }

    public async Task<GenerateDueMaintenanceResultDto> GenerateDueMaintenanceAsync(
        GenerateDueMaintenanceRequest? request = null,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var asOfDate = (request?.AsOfDate ?? _timeProvider.GetUtcNow().UtcDateTime).Date;
        var cutoffExclusive = asOfDate.AddDays(1);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var createdRecords = new List<MesMaintenanceRecord>();
        var skippedCount = 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var duePlans = await db.Queryable<MesMaintenancePlan>()
                .Where(p => p.TenantId == tenantId
                            && !p.IsDeleted
                            && p.Enabled
                            && p.NextDueDate < cutoffExclusive)
                .OrderBy(p => p.NextDueDate)
                .ToListAsync(ct);

            if (duePlans.Count == 0)
                return;

            var planIds = duePlans.Select(p => p.Id).ToList();
            var existingPendingPlanIds = (await db.Queryable<MesMaintenanceRecord>()
                    .Where(r => r.TenantId == tenantId
                                && !r.IsDeleted
                                && planIds.Contains(r.PlanId)
                                && r.Status == MesMaintenanceRecordStatuses.Pending)
                    .Select(r => r.PlanId)
                    .ToListAsync(ct))
                .ToHashSet();

            var equipIds = duePlans.Select(p => p.EquipmentId).Distinct().ToList();
            var equipMap = (await db.Queryable<MesEquipment>()
                    .Where(e => e.TenantId == tenantId && !e.IsDeleted && equipIds.Contains(e.Id))
                    .ToListAsync(ct))
                .ToDictionary(e => e.Id);

            var fallbackAssigneeId = await ResolveDefaultAssigneeUserIdAsync(tenantId, ct);

            foreach (var plan in duePlans)
            {
                if (existingPendingPlanIds.Contains(plan.Id))
                {
                    skippedCount++;
                    continue;
                }

                if (!equipMap.TryGetValue(plan.EquipmentId, out var equip))
                {
                    skippedCount++;
                    continue;
                }

                var dueDateOnly = plan.NextDueDate.Date;
                var duplicateSameDue = await db.Queryable<MesMaintenanceRecord>()
                    .AnyAsync(r => r.TenantId == tenantId
                                   && !r.IsDeleted
                                   && r.PlanId == plan.Id
                                   && r.DueDate == dueDateOnly, ct);
                if (duplicateSameDue)
                {
                    skippedCount++;
                    continue;
                }

                var recordId = SnowFlakeSingle.Instance.NextId();
                var assigneeId = plan.AssigneeUserId is > 0 ? plan.AssigneeUserId.Value : fallbackAssigneeId;
                var typeLabel = plan.PlanType == MesMaintenancePlanTypes.Maintain ? "保养" : "点检";

                long? taskId = null;
                if (assigneeId > 0)
                {
                    var task = await taskService.CreateAsync(new TaskCreateRequest
                    {
                        Type = plan.PlanType == MesMaintenancePlanTypes.Maintain
                            ? "mes_equipment_maintain"
                            : "mes_equipment_inspect",
                        Title = $"[{typeLabel}] {equip.EquipmentCode} {equip.EquipmentName} - {plan.PlanName}",
                        Content = $"计划编号：{plan.PlanCode} | 到期日：{dueDateOnly:yyyy-MM-dd} | 周期：{plan.CycleDays} 天",
                        LinkPage = "mes/equipment",
                        LinkId = equip.Id,
                        AssigneeType = TaskAssigneeTypes.User,
                        AssigneeId = assigneeId,
                        DueAt = dueDateOnly.AddDays(1).AddSeconds(-1),
                        SourceType = "mes_maintenance_record",
                        SourceId = recordId,
                        ReporterId = userId > 0 ? userId : assigneeId,
                        RequireReporterConfirm = false
                    }, ct);
                    taskId = task.Id;
                }

                var record = new MesMaintenanceRecord
                {
                    Id = recordId,
                    TenantId = tenantId,
                    PlanId = plan.Id,
                    EquipmentId = equip.Id,
                    PlanType = plan.PlanType,
                    TaskId = taskId,
                    DueDate = dueDateOnly,
                    Status = MesMaintenanceRecordStatuses.Pending,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                };

                await db.Insertable(record).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                createdRecords.Add(record);
                existingPendingPlanIds.Add(plan.Id);
            }
        }, ct);

        var mapped = await MapRecordDtosAsync(tenantId, createdRecords, ct);
        return new GenerateDueMaintenanceResultDto
        {
            AsOfDate = asOfDate,
            GeneratedCount = mapped.Count,
            SkippedCount = skippedCount,
            Records = mapped
        };
    }

    public async Task<PagedResult<MesMaintenanceRecordDto>> GetMaintenanceRecordsAsync(
        MaintenanceRecordQuery query,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesMaintenanceRecord>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted);

        if (query.PlanId is > 0)
        {
            var pid = query.PlanId.Value;
            q = q.Where(r => r.PlanId == pid);
        }

        if (query.EquipmentId is > 0)
        {
            var eqId = query.EquipmentId.Value;
            q = q.Where(r => r.EquipmentId == eqId);
        }

        if (!string.IsNullOrWhiteSpace(query.PlanType))
        {
            var pt = MesMaintenancePlanTypes.Normalize(query.PlanType);
            q = q.Where(r => r.PlanType == pt);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var st = query.Status.Trim();
            q = q.Where(r => r.Status == st);
        }

        if (!string.IsNullOrWhiteSpace(query.Result))
        {
            var res = MesMaintenanceResults.Normalize(query.Result);
            q = q.Where(r => r.Result == res);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(r => r.Status)
            .OrderByDescending(r => r.DueDate)
            .OrderByDescending(r => r.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapRecordDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesMaintenanceRecordDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<MesMaintenanceRecordDto> CompleteMaintenanceRecordAsync(
        long id,
        CompleteMaintenanceRecordRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (!MesMaintenanceResults.IsValid(request.Result))
        {
            throw new BizException("点检/保养结论只能为 normal 或 abnormal", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var result = MesMaintenanceResults.Normalize(request.Result);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        MesMaintenanceRecord? record = null;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            record = await db.Queryable<MesMaintenanceRecord>()
                .Where(r => r.Id == id && r.TenantId == tenantId && !r.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("点检/保养任务记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (string.Equals(record.Status, MesMaintenanceRecordStatuses.Completed, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("该点检/保养任务已完成，请勿重复执行", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            record.Status = MesMaintenanceRecordStatuses.Completed;
            record.Result = result;
            record.ChecklistResultJson = NormalizeOptional(request.ChecklistResultJson);
            record.ExecutedBy = userId > 0 ? userId : null;
            record.ExecutedAt = now;
            record.Remark = NormalizeOptional(request.Remark);
            record.UpdatedBy = userId;
            record.UpdatedAt = now;

            await db.Updateable(record)
                .UpdateColumns(r => new
                {
                    r.Status,
                    r.Result,
                    r.ChecklistResultJson,
                    r.ExecutedBy,
                    r.ExecutedAt,
                    r.Remark,
                    r.UpdatedBy,
                    r.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            var plan = await db.Queryable<MesMaintenancePlan>()
                .Where(p => p.Id == record.PlanId && p.TenantId == tenantId && !p.IsDeleted)
                .FirstAsync(ct);
            if (plan is not null)
            {
                plan.LastExecutedAt = now;
                plan.NextDueDate = now.Date.AddDays(Math.Max(1, plan.CycleDays));
                plan.UpdatedBy = userId;
                plan.UpdatedAt = now;

                await db.Updateable(plan)
                    .UpdateColumns(p => new { p.LastExecutedAt, p.NextDueDate, p.UpdatedBy, p.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            await taskService.AutoCloseBySourceAsync(
                "mes_maintenance_record",
                record.Id,
                $"点检/保养任务已执行完成，结果：{result}",
                ct);

            if (record.TaskId is > 0)
            {
                var task = await db.Queryable<SysTask>()
                    .Where(t => t.Id == record.TaskId.Value && t.TenantId == tenantId && !t.IsDeleted)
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

            if (result == MesMaintenanceResults.Abnormal
                && (request.TriggerEquipmentDown || !string.IsNullOrWhiteSpace(request.TargetEquipmentStatus)))
            {
                var targetStatus = !string.IsNullOrWhiteSpace(request.TargetEquipmentStatus) && MesEquipmentStatuses.IsValid(request.TargetEquipmentStatus)
                    ? MesEquipmentStatuses.Normalize(request.TargetEquipmentStatus)
                    : MesEquipmentStatuses.Down;

                var equip = await db.Queryable<MesEquipment>()
                    .Where(e => e.Id == record.EquipmentId && e.TenantId == tenantId && !e.IsDeleted)
                    .FirstAsync(ct);
                if (equip is not null)
                {
                    equip.Status = targetStatus;
                    equip.UpdatedBy = userId;
                    equip.UpdatedAt = now;
                    await db.Updateable(equip)
                        .UpdateColumns(e => new { e.Status, e.UpdatedBy, e.UpdatedAt })
                        .ExecuteCommandAsync(ct);

                    await HandleStatusTransitionDowntimeInLockAsync(
                        tenantId,
                        equip,
                        targetStatus,
                        reasonCode: targetStatus == MesEquipmentStatuses.Maintenance ? MesDowntimeReasonCodes.Maintenance : MesDowntimeReasonCodes.Breakdown,
                        reasonName: "点检保养异常触发停机",
                        startAt: now,
                        endAt: now,
                        operatorId: userId > 0 ? userId : null,
                        remark: record.Remark,
                        now: now,
                        ct: ct);
                }
            }
        }, ct);

        var mapped = await MapRecordDtosAsync(tenantId, [record!], ct);
        return mapped[0];
    }

    // ==================== 内部辅助 ====================

    private async Task<MesEquipment> RequireEquipmentAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesEquipment>()
               .Where(e => e.Id == id && e.TenantId == tenantId && !e.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("设备台账不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesWorkCenter> RequireWorkCenterAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesWorkCenter>()
               .Where(w => w.Id == id && w.TenantId == tenantId && !w.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("指定的工作中心不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesMaintenancePlan> RequirePlanAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesMaintenancePlan>()
               .Where(p => p.Id == id && p.TenantId == tenantId && !p.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("点检/保养计划不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<(string Code, string Name, string Status, long? WorkCenterId)> ValidateEquipmentRequestAsync(
        long tenantId,
        long? excludeId,
        SaveEquipmentRequest request,
        CancellationToken ct)
    {
        var code = request.EquipmentCode?.Trim() ?? string.Empty;
        var name = request.EquipmentName?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(code))
            throw new BizException("设备编码不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        if (code.Length > 64)
            throw new BizException("设备编码长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        if (string.IsNullOrWhiteSpace(name))
            throw new BizException("设备名称不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        if (name.Length > 120)
            throw new BizException("设备名称长度不能超过 120 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);

        var status = string.IsNullOrWhiteSpace(request.Status)
            ? MesEquipmentStatuses.Running
            : MesEquipmentStatuses.IsValid(request.Status)
                ? MesEquipmentStatuses.Normalize(request.Status)
                : throw new BizException("设备状态只能为 Running、Idle、Maintenance、Down 或 Retired", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);

        var conflictQ = db.Queryable<MesEquipment>()
            .Where(e => e.TenantId == tenantId && !e.IsDeleted && e.EquipmentCode == code);
        if (excludeId.HasValue)
        {
            var eid = excludeId.Value;
            conflictQ = conflictQ.Where(e => e.Id != eid);
        }

        if (await conflictQ.AnyAsync(ct))
        {
            throw new BizException($"设备编码 '{code}' 已存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        long? wcId = request.WorkCenterId is > 0 ? request.WorkCenterId.Value : null;
        if (wcId.HasValue)
        {
            await RequireWorkCenterAsync(tenantId, wcId.Value, ct);
        }

        return (code, name, status, wcId);
    }

    private async Task<(string PlanCode, string PlanName, string PlanType, int CycleDays, DateTime NextDueDate, long? AssigneeId)> ValidateMaintenancePlanRequestAsync(
        long tenantId,
        long? excludeId,
        SaveMaintenancePlanRequest request,
        CancellationToken ct)
    {
        await RequireEquipmentAsync(tenantId, request.EquipmentId, ct);

        var planName = request.PlanName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(planName))
            throw new BizException("点检/保养计划名称不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        if (planName.Length > 120)
            throw new BizException("计划名称长度不能超过 120 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);

        if (!MesMaintenancePlanTypes.IsValid(request.PlanType))
            throw new BizException("计划类型只能为 inspect（点检）或 maintain（保养）", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        var planType = MesMaintenancePlanTypes.Normalize(request.PlanType);

        if (request.CycleDays < 1 || request.CycleDays > 3650)
            throw new BizException("周期天数必须在 1 到 3650 之间", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);

        var planCode = request.PlanCode?.Trim();
        if (string.IsNullOrWhiteSpace(planCode))
        {
            planCode = await serialNumberGenerator.NextAsync(
                tenantId,
                MesEquipmentNumberRules.MaintenancePlan,
                async (candidate, token) => await db.Queryable<MesMaintenancePlan>()
                    .AnyAsync(p => p.TenantId == tenantId && !p.IsDeleted && p.PlanCode == candidate, token),
                MesEquipmentNumberRules.MaintenancePlanDefaultPattern,
                ct);
        }
        else if (planCode.Length > 64)
        {
            throw new BizException("计划编码长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var conflictQ = db.Queryable<MesMaintenancePlan>()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.PlanCode == planCode);
        if (excludeId.HasValue)
        {
            var eid = excludeId.Value;
            conflictQ = conflictQ.Where(p => p.Id != eid);
        }

        if (await conflictQ.AnyAsync(ct))
        {
            throw new BizException($"点检/保养计划编码 '{planCode}' 已存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        long? assigneeId = request.AssigneeUserId is > 0 ? request.AssigneeUserId.Value : null;
        if (assigneeId.HasValue)
        {
            var exists = await db.Queryable<SysUser>()
                .AnyAsync(u => u.Id == assigneeId.Value && u.TenantId == tenantId && !u.IsDeleted && u.Status == 1, ct);
            if (!exists)
                throw new BizException("指定的点检/保养责任人不存在或已停用", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var nextDueDate = (request.NextDueDate ?? _timeProvider.GetUtcNow().UtcDateTime).Date;
        return (planCode, planName, planType, request.CycleDays, nextDueDate, assigneeId);
    }

    private async Task SyncWorkCenterBindingInLockAsync(
        long tenantId,
        long equipmentId,
        long workCenterId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var wc = await db.Queryable<MesWorkCenter>()
            .Where(w => w.Id == workCenterId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct);

        if (wc is null)
            return;

        if (wc.EquipmentId.HasValue && wc.EquipmentId.Value != equipmentId)
        {
            var prevEq = await db.Queryable<MesEquipment>()
                .Where(e => e.Id == wc.EquipmentId.Value && e.TenantId == tenantId && !e.IsDeleted)
                .FirstAsync(ct);
            if (prevEq is not null && prevEq.WorkCenterId == workCenterId)
            {
                prevEq.WorkCenterId = null;
                prevEq.UpdatedBy = userId;
                prevEq.UpdatedAt = now;
                await db.Updateable(prevEq)
                    .UpdateColumns(e => new { e.WorkCenterId, e.UpdatedBy, e.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }

        wc.EquipmentId = equipmentId;
        wc.UpdatedBy = userId;
        wc.UpdatedAt = now;
        await db.Updateable(wc)
            .UpdateColumns(w => new { w.EquipmentId, w.UpdatedBy, w.UpdatedAt })
            .ExecuteCommandAsync(ct);
    }

    private async Task ClearOldWorkCenterBindingInLockAsync(
        long tenantId,
        long equipmentId,
        long? keepWorkCenterId,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var boundWcs = await db.Queryable<MesWorkCenter>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.EquipmentId == equipmentId)
            .ToListAsync(ct);

        foreach (var wc in boundWcs)
        {
            if (keepWorkCenterId.HasValue && wc.Id == keepWorkCenterId.Value)
                continue;

            wc.EquipmentId = null;
            wc.UpdatedBy = userId;
            wc.UpdatedAt = now;
            await db.Updateable(wc)
                .UpdateColumns(w => new { w.EquipmentId, w.UpdatedBy, w.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task HandleStatusTransitionDowntimeInLockAsync(
        long tenantId,
        MesEquipment equipment,
        string nextStatus,
        string? reasonCode,
        string? reasonName,
        DateTime startAt,
        DateTime endAt,
        long? operatorId,
        string? remark,
        DateTime now,
        CancellationToken ct)
    {
        if (MesEquipmentStatuses.IsDowntimeStatus(nextStatus))
        {
            var hasOpen = await db.Queryable<MesDowntimeLog>()
                .AnyAsync(l => l.TenantId == tenantId && !l.IsDeleted && l.EquipmentId == equipment.Id && l.EndAt == null, ct);

            if (!hasOpen)
            {
                var fallbackCode = nextStatus == MesEquipmentStatuses.Maintenance
                    ? MesDowntimeReasonCodes.Maintenance
                    : MesDowntimeReasonCodes.Breakdown;
                await OpenDowntimeLogInLockAsync(
                    tenantId,
                    equipment,
                    MesDowntimeReasonCodes.Normalize(reasonCode, fallbackCode),
                    reasonName,
                    startAt,
                    andonCallId: null,
                    operatorId: operatorId,
                    remark: remark,
                    now: now,
                    ct: ct);
            }
        }
        else
        {
            await CloseOpenDowntimeLogsInLockAsync(tenantId, equipment.Id, endAt, operatorId ?? 0, now, ct);
        }
    }

    private async Task OpenDowntimeLogInLockAsync(
        long tenantId,
        MesEquipment equipment,
        string reasonCode,
        string? reasonName,
        DateTime startAt,
        long? andonCallId,
        long? operatorId,
        string? remark,
        DateTime now,
        CancellationToken ct)
    {
        var normalizedCode = MesDowntimeReasonCodes.Normalize(reasonCode);
        var resolvedName = string.IsNullOrWhiteSpace(reasonName)
            ? MesDowntimeReasonCodes.GetDefaultName(normalizedCode)
            : reasonName.Trim();

        var log = new MesDowntimeLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            EquipmentId = equipment.Id,
            WorkCenterId = equipment.WorkCenterId,
            ReasonCode = normalizedCode,
            ReasonName = resolvedName,
            StartAt = startAt,
            EndAt = null,
            DurationMinutes = 0m,
            AndonCallId = andonCallId,
            OperatorId = operatorId,
            Remark = remark,
            CreatedBy = operatorId ?? 0,
            CreatedAt = now,
            UpdatedBy = operatorId ?? 0,
            UpdatedAt = now
        };
        await db.Insertable(log).EnableDiffLogEvent().ExecuteCommandAsync(ct);
    }

    private async Task CloseOpenDowntimeLogsInLockAsync(
        long tenantId,
        long equipmentId,
        DateTime endAt,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var openLogs = await db.Queryable<MesDowntimeLog>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.EquipmentId == equipmentId && l.EndAt == null)
            .ToListAsync(ct);

        foreach (var log in openLogs)
        {
            var effectiveEnd = endAt < log.StartAt ? log.StartAt : endAt;
            log.EndAt = effectiveEnd;
            log.DurationMinutes = ComputeDurationMinutes(log.StartAt, effectiveEnd);
            log.UpdatedBy = userId;
            log.UpdatedAt = now;

            await db.Updateable(log)
                .UpdateColumns(l => new { l.EndAt, l.DurationMinutes, l.UpdatedBy, l.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task<long> ResolveDefaultAssigneeUserIdAsync(long tenantId, CancellationToken ct)
    {
        if (currentUser.UserId is > 0)
            return currentUser.UserId.Value;

        var admin = await db.Queryable<SysUser>()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
            .OrderBy(u => u.Id)
            .FirstAsync(ct);
        return admin?.Id ?? 0;
    }

    private static decimal ComputeDurationMinutes(DateTime startAt, DateTime endAt)
    {
        if (endAt <= startAt)
            return 0m;
        return Math.Round((decimal)(endAt - startAt).TotalMinutes, 2, MidpointRounding.AwayFromZero);
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<List<MesEquipmentDto>> MapEquipmentDtosAsync(
        long tenantId,
        IReadOnlyList<MesEquipment> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var wcIds = rows.Where(e => e.WorkCenterId is > 0).Select(e => e.WorkCenterId!.Value).Distinct().ToList();
        var eqIds = rows.Select(e => e.Id).ToList();

        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        var openLogs = await db.Queryable<MesDowntimeLog>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && eqIds.Contains(l.EquipmentId) && l.EndAt == null)
            .OrderByDescending(l => l.StartAt)
            .ToListAsync(ct);

        var openLogByEquip = openLogs
            .GroupBy(l => l.EquipmentId)
            .ToDictionary(g => g.Key, g => g.First());

        return rows.Select(e =>
        {
            MesWorkCenter? wc = e.WorkCenterId.HasValue && wcMap.TryGetValue(e.WorkCenterId.Value, out var w) ? w : null;
            openLogByEquip.TryGetValue(e.Id, out var activeLog);
            return new MesEquipmentDto
            {
                Id = e.Id,
                OrgId = e.OrgId,
                EquipmentCode = e.EquipmentCode,
                EquipmentName = e.EquipmentName,
                Category = e.Category,
                Model = e.Model,
                SerialNo = e.SerialNo,
                WorkCenterId = e.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                Status = e.Status,
                PurchaseDate = e.PurchaseDate,
                WarrantyUntil = e.WarrantyUntil,
                Remark = e.Remark,
                ActiveDowntimeId = activeLog?.Id,
                ActiveDowntimeStartAt = activeLog?.StartAt,
                ActiveDowntimeReasonName = activeLog?.ReasonName,
                CreatedAt = e.CreatedAt,
                UpdatedAt = e.UpdatedAt
            };
        }).ToList();
    }

    private async Task<List<MesDowntimeLogDto>> MapDowntimeDtosAsync(
        long tenantId,
        IReadOnlyList<MesDowntimeLog> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var eqIds = rows.Select(r => r.EquipmentId).Distinct().ToList();
        var wcIds = rows.Where(r => r.WorkCenterId is > 0).Select(r => r.WorkCenterId!.Value).Distinct().ToList();
        var opIds = rows.Where(r => r.OperatorId is > 0).Select(r => r.OperatorId!.Value).Distinct().ToList();

        var eqMap = (await db.Queryable<MesEquipment>()
                .Where(e => e.TenantId == tenantId && !e.IsDeleted && eqIds.Contains(e.Id))
                .ToListAsync(ct))
            .ToDictionary(e => e.Id);

        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        var userMap = opIds.Count > 0
            ? (await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && opIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        return rows.Select(l =>
        {
            eqMap.TryGetValue(l.EquipmentId, out var eq);
            MesWorkCenter? wc = l.WorkCenterId.HasValue && wcMap.TryGetValue(l.WorkCenterId.Value, out var w) ? w : null;
            SysUser? user = l.OperatorId.HasValue && userMap.TryGetValue(l.OperatorId.Value, out var u) ? u : null;
            return new MesDowntimeLogDto
            {
                Id = l.Id,
                EquipmentId = l.EquipmentId,
                EquipmentCode = eq?.EquipmentCode ?? string.Empty,
                EquipmentName = eq?.EquipmentName ?? string.Empty,
                WorkCenterId = l.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                ReasonCode = l.ReasonCode,
                ReasonName = l.ReasonName,
                StartAt = l.StartAt,
                EndAt = l.EndAt,
                DurationMinutes = l.DurationMinutes,
                AndonCallId = l.AndonCallId,
                OperatorId = l.OperatorId,
                OperatorName = user is null ? null : (string.IsNullOrWhiteSpace(user.Name) ? user.Account : user.Name),
                Remark = l.Remark,
                CreatedAt = l.CreatedAt
            };
        }).ToList();
    }

    private async Task<List<MesMaintenancePlanDto>> MapPlanDtosAsync(
        long tenantId,
        IReadOnlyList<MesMaintenancePlan> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var eqIds = rows.Select(r => r.EquipmentId).Distinct().ToList();
        var userIds = rows.Where(r => r.AssigneeUserId is > 0).Select(r => r.AssigneeUserId!.Value).Distinct().ToList();

        var eqMap = (await db.Queryable<MesEquipment>()
                .Where(e => e.TenantId == tenantId && !e.IsDeleted && eqIds.Contains(e.Id))
                .ToListAsync(ct))
            .ToDictionary(e => e.Id);

        var userMap = userIds.Count > 0
            ? (await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && userIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        return rows.Select(p =>
        {
            eqMap.TryGetValue(p.EquipmentId, out var eq);
            SysUser? user = p.AssigneeUserId.HasValue && userMap.TryGetValue(p.AssigneeUserId.Value, out var u) ? u : null;
            return new MesMaintenancePlanDto
            {
                Id = p.Id,
                PlanCode = p.PlanCode,
                PlanName = p.PlanName,
                EquipmentId = p.EquipmentId,
                EquipmentCode = eq?.EquipmentCode ?? string.Empty,
                EquipmentName = eq?.EquipmentName ?? string.Empty,
                PlanType = p.PlanType,
                CycleDays = p.CycleDays,
                ChecklistJson = p.ChecklistJson,
                NextDueDate = p.NextDueDate,
                LastExecutedAt = p.LastExecutedAt,
                AssigneeUserId = p.AssigneeUserId,
                AssigneeUserName = user is null ? null : (string.IsNullOrWhiteSpace(user.Name) ? user.Account : user.Name),
                Enabled = p.Enabled,
                Remark = p.Remark,
                CreatedAt = p.CreatedAt,
                UpdatedAt = p.UpdatedAt
            };
        }).ToList();
    }

    private async Task<List<MesMaintenanceRecordDto>> MapRecordDtosAsync(
        long tenantId,
        IReadOnlyList<MesMaintenanceRecord> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var planIds = rows.Select(r => r.PlanId).Distinct().ToList();
        var eqIds = rows.Select(r => r.EquipmentId).Distinct().ToList();
        var userIds = rows.Where(r => r.ExecutedBy is > 0).Select(r => r.ExecutedBy!.Value).Distinct().ToList();

        var planMap = (await db.Queryable<MesMaintenancePlan>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && planIds.Contains(p.Id))
                .ToListAsync(ct))
            .ToDictionary(p => p.Id);

        var eqMap = (await db.Queryable<MesEquipment>()
                .Where(e => e.TenantId == tenantId && !e.IsDeleted && eqIds.Contains(e.Id))
                .ToListAsync(ct))
            .ToDictionary(e => e.Id);

        var userMap = userIds.Count > 0
            ? (await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && userIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        return rows.Select(r =>
        {
            planMap.TryGetValue(r.PlanId, out var plan);
            eqMap.TryGetValue(r.EquipmentId, out var eq);
            SysUser? user = r.ExecutedBy.HasValue && userMap.TryGetValue(r.ExecutedBy.Value, out var u) ? u : null;
            return new MesMaintenanceRecordDto
            {
                Id = r.Id,
                PlanId = r.PlanId,
                PlanCode = plan?.PlanCode ?? string.Empty,
                PlanName = plan?.PlanName ?? string.Empty,
                EquipmentId = r.EquipmentId,
                EquipmentCode = eq?.EquipmentCode ?? string.Empty,
                EquipmentName = eq?.EquipmentName ?? string.Empty,
                PlanType = r.PlanType,
                TaskId = r.TaskId,
                DueDate = r.DueDate,
                Status = r.Status,
                Result = r.Result,
                ChecklistResultJson = r.ChecklistResultJson,
                ExecutedBy = r.ExecutedBy,
                ExecutedByName = user is null ? null : (string.IsNullOrWhiteSpace(user.Name) ? user.Account : user.Name),
                ExecutedAt = r.ExecutedAt,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt
            };
        }).ToList();
    }
}
