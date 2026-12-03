using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// S5 B5-01 MES 派工与工序排程服务实现（支持按工作中心筛选、批量派工、日产能超载预警、改派与取消）。
/// </summary>
public sealed class MesDispatchService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    ISerialNumberGenerator serialNumberGenerator,
    TimeProvider? timeProvider = null) : IMesDispatchService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<PagedResult<PendingDispatchOperationDto>> GetPendingOperationsAsync(
        PendingDispatchQuery query,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var woQuery = db.Queryable<MesWorkOrder>()
            .Where(w => w.TenantId == tenantId
                        && !w.IsDeleted
                        && (w.Status == MesWorkOrderStatuses.Released || w.Status == MesWorkOrderStatuses.InProgress));

        if (query.WorkOrderId is > 0)
        {
            var woid = query.WorkOrderId.Value;
            woQuery = woQuery.Where(w => w.Id == woid);
        }

        var wos = await woQuery.ToListAsync(ct);
        if (wos.Count == 0)
        {
            return new PagedResult<PendingDispatchOperationDto>
            {
                Items = [],
                Total = 0,
                Page = page,
                PageSize = pageSize
            };
        }

        var woMap = wos.ToDictionary(w => w.Id);
        var woIds = wos.Select(w => w.Id).ToList();

        var opQuery = db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId
                        && !o.IsDeleted
                        && woIds.Contains(o.WorkOrderId)
                        && o.Status != MesWorkOrderOperationStatuses.Completed
                        && o.Status != MesWorkOrderOperationStatuses.Paused);

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            opQuery = opQuery.Where(o => o.WorkCenterId == wcId);
        }

        var ops = await opQuery.ToListAsync(ct);
        if (ops.Count == 0)
        {
            return new PagedResult<PendingDispatchOperationDto>
            {
                Items = [],
                Total = 0,
                Page = page,
                PageSize = pageSize
            };
        }

        var opIds = ops.Select(o => o.Id).ToList();
        var activeDispatches = await db.Queryable<MesDispatch>()
            .Where(d => d.TenantId == tenantId
                        && !d.IsDeleted
                        && opIds.Contains(d.WoOperationId)
                        && d.Status != MesDispatchStatuses.Cancelled)
            .ToListAsync(ct);

        var dispatchedByOp = activeDispatches
            .GroupBy(d => d.WoOperationId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.PlanQty));

        var matIds = wos.Select(w => w.MaterialId).Distinct().ToList();
        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var wcIds = ops.Where(o => o.WorkCenterId is > 0).Select(o => o.WorkCenterId!.Value)
            .Concat(wos.Where(w => w.WorkCenterId is > 0).Select(w => w.WorkCenterId!.Value))
            .Distinct()
            .ToList();
        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        var kw = string.IsNullOrWhiteSpace(query.Keyword) ? null : query.Keyword.Trim();
        var candidates = new List<PendingDispatchOperationDto>(ops.Count);

        foreach (var op in ops)
        {
            if (!woMap.TryGetValue(op.WorkOrderId, out var wo))
                continue;

            var dispatchedQty = dispatchedByOp.GetValueOrDefault(op.Id, 0m);
            var remainingQty = Math.Max(0m, op.PlanQty - dispatchedQty);
            if (!query.IncludeDispatched && remainingQty <= 0m)
                continue;

            matMap.TryGetValue(wo.MaterialId, out var mat);
            var effectiveWcId = op.WorkCenterId ?? wo.WorkCenterId;
            MesWorkCenter? wc = effectiveWcId.HasValue && wcMap.TryGetValue(effectiveWcId.Value, out var w) ? w : null;

            if (kw is not null)
            {
                var matched = wo.WoNo.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || op.OperationCode.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || op.OperationName.Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || (mat?.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (mat?.Name.Contains(kw, StringComparison.OrdinalIgnoreCase) ?? false);
                if (!matched)
                    continue;
            }

            candidates.Add(new PendingDispatchOperationDto
            {
                WorkOrderId = wo.Id,
                WoNo = wo.WoNo,
                MaterialId = wo.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WoPriority = wo.Priority,
                WoStatus = wo.Status,
                PlanStartDate = wo.PlanStartDate,
                PlanEndDate = wo.PlanEndDate,
                WoOperationId = op.Id,
                StepSeq = op.StepSeq,
                OperationCode = op.OperationCode,
                OperationName = op.OperationName,
                WorkCenterId = effectiveWcId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                SetupMinutes = op.SetupMinutes,
                RunMinutes = op.RunMinutes,
                PlanQty = op.PlanQty,
                DispatchedQty = dispatchedQty,
                RemainingDispatchQty = remainingQty,
                OpStatus = op.Status
            });
        }

        var ordered = candidates
            .OrderBy(c => c.WoPriority)
            .ThenBy(c => c.PlanStartDate ?? DateTime.MaxValue)
            .ThenBy(c => c.WoNo, StringComparer.Ordinal)
            .ThenBy(c => c.StepSeq)
            .ToList();

        var total = ordered.Count;
        var pageItems = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return new PagedResult<PendingDispatchOperationDto>
        {
            Items = pageItems,
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<PagedResult<MesDispatchDto>> GetDispatchesAsync(DispatchQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesDispatch>()
            .Where(d => d.TenantId == tenantId && !d.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(d => d.DispatchNo.Contains(kw) || d.WoNo.Contains(kw) || d.OperationName.Contains(kw));
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(d => d.WorkCenterId == wcId);
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(d => d.WorkOrderId == woId);
        }

        if (query.AssigneeUserId is > 0)
        {
            var uid = query.AssigneeUserId.Value;
            q = q.Where(d => d.AssigneeUserId == uid);
        }

        if (query.ShiftId is > 0)
        {
            var sid = query.ShiftId.Value;
            q = q.Where(d => d.ShiftId == sid);
        }

        if (query.ScheduledDate.HasValue)
        {
            var dayStart = query.ScheduledDate.Value.Date;
            var dayEnd = dayStart.AddDays(1);
            q = q.Where(d => d.ScheduledDate >= dayStart && d.ScheduledDate < dayEnd);
        }
        else
        {
            if (query.ScheduledDateFrom.HasValue)
            {
                var from = query.ScheduledDateFrom.Value.Date;
                q = q.Where(d => d.ScheduledDate >= from);
            }
            if (query.ScheduledDateTo.HasValue)
            {
                var toExclusive = query.ScheduledDateTo.Value.Date.AddDays(1);
                q = q.Where(d => d.ScheduledDate < toExclusive);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!MesDispatchStatuses.IsValid(query.Status))
            {
                throw new BizException($"无效的派工状态 '{query.Status}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
            var status = MesDispatchStatuses.Normalize(query.Status);
            q = q.Where(d => d.Status == status);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(d => d.Priority)
            .OrderBy(d => d.ScheduledDate)
            .OrderByDescending(d => d.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapDispatchDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesDispatchDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<MesDispatchDto> GetDispatchByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireDispatchAsync(tenantId, id, ct);
        var mapped = await MapDispatchDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<MesDispatchDto> CreateDispatchAsync(DispatchItemInput request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var batchResult = await BatchDispatchAsync(new BatchDispatchRequest { Items = [request] }, ct);
        return batchResult.Dispatches[0];
    }

    public async Task<BatchDispatchResultDto> BatchDispatchAsync(BatchDispatchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.Items is null || request.Items.Count == 0)
        {
            throw new BizException("批量派工明细不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        List<MesDispatch> createdEntities = [];
        Dictionary<(long WorkCenterId, DateTime Date), WorkCenterCapacityWarningDto> warningsByBucket = [];
        Dictionary<long, EquipmentDownWarningDto> equipmentWarningsById = [];
        var hasEquipmentTable = db.DbMaintenance.IsAnyTable("mes_equipment", false);

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            foreach (var item in request.Items)
            {
                var (wo, op) = await ResolveWorkOrderAndOperationAsync(tenantId, item, ct);

                if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress))
                {
                    throw new BizException(
                        $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，仅已下达（Released）或生产中（InProgress）工单允许派工",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                if (op.Status is MesWorkOrderOperationStatuses.Completed or MesWorkOrderOperationStatuses.Paused)
                {
                    throw new BizException(
                        $"工序 [{op.StepSeq} {op.OperationName}] 当前状态为 {op.Status}，不允许派工",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                var workCenterId = item.WorkCenterId
                    ?? request.DefaultWorkCenterId
                    ?? op.WorkCenterId
                    ?? wo.WorkCenterId
                    ?? throw new BizException(
                        $"工序 [{op.StepSeq} {op.OperationName}] 未配置工作中心，请指定工作中心后派工",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);

                var wc = await RequireEnabledWorkCenterAsync(tenantId, workCenterId, ct);

                if (hasEquipmentTable)
                {
                    var boundEquipId = wc.EquipmentId ?? 0;
                    var downEquipments = await db.Queryable<MesEquipment>()
                        .Where(e => e.TenantId == tenantId
                                    && !e.IsDeleted
                                    && (e.WorkCenterId == wc.Id || (boundEquipId > 0 && e.Id == boundEquipId))
                                    && (e.Status == MesEquipmentStatuses.Down || e.Status == MesEquipmentStatuses.Maintenance))
                        .ToListAsync(ct);

                    foreach (var eq in downEquipments)
                    {
                        if (!equipmentWarningsById.ContainsKey(eq.Id))
                        {
                            equipmentWarningsById[eq.Id] = new EquipmentDownWarningDto
                            {
                                WorkCenterId = wc.Id,
                                WorkCenterCode = wc.Code,
                                WorkCenterName = wc.Name,
                                EquipmentId = eq.Id,
                                EquipmentCode = eq.EquipmentCode,
                                EquipmentName = eq.EquipmentName,
                                EquipmentStatus = eq.Status,
                                Message = BuildEquipmentDownWarningMessage(wc.Code, wc.Name, eq)
                            };
                        }
                    }
                }

                var assigneeUserId = item.AssigneeUserId ?? request.DefaultAssigneeUserId;
                if (assigneeUserId is > 0)
                {
                    await RequireTenantUserAsync(tenantId, assigneeUserId.Value, ct);
                }
                else
                {
                    assigneeUserId = null;
                }

                var shiftId = item.ShiftId ?? request.DefaultShiftId;
                if (shiftId is > 0)
                {
                    await ValidateShiftAsync(tenantId, shiftId.Value, workCenterId, ct);
                }
                else
                {
                    shiftId = null;
                }

                var scheduledDate = (item.ScheduledDate ?? request.DefaultScheduledDate ?? now).Date;
                var priority = ResolvePriority(item.Priority ?? wo.Priority);

                // 同事务内前面明细已落库，此处查询已包含本批次先前已派工数量
                var existingDispatchedQty = (await db.Queryable<MesDispatch>()
                    .Where(d => d.TenantId == tenantId
                                && !d.IsDeleted
                                && d.WoOperationId == op.Id
                                && d.Status != MesDispatchStatuses.Cancelled)
                    .Select(d => d.PlanQty)
                    .ToListAsync(ct)).Sum();

                var remainingQty = Math.Max(0m, op.PlanQty - existingDispatchedQty);

                var planQty = item.PlanQty ?? remainingQty;
                if (planQty <= 0m)
                {
                    throw new BizException(
                        $"工序 [{op.StepSeq} {op.OperationName}] 派工数量必须大于 0（当前剩余待派数量为 {remainingQty:0.####}）",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                if (planQty > remainingQty)
                {
                    throw new BizException(
                        $"工序 [{op.StepSeq} {op.OperationName}] 派工数量 {planQty:0.####} 超出剩余待派工数量 {remainingQty:0.####}",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                var estimatedHours = ComputeEstimatedHours(planQty, op.RunMinutes, op.SetupMinutes);
                var bucket = (workCenterId, scheduledDate);
                var dayEnd = scheduledDate.AddDays(1);

                var dbHours = (await db.Queryable<MesDispatch>()
                    .Where(d => d.TenantId == tenantId
                                && !d.IsDeleted
                                && d.WorkCenterId == workCenterId
                                && d.ScheduledDate >= scheduledDate
                                && d.ScheduledDate < dayEnd
                                && d.Status != MesDispatchStatuses.Cancelled)
                    .Select(d => d.EstimatedHours)
                    .ToListAsync(ct)).Sum();

                var totalScheduledHours = dbHours + estimatedHours;
                var overCapacity = wc.DailyCapacityHours > 0m && totalScheduledHours > wc.DailyCapacityHours;

                if (overCapacity)
                {
                    var exceeded = Math.Round(totalScheduledHours - wc.DailyCapacityHours, 2, MidpointRounding.AwayFromZero);
                    var msg = $"工作中心 [{wc.Code} {wc.Name}] 在 {scheduledDate:yyyy-MM-dd} 累计派工工时 {totalScheduledHours:0.##}h 超出日产能 {wc.DailyCapacityHours:0.##}h（超载 {exceeded:0.##}h）";
                    warningsByBucket[bucket] = new WorkCenterCapacityWarningDto
                    {
                        WorkCenterId = wc.Id,
                        WorkCenterCode = wc.Code,
                        WorkCenterName = wc.Name,
                        ScheduledDate = scheduledDate,
                        DailyCapacityHours = wc.DailyCapacityHours,
                        TotalScheduledHours = totalScheduledHours,
                        ExceededHours = exceeded,
                        Message = msg
                    };
                }

                var dispatchNo = await serialNumberGenerator.NextAsync(
                    tenantId,
                    MesExecutionNumberRules.Dispatch,
                    async (candidate, token) => await db.Queryable<MesDispatch>()
                        .AnyAsync(d => d.TenantId == tenantId && !d.IsDeleted && d.DispatchNo == candidate, token),
                    MesExecutionNumberRules.DispatchDefaultPattern,
                    ct);

                var entity = new MesDispatch
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    DispatchNo = dispatchNo,
                    WorkOrderId = wo.Id,
                    WoNo = wo.WoNo,
                    WoOperationId = op.Id,
                    StepSeq = op.StepSeq,
                    OperationName = op.OperationName,
                    WorkCenterId = workCenterId,
                    AssigneeUserId = assigneeUserId,
                    ScheduledDate = scheduledDate,
                    ShiftId = shiftId,
                    Priority = priority,
                    PlanQty = Math.Round(planQty, 6, MidpointRounding.AwayFromZero),
                    EstimatedHours = estimatedHours,
                    Status = MesDispatchStatuses.Dispatched,
                    OverCapacityWarning = overCapacity,
                    Remark = NormalizeOptional(item.Remark),
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                };

                await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                createdEntities.Add(entity);

                if (op.Status == MesWorkOrderOperationStatuses.Pending)
                {
                    op.Status = MesWorkOrderOperationStatuses.Dispatched;
                    op.UpdatedBy = userId;
                    op.UpdatedAt = now;
                    await db.Updateable(op)
                        .UpdateColumns(o => new { o.Status, o.UpdatedBy, o.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }, ct);

        var mapped = await MapDispatchDtosAsync(tenantId, createdEntities, ct);
        var warnings = warningsByBucket.Values
            .OrderBy(w => w.ScheduledDate)
            .ThenBy(w => w.WorkCenterCode, StringComparer.Ordinal)
            .ToList();
        var equipWarnings = equipmentWarningsById.Values
            .OrderBy(w => w.WorkCenterCode, StringComparer.Ordinal)
            .ThenBy(w => w.EquipmentCode, StringComparer.Ordinal)
            .ToList();

        return new BatchDispatchResultDto
        {
            Dispatches = mapped,
            HasCapacityWarning = warnings.Count > 0,
            CapacityWarnings = warnings,
            EquipmentDownWarning = equipWarnings.Count > 0,
            EquipmentDownWarnings = equipWarnings
        };
    }

    public async Task<MesDispatchDto> UpdateDispatchAsync(
        long id,
        UpdateDispatchRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var dispatch = await RequireDispatchAsync(tenantId, id, ct);
        if (dispatch.Status is MesDispatchStatuses.Completed or MesDispatchStatuses.Cancelled)
        {
            throw new BizException(
                $"派工单 '{dispatch.DispatchNo}' 当前状态为 {dispatch.Status}，不允许改派或调整",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var op = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.Id == dispatch.WoOperationId && o.TenantId == tenantId && !o.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("关联工单工序不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var nextWcId = request.WorkCenterId is > 0 ? request.WorkCenterId.Value : dispatch.WorkCenterId;
        var wc = await RequireEnabledWorkCenterAsync(tenantId, nextWcId, ct);

        long? nextAssigneeId = request.AssigneeUserId.HasValue
            ? (request.AssigneeUserId.Value > 0 ? request.AssigneeUserId.Value : null)
            : dispatch.AssigneeUserId;
        if (nextAssigneeId is > 0)
        {
            await RequireTenantUserAsync(tenantId, nextAssigneeId.Value, ct);
        }

        var nextDate = request.ScheduledDate?.Date ?? dispatch.ScheduledDate.Date;

        long? nextShiftId = request.ShiftId.HasValue
            ? (request.ShiftId.Value > 0 ? request.ShiftId.Value : null)
            : dispatch.ShiftId;
        if (nextShiftId is > 0)
        {
            await ValidateShiftAsync(tenantId, nextShiftId.Value, nextWcId, ct);
        }

        var nextPriority = request.Priority.HasValue ? ResolvePriority(request.Priority.Value) : dispatch.Priority;
        var nextPlanQty = dispatch.PlanQty;
        if (request.PlanQty.HasValue)
        {
            if (request.PlanQty.Value <= 0m)
            {
                throw new BizException("派工数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var otherDispatched = (await db.Queryable<MesDispatch>()
                .Where(d => d.TenantId == tenantId
                            && !d.IsDeleted
                            && d.WoOperationId == op.Id
                            && d.Id != dispatch.Id
                            && d.Status != MesDispatchStatuses.Cancelled)
                .Select(d => d.PlanQty)
                .ToListAsync(ct)).Sum();

            var maxAllowed = Math.Max(0m, op.PlanQty - otherDispatched);
            if (request.PlanQty.Value > maxAllowed)
            {
                throw new BizException(
                    $"调整后派工数量 {request.PlanQty.Value:0.####} 超出工序剩余可派数量 {maxAllowed:0.####}",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            nextPlanQty = Math.Round(request.PlanQty.Value, 6, MidpointRounding.AwayFromZero);
        }

        var nextEstHours = ComputeEstimatedHours(nextPlanQty, op.RunMinutes, op.SetupMinutes);
        var dayEnd = nextDate.AddDays(1);
        var otherHours = (await db.Queryable<MesDispatch>()
            .Where(d => d.TenantId == tenantId
                        && !d.IsDeleted
                        && d.WorkCenterId == nextWcId
                        && d.ScheduledDate >= nextDate
                        && d.ScheduledDate < dayEnd
                        && d.Id != dispatch.Id
                        && d.Status != MesDispatchStatuses.Cancelled)
            .Select(d => d.EstimatedHours)
            .ToListAsync(ct)).Sum();

        var overCapacity = wc.DailyCapacityHours > 0m && (otherHours + nextEstHours) > wc.DailyCapacityHours;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        dispatch.WorkCenterId = nextWcId;
        dispatch.AssigneeUserId = nextAssigneeId;
        dispatch.ScheduledDate = nextDate;
        dispatch.ShiftId = nextShiftId;
        dispatch.Priority = nextPriority;
        dispatch.PlanQty = nextPlanQty;
        dispatch.EstimatedHours = nextEstHours;
        dispatch.OverCapacityWarning = overCapacity;
        if (request.Remark is not null)
        {
            dispatch.Remark = NormalizeOptional(request.Remark);
        }
        dispatch.UpdatedBy = userId;
        dispatch.UpdatedAt = now;

        await db.Updateable(dispatch)
            .UpdateColumns(x => new
            {
                x.WorkCenterId,
                x.AssigneeUserId,
                x.ScheduledDate,
                x.ShiftId,
                x.Priority,
                x.PlanQty,
                x.EstimatedHours,
                x.OverCapacityWarning,
                x.Remark,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetDispatchByIdAsync(dispatch.Id, ct);
    }

    public async Task<MesDispatchDto> CancelDispatchAsync(long id, string? reason = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var dispatch = await RequireDispatchAsync(tenantId, id, ct);
        if (dispatch.Status == MesDispatchStatuses.Cancelled)
        {
            throw new BizException("该派工单已取消，请勿重复操作", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (dispatch.Status == MesDispatchStatuses.Completed)
        {
            throw new BizException("已完工的派工单不允许取消", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var hasActiveReport = await db.Queryable<MesReport>()
            .AnyAsync(r => r.TenantId == tenantId
                           && !r.IsDeleted
                           && r.DispatchId == dispatch.Id
                           && r.ActionType == MesReportActionTypes.Complete
                           && !r.IsReversed, ct);
        if (hasActiveReport)
        {
            throw new BizException("该派工单已存在未冲回的完工报工记录，不允许取消", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            dispatch.Status = MesDispatchStatuses.Cancelled;
            if (!string.IsNullOrWhiteSpace(reason))
            {
                dispatch.Remark = string.IsNullOrWhiteSpace(dispatch.Remark)
                    ? $"取消原因：{reason.Trim()}"
                    : $"{dispatch.Remark}；取消原因：{reason.Trim()}";
            }
            dispatch.UpdatedBy = userId;
            dispatch.UpdatedAt = now;

            await db.Updateable(dispatch)
                .UpdateColumns(x => new { x.Status, x.Remark, x.UpdatedBy, x.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            var hasOtherActive = await db.Queryable<MesDispatch>()
                .AnyAsync(d => d.TenantId == tenantId
                               && !d.IsDeleted
                               && d.WoOperationId == dispatch.WoOperationId
                               && d.Id != dispatch.Id
                               && d.Status != MesDispatchStatuses.Cancelled, ct);

            if (!hasOtherActive)
            {
                var op = await db.Queryable<MesWorkOrderOperation>()
                    .Where(o => o.Id == dispatch.WoOperationId && o.TenantId == tenantId && !o.IsDeleted)
                    .FirstAsync(ct);

                if (op is not null && op.Status == MesWorkOrderOperationStatuses.Dispatched
                    && op.InQty == 0m && op.GoodQty == 0m && op.NgQty == 0m && op.ScrapQty == 0m)
                {
                    op.Status = MesWorkOrderOperationStatuses.Pending;
                    op.UpdatedBy = userId;
                    op.UpdatedAt = now;
                    await db.Updateable(op)
                        .UpdateColumns(o => new { o.Status, o.UpdatedBy, o.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }, ct);

        return await GetDispatchByIdAsync(dispatch.Id, ct);
    }

    public async Task<IReadOnlyList<MesOperatorOptionDto>> GetOperatorsAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var users = await db.Queryable<SysUser>()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
            .OrderBy(u => u.Account)
            .ToListAsync(ct);

        return users.Select(u => new MesOperatorOptionDto
        {
            Id = u.Id,
            Account = u.Account,
            Name = string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name
        }).ToList();
    }

    // ==================== 内部辅助 ====================

    private async Task<(MesWorkOrder Wo, MesWorkOrderOperation Op)> ResolveWorkOrderAndOperationAsync(
        long tenantId,
        DispatchItemInput item,
        CancellationToken ct)
    {
        MesWorkOrderOperation? op = null;
        if (item.WoOperationId is > 0)
        {
            op = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.Id == item.WoOperationId.Value && o.TenantId == tenantId && !o.IsDeleted)
                .FirstAsync(ct);
        }
        else if (item.WorkOrderId is > 0 && item.StepSeq is > 0)
        {
            op = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.WorkOrderId == item.WorkOrderId.Value
                            && o.StepSeq == item.StepSeq.Value
                            && o.TenantId == tenantId
                            && !o.IsDeleted)
                .FirstAsync(ct);
        }

        if (op is null)
        {
            throw new BizException("指定的工单工序不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var wo = await db.Queryable<MesWorkOrder>()
            .Where(w => w.Id == op.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("关联生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return (wo, op);
    }

    private async Task<MesDispatch> RequireDispatchAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesDispatch>()
               .Where(d => d.Id == id && d.TenantId == tenantId && !d.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("派工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesWorkCenter> RequireEnabledWorkCenterAsync(long tenantId, long workCenterId, CancellationToken ct)
    {
        var wc = await db.Queryable<MesWorkCenter>()
            .Where(w => w.Id == workCenterId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("指定的工作中心不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (wc.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"工作中心 '{wc.Code}' 已停用，不能用于派工", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        return wc;
    }

    private async Task RequireTenantUserAsync(long tenantId, long userId, CancellationToken ct)
    {
        var exists = await db.Queryable<SysUser>()
            .AnyAsync(u => u.Id == userId && u.TenantId == tenantId && !u.IsDeleted && u.Status == 1, ct);
        if (!exists)
        {
            throw new BizException("指定的派工操作员不存在或已停用", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }
    }

    private async Task ValidateShiftAsync(long tenantId, long shiftId, long workCenterId, CancellationToken ct)
    {
        var shift = await db.Queryable<MesShiftCalendar>()
            .Where(s => s.Id == shiftId && s.TenantId == tenantId && !s.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("指定的班次不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (shift.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"班次 '{shift.ShiftName}' 已停用", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (shift.WorkCenterId.HasValue && shift.WorkCenterId.Value != workCenterId)
        {
            throw new BizException($"班次 '{shift.ShiftName}' 不属于目标工作中心", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }
    }

    private static int ResolvePriority(int value)
    {
        if (value is < 1 or > 999)
        {
            throw new BizException("派工优先级必须在 1 到 999 之间", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }
        return value;
    }

    private static decimal ComputeEstimatedHours(decimal planQty, decimal runMinutes, decimal setupMinutes)
    {
        var hours = planQty * runMinutes / 60m + setupMinutes / 60m;
        return Math.Round(Math.Max(0m, hours), 2, MidpointRounding.AwayFromZero);
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<List<MesDispatchDto>> MapDispatchDtosAsync(
        long tenantId,
        IReadOnlyList<MesDispatch> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var woIds = rows.Select(r => r.WorkOrderId).Distinct().ToList();
        var opIds = rows.Select(r => r.WoOperationId).Distinct().ToList();
        var wcIds = rows.Select(r => r.WorkCenterId).Distinct().ToList();
        var userIds = rows.Where(r => r.AssigneeUserId is > 0).Select(r => r.AssigneeUserId!.Value).Distinct().ToList();
        var shiftIds = rows.Where(r => r.ShiftId is > 0).Select(r => r.ShiftId!.Value).Distinct().ToList();

        var wos = (await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var matIds = wos.Values.Select(w => w.MaterialId).Distinct().ToList();
        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
                .ToDictionary(m => m.Id)
            : new Dictionary<long, MdMaterial>();

        var opMap = (await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.TenantId == tenantId && !o.IsDeleted && opIds.Contains(o.Id))
                .ToListAsync(ct))
            .ToDictionary(o => o.Id);

        var wcMap = (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var userMap = userIds.Count > 0
            ? (await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && userIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        var shiftMap = shiftIds.Count > 0
            ? (await db.Queryable<MesShiftCalendar>()
                .Where(s => s.TenantId == tenantId && !s.IsDeleted && shiftIds.Contains(s.Id))
                .ToListAsync(ct))
                .ToDictionary(s => s.Id)
            : new Dictionary<long, MesShiftCalendar>();

        var downEquipByWc = new Dictionary<long, MesEquipment>();
        if (db.DbMaintenance.IsAnyTable("mes_equipment", false))
        {
            var boundEquipIds = wcMap.Values
                .Where(w => w.EquipmentId is > 0)
                .Select(w => w.EquipmentId!.Value)
                .Distinct()
                .ToList();

            var downEquips = await db.Queryable<MesEquipment>()
                .Where(e => e.TenantId == tenantId
                            && !e.IsDeleted
                            && (e.Status == MesEquipmentStatuses.Down || e.Status == MesEquipmentStatuses.Maintenance))
                .ToListAsync(ct);

            foreach (var wc in wcMap.Values)
            {
                var matched = downEquips.FirstOrDefault(e =>
                    e.WorkCenterId == wc.Id || (wc.EquipmentId.HasValue && e.Id == wc.EquipmentId.Value));
                if (matched is not null)
                {
                    downEquipByWc[wc.Id] = matched;
                }
            }
            _ = boundEquipIds;
        }

        return rows.Select(d =>
        {
            wos.TryGetValue(d.WorkOrderId, out var wo);
            MdMaterial? mat = wo is not null && matMap.TryGetValue(wo.MaterialId, out var m) ? m : null;
            opMap.TryGetValue(d.WoOperationId, out var op);
            wcMap.TryGetValue(d.WorkCenterId, out var wc);
            SysUser? user = d.AssigneeUserId.HasValue && userMap.TryGetValue(d.AssigneeUserId.Value, out var u) ? u : null;
            MesShiftCalendar? shift = d.ShiftId.HasValue && shiftMap.TryGetValue(d.ShiftId.Value, out var s) ? s : null;
            downEquipByWc.TryGetValue(d.WorkCenterId, out var downEquip);

            return new MesDispatchDto
            {
                Id = d.Id,
                DispatchNo = d.DispatchNo,
                WorkOrderId = d.WorkOrderId,
                WoNo = d.WoNo,
                MaterialId = wo?.MaterialId ?? 0,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WoOperationId = d.WoOperationId,
                StepSeq = d.StepSeq,
                OperationName = d.OperationName,
                WorkCenterId = d.WorkCenterId,
                WorkCenterCode = wc?.Code ?? string.Empty,
                WorkCenterName = wc?.Name ?? string.Empty,
                DailyCapacityHours = wc?.DailyCapacityHours ?? 0m,
                AssigneeUserId = d.AssigneeUserId,
                AssigneeUserName = user is null ? null : (string.IsNullOrWhiteSpace(user.Name) ? user.Account : user.Name),
                ScheduledDate = d.ScheduledDate,
                ShiftId = d.ShiftId,
                ShiftName = shift?.ShiftName,
                Priority = d.Priority,
                PlanQty = d.PlanQty,
                EstimatedHours = d.EstimatedHours,
                Status = d.Status,
                OverCapacityWarning = d.OverCapacityWarning,
                CapacityWarningMessage = d.OverCapacityWarning
                    ? $"工作中心 [{wc?.Code ?? d.WorkCenterId.ToString()}] {d.ScheduledDate:yyyy-MM-dd} 派工超出日产能 {(wc?.DailyCapacityHours ?? 0m):0.##}h"
                    : null,
                EquipmentDownWarning = downEquip is not null,
                EquipmentDownWarningMessage = downEquip is not null
                    ? BuildEquipmentDownWarningMessage(wc?.Code ?? d.WorkCenterId.ToString(), wc?.Name ?? string.Empty, downEquip)
                    : null,
                OpGoodQty = op?.GoodQty ?? 0m,
                OpNgQty = op?.NgQty ?? 0m,
                OpScrapQty = op?.ScrapQty ?? 0m,
                OpStatus = op?.Status ?? string.Empty,
                Remark = d.Remark,
                CreatedAt = d.CreatedAt,
                UpdatedAt = d.UpdatedAt
            };
        }).ToList();
    }

    private static string BuildEquipmentDownWarningMessage(string wcCode, string wcName, MesEquipment eq)
        => $"工作中心 [{wcCode} {wcName}] 绑定设备 [{eq.EquipmentCode} {eq.EquipmentName}] 当前处于停机状态（{eq.Status}），请注意调度风险";
}
