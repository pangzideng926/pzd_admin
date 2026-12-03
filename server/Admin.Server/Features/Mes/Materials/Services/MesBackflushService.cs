using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Services;

/// <summary>
/// 生产倒扣料引擎服务实现（B4-03）：
/// 1. 筛选 <c>mes_wo_material</c> 中 <c>IssueMode == "backflush"</c> 的子件；
/// 2. 按 <c>ProducedQty * UnitQty * (1 + ScrapRate)</c> 计算应扣量，优先从线边仓/默认仓按 FIFO/FEFO 扣减；
/// 3. 库存不足时按 <c>mes.backflush.negative_policy</c>（<c>block</c> 阻止 422 / <c>shortage_to_stocktake</c> 记差异并自动创建 <c>stk_plan</c>）；
/// 4. 写可追溯 <c>mes_backflush_log</c>，回写工单 <c>BackflushQty</c> 与 <c>MesWipBalance</c>，支持报工撤销时完整冲回。
/// </summary>
public sealed class MesBackflushService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IFifoService fifoService,
    IInventoryPostingKernel postingKernel,
    IMesWorkOrderService workOrderService,
    IMesWipService wipService,
    IParamResolver paramResolver,
    ISerialNumberGenerator serialNumberGenerator,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IMesBackflushService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record PlannedDeduction(
        MesWorkOrderMaterial WoMat,
        MdMaterial Material,
        decimal ExpectedQty,
        List<FifoCandidateAllocation> Allocations,
        decimal DeductedQty,
        decimal ShortageQty,
        long TargetWarehouseId,
        long TargetLocationId);

    private sealed record FifoCandidateAllocation(
        long WarehouseId,
        long LocationId,
        string LotNo,
        decimal Qty);

    public async Task<BackflushExecutionResultDto> ExecuteBackflushAsync(
        BackflushRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.WorkOrderId <= 0)
        {
            throw new BizException("工单 ID 不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (!MesBackflushTriggerTypes.IsValid(request.TriggerType))
        {
            throw new BizException($"无效的倒扣触发类型 '{request.TriggerType}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.ProducedQty <= 0m)
        {
            throw new BizException("倒扣产出数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var triggerType = MesBackflushTriggerTypes.Normalize(request.TriggerType);
        var producedQty = Math.Round(request.ProducedQty, 6, MidpointRounding.AwayFromZero);

        var pendingWoUpdates = new List<ApplyMaterialIssueRequest>();

        var (wo, createdLogs, variancePlanId) = await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var workOrder = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == request.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (workOrder.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Completed))
            {
                throw new BizException(
                    $"工单 '{workOrder.WoNo}' 当前状态为 {workOrder.Status}，不允许执行倒扣料",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            // 幂等防重：同 ReportId + TriggerType 若已有未冲回记录直接返回
            if (request.ReportId is > 0)
            {
                var existingLogs = await db.Queryable<MesBackflushLog>()
                    .Where(l => l.TenantId == tenantId
                                && !l.IsDeleted
                                && l.WorkOrderId == workOrder.Id
                                && l.ReportId == request.ReportId.Value
                                && l.TriggerType == triggerType
                                && !l.IsReversed
                                && l.ReversalOfId == null)
                    .OrderBy(l => l.Id)
                    .ToListAsync(ct);

                if (existingLogs.Count > 0)
                {
                    return (workOrder, existingLogs, existingLogs.FirstOrDefault(x => x.VarianceStocktakePlanId is > 0)?.VarianceStocktakePlanId);
                }
            }

            var backflushMats = await db.Queryable<MesWorkOrderMaterial>()
                .Where(m => m.TenantId == tenantId && m.WorkOrderId == workOrder.Id && !m.IsDeleted)
                .OrderBy(m => m.LineNo)
                .ToListAsync(ct);

            backflushMats = backflushMats
                .Where(m => string.Equals(m.IssueMode, BomIssueModes.Backflush, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (backflushMats.Count == 0)
            {
                return (workOrder, new List<MesBackflushLog>(), (long?)null);
            }

            var matIds = backflushMats.Select(m => m.MaterialId).Distinct().ToList();
            var matMap = (await db.Queryable<MdMaterial>()
                    .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

            if (request.WarehouseId is > 0)
            {
                await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId.Value, "倒扣仓库", ct);
                MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, request.WarehouseId.Value);
            }

            var plans = new List<PlannedDeduction>();
            var poolKey = new Dictionary<(long MaterialId, long WarehouseId, long LocationId, string LotNo), decimal>();

            foreach (var woMat in backflushMats)
            {
                if (!matMap.TryGetValue(woMat.MaterialId, out var mat))
                {
                    throw new BizException($"倒扣子件物料 ID {woMat.MaterialId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
                }

                var expectedQty = Math.Round(producedQty * woMat.UnitQty * (1m + woMat.ScrapRate), 6, MidpointRounding.AwayFromZero);
                if (expectedQty <= 0m)
                {
                    continue;
                }

                var candidateWarehouses = BuildCandidateWarehouses(request.WarehouseId, workOrder.LineSideWarehouseId, mat.DefaultWarehouseId);
                var primaryWhId = candidateWarehouses.Count > 0 ? candidateWarehouses[0] : 0L;

                var policy = await ResolveNegativePolicyAsync(mat.Id, primaryWhId > 0 ? primaryWhId : null, ct);

                var allocations = new List<FifoCandidateAllocation>();
                var remaining = expectedQty;

                foreach (var whId in candidateWarehouses)
                {
                    if (remaining <= 0m)
                    {
                        break;
                    }

                    var recommend = await fifoService.RecommendAsync(new FifoRecommendQuery
                    {
                        MaterialId = mat.Id,
                        WarehouseId = whId,
                        RequiredQty = remaining,
                        IncludeBarcodes = false
                    }, ct);

                    foreach (var cand in recommend.Candidates)
                    {
                        if (remaining <= 0m)
                        {
                            break;
                        }

                        var key = (cand.MaterialId, cand.WarehouseId, cand.LocationId, cand.LotNo);
                        var alreadyAllocated = poolKey.GetValueOrDefault(key, 0m);
                        var candRemain = Math.Max(0m, cand.Available - alreadyAllocated);
                        if (candRemain <= 0m)
                        {
                            continue;
                        }

                        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, cand.WarehouseId);

                        var take = Math.Min(remaining, candRemain);
                        poolKey[key] = alreadyAllocated + take;
                        allocations.Add(new FifoCandidateAllocation(cand.WarehouseId, cand.LocationId, cand.LotNo, take));
                        remaining -= take;
                    }
                }

                var deductedQty = expectedQty - remaining;
                var shortageQty = remaining;

                if (shortageQty > 0m && policy == MesBackflushPolicies.Block)
                {
                    throw new BizException(
                        $"物料「{mat.Code}」倒扣库存不足：应扣 {expectedQty:0.####}，可用 {deductedQty:0.####}",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                var targetWhId = primaryWhId > 0
                    ? primaryWhId
                    : (allocations.FirstOrDefault()?.WarehouseId ?? 0L);

                if (shortageQty > 0m && targetWhId <= 0)
                {
                    throw new BizException(
                        $"物料「{mat.Code}」无可用的线边仓或默认仓库，无法生成差异盘点计划",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                var targetLocId = allocations.FirstOrDefault()?.LocationId ?? 0L;
                if (shortageQty > 0m && targetLocId <= 0 && targetWhId > 0)
                {
                    targetLocId = await TryResolveDefaultLocationAsync(tenantId, targetWhId, mat.DefaultLocationId, ct);
                }

                plans.Add(new PlannedDeduction(
                    woMat,
                    mat,
                    expectedQty,
                    allocations,
                    deductedQty,
                    shortageQty,
                    targetWhId,
                    targetLocId));
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var userId = currentUser.UserId ?? 0;

            // 1. 统一扣减所有可用库存（若有实际可扣减量）
            long? postingId = null;
            var commands = new List<PostingCommand>();
            foreach (var p in plans)
            {
                foreach (var alloc in p.Allocations)
                {
                    commands.Add(PostingCommand.Out(
                        key: new InventoryDimensionKey(p.Material.Id, alloc.WarehouseId, alloc.LocationId, alloc.LotNo),
                        qty: alloc.Qty,
                        changeType: InventoryChangeTypes.ProductionBackflushOutbound,
                        sourceLineId: p.WoMat.Id,
                        remark: $"工单 {workOrder.WoNo} 倒扣料"));
                }
            }

            if (commands.Count > 0)
            {
                var idemSuffix = request.ReportId is > 0
                    ? $"rep:{request.ReportId.Value}:{triggerType}"
                    : $"adhoc:{SnowFlakeSingle.Instance.NextId()}";

                var postResult = await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"mes_backflush:{workOrder.Id}:{idemSuffix}",
                    SourcePage = "mes_backflush",
                    SourceId = workOrder.Id,
                    SourceNo = workOrder.WoNo,
                    Action = "execute",
                    SeqNo = 1,
                    OccurredAt = now,
                    Remark = NormalizeOptional(request.Remark) ?? $"工单 {workOrder.WoNo} 倒扣料",
                    Commands = commands
                }, ct);
                postingId = postResult.PostingId;
            }

            // 2. 若存在差异转盘点计划（shortage_to_stocktake），按仓库自动生成待处理 stk_plan
            var shortagePlansByWh = new Dictionary<long, long>();
            var shortagePlans = plans.Where(p => p.ShortageQty > 0m).ToList();
            if (shortagePlans.Count > 0 && db.DbMaintenance.IsAnyTable(StocktakeTables.PlanHeader, false))
            {
                foreach (var grp in shortagePlans.GroupBy(p => p.TargetWarehouseId))
                {
                    var whId = grp.Key;
                    var planId = await CreateVarianceStocktakePlanAsync(
                        tenantId,
                        workOrder,
                        whId,
                        grp.ToList(),
                        userId,
                        now,
                        ct);
                    shortagePlansByWh[whId] = planId;
                }
            }

            // 3. 写入可追溯 mes_backflush_log 并回写工单 BackflushQty 与 WIP
            var logs = new List<MesBackflushLog>();
            var lineSideWhId = workOrder.LineSideWarehouseId;

            foreach (var p in plans)
            {
                shortagePlansByWh.TryGetValue(p.TargetWarehouseId, out var linkedPlanId);
                long? nullablePlanId = linkedPlanId > 0 ? linkedPlanId : null;

                if (p.Allocations.Count == 0)
                {
                    // 全缺口（仅在 shortage_to_stocktake 下出现）
                    var bfNo = await NextBackflushNoAsync(tenantId, ct);
                    logs.Add(new MesBackflushLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        OrgId = workOrder.OrgId > 0 ? workOrder.OrgId : (currentUser.OrgId ?? 0),
                        BackflushNo = bfNo,
                        WorkOrderId = workOrder.Id,
                        WoNo = workOrder.WoNo,
                        OperationId = request.OperationId,
                        ReportId = request.ReportId,
                        TriggerType = triggerType,
                        ProducedQty = producedQty,
                        WoMaterialId = p.WoMat.Id,
                        MaterialId = p.Material.Id,
                        WarehouseId = p.TargetWarehouseId,
                        LocationId = p.TargetLocationId,
                        LotNo = string.Empty,
                        ExpectedQty = p.ExpectedQty,
                        DeductedQty = 0m,
                        ShortageQty = p.ShortageQty,
                        PostingId = null,
                        VarianceStocktakePlanId = nullablePlanId,
                        Status = MesBackflushStatuses.PartialShortage,
                        IsReversed = false,
                        ReversalOfId = null,
                        Remark = NormalizeOptional(request.Remark) ?? "倒扣库存不足，已转差异盘点计划",
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now
                    });
                }
                else
                {
                    for (var idx = 0; idx < p.Allocations.Count; idx++)
                    {
                        var alloc = p.Allocations[idx];
                        var isLast = idx == p.Allocations.Count - 1;
                        var rowShortage = isLast ? p.ShortageQty : 0m;
                        var rowExpected = alloc.Qty + rowShortage;
                        var bfNo = await NextBackflushNoAsync(tenantId, ct);

                        logs.Add(new MesBackflushLog
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            OrgId = workOrder.OrgId > 0 ? workOrder.OrgId : (currentUser.OrgId ?? 0),
                            BackflushNo = bfNo,
                            WorkOrderId = workOrder.Id,
                            WoNo = workOrder.WoNo,
                            OperationId = request.OperationId,
                            ReportId = request.ReportId,
                            TriggerType = triggerType,
                            ProducedQty = producedQty,
                            WoMaterialId = p.WoMat.Id,
                            MaterialId = p.Material.Id,
                            WarehouseId = alloc.WarehouseId,
                            LocationId = alloc.LocationId,
                            LotNo = alloc.LotNo,
                            ExpectedQty = rowExpected,
                            DeductedQty = alloc.Qty,
                            ShortageQty = rowShortage,
                            PostingId = postingId,
                            VarianceStocktakePlanId = rowShortage > 0m ? nullablePlanId : null,
                            Status = rowShortage > 0m ? MesBackflushStatuses.PartialShortage : MesBackflushStatuses.Success,
                            IsReversed = false,
                            ReversalOfId = null,
                            Remark = NormalizeOptional(request.Remark),
                            CreatedBy = userId,
                            CreatedAt = now,
                            UpdatedBy = userId,
                            UpdatedAt = now
                        });
                    }
                }

                if (p.DeductedQty > 0m)
                {
                    pendingWoUpdates.Add(new ApplyMaterialIssueRequest
                    {
                        WorkOrderId = workOrder.Id,
                        WorkOrderMaterialId = p.WoMat.Id,
                        MaterialId = p.Material.Id,
                        BackflushQtyDelta = p.DeductedQty
                    });

                    await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
                    {
                        WorkOrderId = workOrder.Id,
                        OperationId = request.OperationId,
                        MaterialId = p.Material.Id,
                        UomId = p.WoMat.UomId,
                        LineSideWarehouseId = lineSideWhId,
                        MoveType = MesWipMoveTypes.Backflush,
                        Qty = p.DeductedQty,
                        SourcePage = "mes_backflush",
                        SourceId = request.ReportId ?? workOrder.Id,
                        SourceNo = workOrder.WoNo,
                        PostingId = postingId,
                        Remark = $"倒扣料 ({triggerType})"
                    }, ct);
                }
            }

            if (logs.Count > 0)
            {
                await db.Insertable(logs).ExecuteCommandAsync(ct);
            }

            var firstPlanId = shortagePlansByWh.Count > 0 ? shortagePlansByWh.Values.First() : (long?)null;
            return (workOrder, logs, firstPlanId);
        }, ct);

        foreach (var woUpdate in pendingWoUpdates)
        {
            await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
        }

        var logDtos = await MapLogDtosAsync(tenantId, createdLogs, ct);
        return new BackflushExecutionResultDto
        {
            WorkOrderId = wo.Id,
            WoNo = wo.WoNo,
            ReportId = request.ReportId,
            TriggerType = triggerType,
            ProducedQty = producedQty,
            TotalExpectedQty = createdLogs.Sum(l => l.ExpectedQty),
            TotalDeductedQty = createdLogs.Sum(l => l.DeductedQty),
            TotalShortageQty = createdLogs.Sum(l => l.ShortageQty),
            VarianceStocktakePlanId = variancePlanId,
            Logs = logDtos
        };
    }

    public async Task<IReadOnlyList<BackflushLogDto>> ReverseBackflushAsync(
        long reportOrCompletionId,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (reportOrCompletionId <= 0)
        {
            throw new BizException("报工或完工冲回 ID 无效", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var pendingWoUpdates = new List<ApplyMaterialIssueRequest>();

        var reversalLogs = await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var originals = await db.Queryable<MesBackflushLog>()
                .Where(l => l.TenantId == tenantId
                            && !l.IsDeleted
                            && !l.IsReversed
                            && l.ReversalOfId == null
                            && (l.ReportId == reportOrCompletionId || l.Id == reportOrCompletionId))
                .OrderBy(l => l.Id)
                .ToListAsync(ct);

            if (originals.Count == 0)
            {
                return new List<MesBackflushLog>();
            }

            var woIds = originals.Select(o => o.WorkOrderId).Distinct().ToList();
            var woMap = (await db.Queryable<MesWorkOrder>()
                    .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIds.Contains(w.Id))
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id);

            foreach (var wo in woMap.Values)
            {
                if (wo.Status is MesWorkOrderStatuses.Closed or MesWorkOrderStatuses.Cancelled)
                {
                    throw new BizException($"工单 '{wo.WoNo}' 已关闭或取消，禁止冲回倒扣料", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }
            }

            var reversedPostingMap = new Dictionary<long, long>();
            foreach (var origPostingId in originals.Where(o => o.PostingId is > 0).Select(o => o.PostingId!.Value).Distinct())
            {
                var revRes = await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"mes_backflush:reverse:{origPostingId}",
                    SourcePage = "mes_backflush",
                    SourceId = originals[0].WorkOrderId,
                    SourceNo = originals[0].WoNo,
                    Action = "reverse",
                    SeqNo = 1,
                    OccurredAt = now,
                    Remark = $"报工/完工撤销冲回倒扣料 ({reportOrCompletionId})",
                    Commands = [PostingCommand.Reverse(origPostingId, $"冲回倒扣料 ({reportOrCompletionId})")]
                }, ct);

                reversedPostingMap[origPostingId] = revRes.PostingId;
            }

            var revLogList = new List<MesBackflushLog>(originals.Count);
            foreach (var orig in originals)
            {
                woMap.TryGetValue(orig.WorkOrderId, out var wo);
                long? revPostingId = orig.PostingId is > 0 && reversedPostingMap.TryGetValue(orig.PostingId.Value, out var rp) ? rp : null;

                if (orig.DeductedQty > 0m)
                {
                    pendingWoUpdates.Add(new ApplyMaterialIssueRequest
                    {
                        WorkOrderId = orig.WorkOrderId,
                        WorkOrderMaterialId = orig.WoMaterialId,
                        MaterialId = orig.MaterialId,
                        BackflushQtyDelta = -orig.DeductedQty
                    });

                    await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
                    {
                        WorkOrderId = orig.WorkOrderId,
                        OperationId = orig.OperationId,
                        MaterialId = orig.MaterialId,
                        LineSideWarehouseId = wo?.LineSideWarehouseId,
                        MoveType = MesWipMoveTypes.BackflushReversal,
                        Qty = orig.DeductedQty,
                        SourcePage = "mes_backflush",
                        SourceId = orig.ReportId ?? orig.Id,
                        SourceNo = orig.WoNo,
                        PostingId = revPostingId,
                        Remark = $"冲回倒扣 {orig.BackflushNo}"
                    }, ct);
                }

                orig.IsReversed = true;
                orig.Status = MesBackflushStatuses.Reversed;
                orig.UpdatedBy = userId;
                orig.UpdatedAt = now;

                var bfNo = await NextBackflushNoAsync(tenantId, ct);
                revLogList.Add(new MesBackflushLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orig.OrgId,
                    BackflushNo = bfNo,
                    WorkOrderId = orig.WorkOrderId,
                    WoNo = orig.WoNo,
                    OperationId = orig.OperationId,
                    ReportId = orig.ReportId,
                    TriggerType = orig.TriggerType,
                    ProducedQty = -orig.ProducedQty,
                    WoMaterialId = orig.WoMaterialId,
                    MaterialId = orig.MaterialId,
                    WarehouseId = orig.WarehouseId,
                    LocationId = orig.LocationId,
                    LotNo = orig.LotNo,
                    ExpectedQty = -orig.ExpectedQty,
                    DeductedQty = -orig.DeductedQty,
                    ShortageQty = -orig.ShortageQty,
                    PostingId = revPostingId,
                    VarianceStocktakePlanId = orig.VarianceStocktakePlanId,
                    Status = MesBackflushStatuses.Reversed,
                    IsReversed = true,
                    ReversalOfId = orig.Id,
                    Remark = $"冲回倒扣记录 {orig.BackflushNo}",
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                });
            }

            await db.Updateable(originals)
                .UpdateColumns(x => new { x.IsReversed, x.Status, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            await db.Insertable(revLogList).ExecuteCommandAsync(ct);

            // 若关联差异盘点计划仍处于草稿状态，自动关闭以免留存无效差异计划
            var linkedPlanIds = originals
                .Where(o => o.VarianceStocktakePlanId is > 0)
                .Select(o => o.VarianceStocktakePlanId!.Value)
                .Distinct()
                .ToList();

            if (linkedPlanIds.Count > 0 && db.DbMaintenance.IsAnyTable(StocktakeTables.PlanHeader, false))
            {
                await db.Updateable<WmsStkPlanHeader>()
                    .SetColumns(p => new WmsStkPlanHeader
                    {
                        DocStatus = DocStatuses.Closed,
                        ClosedBy = userId,
                        ClosedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        Remark = "倒扣料已冲回，自动关闭关联差异盘点计划"
                    })
                    .Where(p => p.TenantId == tenantId && !p.IsDeleted && linkedPlanIds.Contains(p.Id) && p.DocStatus == DocStatuses.Draft)
                    .ExecuteCommandAsync(ct);
            }

            return revLogList;
        }, ct);

        foreach (var woUpdate in pendingWoUpdates)
        {
            await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
        }

        return await MapLogDtosAsync(tenantId, reversalLogs, ct);
    }

    public async Task<PagedResult<BackflushLogDto>> GetBackflushLogsAsync(
        BackflushLogQuery query,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesBackflushLog>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted);

        if (MesMaterialHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(l => allowedWhIds.Contains(l.WarehouseId));
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(l => l.WorkOrderId == woId);
        }

        if (query.OperationId is > 0)
        {
            var opId = query.OperationId.Value;
            q = q.Where(l => l.OperationId == opId);
        }

        if (query.ReportId is > 0)
        {
            var repId = query.ReportId.Value;
            q = q.Where(l => l.ReportId == repId);
        }

        if (query.MaterialId is > 0)
        {
            var matId = query.MaterialId.Value;
            q = q.Where(l => l.MaterialId == matId);
        }

        if (!string.IsNullOrWhiteSpace(query.TriggerType))
        {
            var tt = MesBackflushTriggerTypes.Normalize(query.TriggerType);
            q = q.Where(l => l.TriggerType == tt);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var st = query.Status.Trim().ToLowerInvariant();
            q = q.Where(l => l.Status == st);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(l => l.BackflushNo.Contains(kw) || l.WoNo.Contains(kw));
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(l => l.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapLogDtosAsync(tenantId, rows, ct);
        return new PagedResult<BackflushLogDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    // ==================== 内部辅助 ====================

    private static List<long> BuildCandidateWarehouses(
        long? requestWarehouseId,
        long? lineSideWarehouseId,
        long? defaultWarehouseId)
    {
        var result = new List<long>(3);
        void AddIfPositive(long? id)
        {
            if (id is > 0 && !result.Contains(id.Value))
            {
                result.Add(id.Value);
            }
        }

        AddIfPositive(requestWarehouseId);
        AddIfPositive(lineSideWarehouseId);
        AddIfPositive(defaultWarehouseId);
        return result;
    }

    private async Task<string> ResolveNegativePolicyAsync(
        long materialId,
        long? warehouseId,
        CancellationToken ct)
    {
        var ctx = new ParamResolveContext(
            MaterialId: materialId,
            WarehouseId: warehouseId is > 0 ? warehouseId : null);

        try
        {
            var raw = await paramResolver.GetRawAsync(MesMaterialParamKeys.BackflushNegativePolicy, ctx, ct);
            return MesBackflushPolicies.Normalize(raw);
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return MesBackflushPolicies.Block;
        }
    }

    private async Task<long> TryResolveDefaultLocationAsync(
        long tenantId,
        long warehouseId,
        long? preferredLocationId,
        CancellationToken ct)
    {
        if (preferredLocationId is > 0)
        {
            var preferred = await db.Queryable<MdLocation>()
                .Where(l => l.Id == preferredLocationId.Value && l.WarehouseId == warehouseId && l.TenantId == tenantId && !l.IsDeleted)
                .FirstAsync(ct);
            if (preferred is not null)
            {
                return preferred.Id;
            }
        }

        var firstLoc = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouseId && l.TenantId == tenantId && !l.IsDeleted)
            .OrderByDescending(l => l.IsDefault)
            .OrderBy(l => l.Id)
            .FirstAsync(ct);

        return firstLoc?.Id ?? 0L;
    }

    private async Task<string> NextBackflushNoAsync(long tenantId, CancellationToken ct)
        => await serialNumberGenerator.NextAsync(
            tenantId,
            MesMaterialNumberRules.Backflush,
            async (candidate, token) => await db.Queryable<MesBackflushLog>()
                .AnyAsync(l => l.TenantId == tenantId && !l.IsDeleted && l.BackflushNo == candidate, token),
            MesMaterialNumberRules.DefaultBackflushPattern,
            ct);

    private async Task<long> CreateVarianceStocktakePlanAsync(
        long tenantId,
        MesWorkOrder wo,
        long warehouseId,
        IReadOnlyList<PlannedDeduction> shortages,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var planId = SnowFlakeSingle.Instance.NextId();
        var planNo = await serialNumberGenerator.NextAsync(
            tenantId,
            StocktakeNumberRules.Plan,
            async (candidate, token) => await db.Queryable<WmsStkPlanHeader>()
                .AnyAsync(p => p.TenantId == tenantId && !p.IsDeleted && p.DocNo == candidate, token),
            StocktakeNumberRules.DefaultPlanPattern,
            ct);

        var locationIds = shortages.Select(s => s.TargetLocationId).Where(id => id > 0).Distinct().ToList();

        var header = new WmsStkPlanHeader
        {
            Id = planId,
            TenantId = tenantId,
            OrgId = wo.OrgId > 0 ? wo.OrgId : (currentUser.OrgId ?? 0),
            DocNo = planNo,
            DocType = StocktakeDocTypes.Plan,
            DocStatus = DocStatuses.Draft,
            Progress = DocProgresses.NotStarted,
            NoSource = false,
            Version = 1,
            WarehouseId = warehouseId,
            Scope = StocktakeScopes.Partial,
            FreezeEnabled = false,
            LocationIdsJson = locationIds.Count > 0 ? JsonSerializer.Serialize(locationIds, AdminJsonOptions.Default) : null,
            PlanDate = now.Date,
            SourceDocNo = wo.WoNo,
            Remark = $"工单 {wo.WoNo} 倒扣料库存不足差异自动生成盘点计划",
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };
        await db.Insertable(header).ExecuteCommandAsync(ct);

        var lines = new List<WmsStkPlanLine>(shortages.Count);
        var sort = 1;
        foreach (var item in shortages)
        {
            lines.Add(new WmsStkPlanLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = header.OrgId,
                HeaderId = planId,
                Sort = sort++,
                Version = 1,
                Progress = DocProgresses.NotStarted,
                MaterialId = item.Material.Id,
                UomId = item.WoMat.UomId > 0 ? item.WoMat.UomId : item.Material.StockUomId,
                Qty = item.ShortageQty,
                BookQty = 0m,
                DiffQty = -item.ShortageQty,
                WarehouseId = warehouseId,
                LocationId = item.TargetLocationId > 0 ? item.TargetLocationId : null,
                LotNo = string.Empty,
                SourcePage = "mes_work_order",
                SourceId = wo.Id,
                SourceLineId = item.WoMat.Id,
                Remark = $"倒扣短缺差异 {item.ShortageQty:0.####}",
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            });
        }

        await db.Insertable(lines).ExecuteCommandAsync(ct);
        return planId;
    }

    private async Task<List<BackflushLogDto>> MapLogDtosAsync(
        long tenantId,
        IReadOnlyList<MesBackflushLog> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Where(id => id > 0).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Where(id => id > 0).Distinct().ToList();
        var planIds = rows.Where(r => r.VarianceStocktakePlanId is > 0).Select(r => r.VarianceStocktakePlanId!.Value).Distinct().ToList();

        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>().Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id)
            : new Dictionary<long, MdMaterial>();
        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>().Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();
        var locMap = locIds.Count > 0
            ? (await db.Queryable<MdLocation>().Where(l => l.TenantId == tenantId && !l.IsDeleted && locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id)
            : new Dictionary<long, MdLocation>();

        var planNoMap = planIds.Count > 0 && db.DbMaintenance.IsAnyTable(StocktakeTables.PlanHeader, false)
            ? (await db.Queryable<WmsStkPlanHeader>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && planIds.Contains(p.Id))
                .Select(p => new { p.Id, p.DocNo })
                .ToListAsync(ct))
                .ToDictionary(p => p.Id, p => p.DocNo)
            : new Dictionary<long, string>();

        return rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId, out var mat);
            whMap.TryGetValue(r.WarehouseId, out var wh);
            locMap.TryGetValue(r.LocationId, out var loc);
            var planNo = r.VarianceStocktakePlanId is > 0 && planNoMap.TryGetValue(r.VarianceStocktakePlanId.Value, out var pn) ? pn : null;

            return new BackflushLogDto
            {
                Id = r.Id,
                BackflushNo = r.BackflushNo,
                WorkOrderId = r.WorkOrderId,
                WoNo = r.WoNo,
                OperationId = r.OperationId,
                ReportId = r.ReportId,
                TriggerType = r.TriggerType,
                ProducedQty = r.ProducedQty,
                WoMaterialId = r.WoMaterialId,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = r.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LotNo = r.LotNo,
                ExpectedQty = r.ExpectedQty,
                DeductedQty = r.DeductedQty,
                ShortageQty = r.ShortageQty,
                PostingId = r.PostingId,
                VarianceStocktakePlanId = r.VarianceStocktakePlanId,
                VarianceStocktakePlanNo = planNo,
                Status = r.Status,
                IsReversed = r.IsReversed,
                ReversalOfId = r.ReversalOfId,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt
            };
        }).ToList();
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
