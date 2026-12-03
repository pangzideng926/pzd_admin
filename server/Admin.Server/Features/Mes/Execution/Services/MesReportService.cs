using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// S5 B5-02 报工流水（开工/完工/反向冲回）、统一通过 <see cref="IMesWorkOrderService.ApplyOperationReportAsync"/> 结算数量、
/// 回调 <see cref="IMesReportHook"/> 与 PDA 工位扫码解析实现。
/// </summary>
public sealed class MesReportService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMesWorkOrderService workOrderService,
    ISerialNumberGenerator serialNumberGenerator,
    IParamResolver paramResolver,
    IEnumerable<IMesReportHook> reportHooks,
    TimeProvider? timeProvider = null) : IMesReportService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly IReadOnlyList<IMesReportHook> _hooks = reportHooks.ToList();

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<PagedResult<MesReportDto>> GetReportsAsync(MesReportQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesReport>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(r => r.ReportNo.Contains(kw)
                             || r.WoNo.Contains(kw)
                             || (r.BarcodeCode != null && r.BarcodeCode.Contains(kw))
                             || (r.DefectReason != null && r.DefectReason.Contains(kw)));
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(r => r.WorkOrderId == woId);
        }

        if (query.WoOperationId is > 0)
        {
            var opId = query.WoOperationId.Value;
            q = q.Where(r => r.WoOperationId == opId);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(r => r.WorkCenterId == wcId);
        }

        if (query.OperatorId is > 0)
        {
            var opUserId = query.OperatorId.Value;
            q = q.Where(r => r.OperatorId == opUserId);
        }

        if (!string.IsNullOrWhiteSpace(query.ActionType))
        {
            if (!MesReportActionTypes.IsValid(query.ActionType))
            {
                throw new BizException($"无效的报工动作类型 '{query.ActionType}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
            var action = MesReportActionTypes.Normalize(query.ActionType);
            q = q.Where(r => r.ActionType == action);
        }

        if (query.IsReversed.HasValue)
        {
            var rev = query.IsReversed.Value;
            q = q.Where(r => r.IsReversed == rev);
        }

        if (query.DateFrom.HasValue)
        {
            var from = query.DateFrom.Value.Date;
            q = q.Where(r => r.OccurredAt >= from);
        }

        if (query.DateTo.HasValue)
        {
            var toExclusive = query.DateTo.Value.Date.AddDays(1);
            q = q.Where(r => r.OccurredAt < toExclusive);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(r => r.OccurredAt)
            .OrderByDescending(r => r.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapReportDtosAsync(tenantId, rows, ct);
        return new PagedResult<MesReportDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<MesReportDto> GetReportByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var entity = await RequireReportAsync(tenantId, id, ct);
        var mapped = await MapReportDtosAsync(tenantId, [entity], ct);
        return mapped[0];
    }

    public async Task<MesReportDto> StartOperationAsync(StartOperationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.StartQty is < 0m)
        {
            throw new BizException("开工数量不能为负数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var idempKey = NormalizeOptional(request.IdempotencyKey);
        if (idempKey is not null)
        {
            var existing = await FindByIdempotencyKeyAsync(tenantId, MesReportActionTypes.Start, idempKey, ct);
            if (existing is not null)
            {
                return await GetReportByIdAsync(existing.Id, ct);
            }
        }

        var (wo, ops, targetOp, dispatch) = await ResolveTargetAsync(
            tenantId,
            request.WorkOrderId,
            request.WoNo,
            request.WoOperationId,
            request.StepSeq,
            request.DispatchId,
            ct);

        ValidateWorkOrderAndOpExecutable(wo, targetOp, "开工");

        await EnsureNoFrozenIpqcAsync(tenantId, wo.Id, wo.MaterialId, ops, targetOp, ct);

        if (!request.AllowParallel && targetOp.PredecessorStepSeq is > 0)
        {
            var predOp = ops.FirstOrDefault(o => o.StepSeq == targetOp.PredecessorStepSeq.Value);
            if (predOp is not null && predOp.GoodQty <= 0m && (predOp.NeedReport || predOp.Status != MesWorkOrderOperationStatuses.Completed))
            {
                throw new BizException(
                    $"前道工序 [{predOp.StepSeq} {predOp.OperationName}] 尚无已完工良品，不允许当前工序开工",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var actorId = currentUser.UserId ?? 0;
        var operatorId = request.OperatorId is > 0 ? request.OperatorId.Value : actorId;
        var workCenterId = request.WorkCenterId ?? dispatch?.WorkCenterId ?? targetOp.WorkCenterId ?? wo.WorkCenterId;

        decimal inQtyDelta;
        if (request.StartQty is > 0m)
        {
            inQtyDelta = Math.Round(request.StartQty.Value, 6, MidpointRounding.AwayFromZero);
        }
        else if (targetOp.InQty <= 0m)
        {
            inQtyDelta = targetOp.PlanQty > 0m ? targetOp.PlanQty : 1m;
        }
        else
        {
            inQtyDelta = 0m;
        }

        await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = wo.Id,
            WorkOrderOperationId = targetOp.Id,
            InQtyDelta = inQtyDelta,
            GoodQtyDelta = 0m,
            NgQtyDelta = 0m,
            ScrapQtyDelta = 0m
        }, ct);

        MesReport? created = null;
        var needCompensate = false;

        try
        {
            await dbLockManager.ExecuteImmediateAsync(db, async () =>
            {
                if (idempKey is not null)
                {
                    var existing = await FindByIdempotencyKeyAsync(tenantId, MesReportActionTypes.Start, idempKey, ct);
                    if (existing is not null)
                    {
                        needCompensate = true;
                        created = existing;
                        return;
                    }
                }

                var reportNo = await NextReportNoAsync(tenantId, ct);
                var report = new MesReport
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    ReportNo = reportNo,
                    WorkOrderId = wo.Id,
                    WoNo = wo.WoNo,
                    WoOperationId = targetOp.Id,
                    StepSeq = targetOp.StepSeq,
                    DispatchId = dispatch?.Id,
                    WorkCenterId = workCenterId,
                    OperatorId = operatorId,
                    ActionType = MesReportActionTypes.Start,
                    GoodQty = 0m,
                    NgQty = 0m,
                    ScrapQty = 0m,
                    WorkMinutes = 0m,
                    IsReversed = false,
                    OccurredAt = now,
                    IdempotencyKey = idempKey,
                    Remark = NormalizeOptional(request.Remark),
                    CreatedBy = actorId,
                    CreatedAt = now,
                    UpdatedBy = actorId,
                    UpdatedAt = now
                };

                await db.Insertable(report).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                await UpdateDispatchesOnStartAsync(tenantId, targetOp.Id, dispatch?.Id, actorId, now, ct);
                created = report;
            }, ct);
        }
        catch
        {
            if (inQtyDelta > 0m)
            {
                await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
                {
                    WorkOrderId = wo.Id,
                    WorkOrderOperationId = targetOp.Id,
                    InQtyDelta = -inQtyDelta,
                    GoodQtyDelta = 0m,
                    NgQtyDelta = 0m,
                    ScrapQtyDelta = 0m
                }, CancellationToken.None);
            }
            throw;
        }

        if (needCompensate && inQtyDelta > 0m)
        {
            await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
            {
                WorkOrderId = wo.Id,
                WorkOrderOperationId = targetOp.Id,
                InQtyDelta = -inQtyDelta,
                GoodQtyDelta = 0m,
                NgQtyDelta = 0m,
                ScrapQtyDelta = 0m
            }, CancellationToken.None);
        }

        return await GetReportByIdAsync(created!.Id, ct);
    }

    public async Task<MesReportDto> CompleteReportAsync(CompleteReportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.GoodQty < 0m || request.NgQty < 0m || request.ScrapQty < 0m)
        {
            throw new BizException("良品数、不良数与报废数均不能为负数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.WorkMinutes < 0m)
        {
            throw new BizException("工时（分钟）不能为负数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var goodQty = Math.Round(request.GoodQty, 6, MidpointRounding.AwayFromZero);
        var ngQty = Math.Round(request.NgQty, 6, MidpointRounding.AwayFromZero);
        var scrapQty = Math.Round(request.ScrapQty, 6, MidpointRounding.AwayFromZero);
        var reportTotal = goodQty + ngQty + scrapQty;
        if (reportTotal <= 0m)
        {
            throw new BizException("完工报工的良品、不良与报废数量之和必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var barcodeCode = NormalizeOptional(request.BarcodeCode);
        if (barcodeCode is { Length: > 64 })
        {
            throw new BizException("条码编码长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var idempKey = NormalizeOptional(request.IdempotencyKey);
        if (idempKey is not null)
        {
            var existing = await FindByIdempotencyKeyAsync(tenantId, MesReportActionTypes.Complete, idempKey, ct);
            if (existing is not null)
            {
                return await GetReportByIdAsync(existing.Id, ct);
            }
        }

        var (wo, ops, targetOp, dispatch) = await ResolveTargetAsync(
            tenantId,
            request.WorkOrderId,
            request.WoNo,
            request.WoOperationId,
            request.StepSeq,
            request.DispatchId,
            ct);

        ValidateWorkOrderAndOpExecutable(wo, targetOp, "完工报工");

        await EnsureNoFrozenIpqcAsync(tenantId, wo.Id, wo.MaterialId, ops, targetOp, ct);

        var nextOpTotal = targetOp.GoodQty + targetOp.NgQty + targetOp.ScrapQty + reportTotal;

        if (!request.AllowParallel && targetOp.PredecessorStepSeq is > 0)
        {
            var predOp = ops.FirstOrDefault(o => o.StepSeq == targetOp.PredecessorStepSeq.Value);
            if (predOp is not null && nextOpTotal > predOp.GoodQty)
            {
                throw new BizException(
                    $"当前工序累计报工数量 ({nextOpTotal:0.####}) 不能超过前道工序 [{predOp.StepSeq} {predOp.OperationName}] 已完工良品数 ({predOp.GoodQty:0.####})",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        var overReportPercent = await ResolveOverReportPercentAsync(wo.MaterialId, ct);
        if (targetOp.PlanQty > 0m)
        {
            var maxAllowed = Math.Round(targetOp.PlanQty * (1m + overReportPercent / 100m), 6, MidpointRounding.AwayFromZero);
            if (nextOpTotal > maxAllowed)
            {
                throw new BizException(
                    $"工序 [{targetOp.StepSeq} {targetOp.OperationName}] 累计报工数量 {nextOpTotal:0.####} 超出计划量上限 {maxAllowed:0.####}",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var actorId = currentUser.UserId ?? 0;
        var operatorId = request.OperatorId is > 0 ? request.OperatorId.Value : actorId;
        var workCenterId = request.WorkCenterId ?? dispatch?.WorkCenterId ?? targetOp.WorkCenterId ?? wo.WorkCenterId;
        var workMinutes = Math.Round(request.WorkMinutes, 2, MidpointRounding.AwayFromZero);
        var defectReason = NormalizeOptional(request.DefectReason);

        // 数量只在一处结算：统一通过 IMesWorkOrderService.ApplyOperationReportAsync 回写工序与工单主表数量
        var updatedWo = await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = wo.Id,
            WorkOrderOperationId = targetOp.Id,
            InQtyDelta = 0m,
            GoodQtyDelta = goodQty,
            NgQtyDelta = ngQty,
            ScrapQtyDelta = scrapQty
        }, ct);

        var updatedOp = updatedWo.Operations.FirstOrDefault(o => o.Id == targetOp.Id);
        var maxStepSeq = ops.Max(o => o.StepSeq);
        MesReport? created = null;
        var needCompensate = false;

        try
        {
            await dbLockManager.ExecuteImmediateAsync(db, async () =>
            {
                if (idempKey is not null)
                {
                    var existing = await FindByIdempotencyKeyAsync(tenantId, MesReportActionTypes.Complete, idempKey, ct);
                    if (existing is not null)
                    {
                        needCompensate = true;
                        created = existing;
                        return;
                    }
                }

                var reportNo = await NextReportNoAsync(tenantId, ct);
                var report = new MesReport
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    ReportNo = reportNo,
                    WorkOrderId = wo.Id,
                    WoNo = wo.WoNo,
                    WoOperationId = targetOp.Id,
                    StepSeq = targetOp.StepSeq,
                    DispatchId = dispatch?.Id,
                    WorkCenterId = workCenterId,
                    OperatorId = operatorId,
                    ActionType = MesReportActionTypes.Complete,
                    GoodQty = goodQty,
                    NgQty = ngQty,
                    ScrapQty = scrapQty,
                    WorkMinutes = workMinutes,
                    BarcodeCode = barcodeCode,
                    DefectReason = defectReason,
                    IsReversed = false,
                    OccurredAt = now,
                    IdempotencyKey = idempKey,
                    Remark = NormalizeOptional(request.Remark),
                    CreatedBy = actorId,
                    CreatedAt = now,
                    UpdatedBy = actorId,
                    UpdatedAt = now
                };

                await db.Insertable(report).EnableDiffLogEvent().ExecuteCommandAsync(ct);

                await UpdateDispatchesOnCompleteAsync(
                    tenantId,
                    targetOp.Id,
                    dispatch?.Id,
                    updatedOp?.Status == MesWorkOrderOperationStatuses.Completed,
                    actorId,
                    now,
                    ct);

                var hookCtx = new MesReportHookContext
                {
                    TenantId = tenantId,
                    ReportId = report.Id,
                    ReportNo = report.ReportNo,
                    WorkOrderId = wo.Id,
                    WoNo = wo.WoNo,
                    WoOperationId = targetOp.Id,
                    StepSeq = targetOp.StepSeq,
                    OperationCode = targetOp.OperationCode,
                    OperationName = targetOp.OperationName,
                    WorkCenterId = workCenterId,
                    DispatchId = dispatch?.Id,
                    OperatorId = operatorId,
                    GoodQty = goodQty,
                    NgQty = ngQty,
                    ScrapQty = scrapQty,
                    WorkMinutes = workMinutes,
                    BarcodeCode = barcodeCode,
                    DefectReason = defectReason,
                    OccurredAt = now,
                    IsFinalOperation = targetOp.StepSeq == maxStepSeq
                };

                foreach (var hook in _hooks)
                {
                    await hook.OnReportCompletedAsync(hookCtx, ct);
                }

                created = report;
            }, ct);
        }
        catch
        {
            await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
            {
                WorkOrderId = wo.Id,
                WorkOrderOperationId = targetOp.Id,
                InQtyDelta = 0m,
                GoodQtyDelta = -goodQty,
                NgQtyDelta = -ngQty,
                ScrapQtyDelta = -scrapQty
            }, CancellationToken.None);
            throw;
        }

        if (needCompensate)
        {
            await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
            {
                WorkOrderId = wo.Id,
                WorkOrderOperationId = targetOp.Id,
                InQtyDelta = 0m,
                GoodQtyDelta = -goodQty,
                NgQtyDelta = -ngQty,
                ScrapQtyDelta = -scrapQty
            }, CancellationToken.None);
        }

        return await GetReportByIdAsync(created!.Id, ct);
    }

    public async Task<MesReportDto> ReverseReportAsync(
        long id,
        ReverseReportRequest? request = null,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var original = await RequireReportAsync(tenantId, id, ct);

        if (original.ActionType != MesReportActionTypes.Complete)
        {
            throw new BizException("仅完工报工记录支持撤销冲回", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (original.IsReversed)
        {
            throw new BizException("该报工记录已撤销冲回，不允许重复撤销", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var wo = await db.Queryable<MesWorkOrder>()
            .Where(w => w.Id == original.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("关联生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderBy(o => o.StepSeq)
            .ToListAsync(ct);

        var targetOp = ops.FirstOrDefault(o => o.Id == original.WoOperationId)
            ?? throw new BizException("关联工单工序不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var remainingGoodAfterReverse = targetOp.GoodQty - original.GoodQty;
        var successorConflict = ops.FirstOrDefault(o =>
            o.PredecessorStepSeq == targetOp.StepSeq
            && (o.GoodQty + o.NgQty + o.ScrapQty) > remainingGoodAfterReverse);

        if (successorConflict is not null)
        {
            throw new BizException(
                $"后道工序 [{successorConflict.StepSeq} {successorConflict.OperationName}] 已有报工数量，请先冲回后道工序报工",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        if (db.DbMaintenance.IsAnyTable("mes_completion_receipt", false))
        {
            var auditedReceipts = await db.Queryable<MesCompletionReceipt>()
                .Where(r => r.TenantId == tenantId
                            && !r.IsDeleted
                            && r.WorkOrderId == wo.Id
                            && r.DocStatus == MesCompletionDocStatuses.Audited)
                .OrderBy(r => r.ReceiptNo)
                .ToListAsync(ct);

            if (auditedReceipts.Count > 0)
            {
                var auditedReceiptQty = auditedReceipts.Sum(r => r.Qty);
                var crNos = string.Join("、", auditedReceipts.Select(r => r.ReceiptNo).Distinct());
                var maxStepSeq = ops.Max(o => o.StepSeq);
                var blocksCompletionQty = remainingGoodAfterReverse < auditedReceiptQty
                    && (targetOp.StepSeq == maxStepSeq || targetOp.GoodQty > 0m);

                var wouldExhaustWip = false;
                if (!blocksCompletionQty
                    && db.DbMaintenance.IsAnyTable("mes_backflush_log", false)
                    && db.DbMaintenance.IsAnyTable("mes_wip_balance", false))
                {
                    var bfLogs = await db.Queryable<MesBackflushLog>()
                        .Where(l => l.TenantId == tenantId
                                    && !l.IsDeleted
                                    && l.WorkOrderId == wo.Id
                                    && l.ReportId == original.Id
                                    && !l.IsReversed
                                    && l.ReversalOfId == null
                                    && l.DeductedQty > 0m)
                        .ToListAsync(ct);

                    if (bfLogs.Count > 0)
                    {
                        var wipBalances = await db.Queryable<MesWipBalance>()
                            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.WorkOrderId == wo.Id)
                            .ToListAsync(ct);

                        foreach (var grp in bfLogs.GroupBy(l => l.MaterialId))
                        {
                            var needReverse = grp.Sum(l => l.DeductedQty);
                            var currentWip = wipBalances.Where(b => b.MaterialId == grp.Key).Sum(b => b.WipQty);
                            if (currentWip < needReverse)
                            {
                                wouldExhaustWip = true;
                                break;
                            }
                        }
                    }
                }

                if (blocksCompletionQty || wouldExhaustWip)
                {
                    throw new BizException(
                        $"工单「{wo.WoNo}」存在已审核完工入库单（{crNos}），请先反审核完工入库单后再冲回报工",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }
            }
        }

        var updatedWo = await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
        {
            WorkOrderId = wo.Id,
            WorkOrderOperationId = targetOp.Id,
            InQtyDelta = 0m,
            GoodQtyDelta = -original.GoodQty,
            NgQtyDelta = -original.NgQty,
            ScrapQtyDelta = -original.ScrapQty
        }, ct);

        var updatedOp = updatedWo.Operations.FirstOrDefault(o => o.Id == targetOp.Id);
        MesReport? reversalRecord = null;

        try
        {
            await dbLockManager.ExecuteImmediateAsync(db, async () =>
            {
                original = await RequireReportAsync(tenantId, id, ct);
                if (original.IsReversed)
                {
                    throw new BizException("该报工记录已撤销冲回，不允许重复撤销", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var actorId = currentUser.UserId ?? 0;

            // 严禁覆盖或清零原记录：仅标记原记录 IsReversed = true，并追加一条负数冲回流水
            original.IsReversed = true;
            original.UpdatedBy = actorId;
            original.UpdatedAt = now;

            await db.Updateable(original)
                .UpdateColumns(r => new { r.IsReversed, r.UpdatedBy, r.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            var reverseNo = await NextReportNoAsync(tenantId, ct);
            var reason = NormalizeOptional(request?.Reason);
            var reversal = new MesReport
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                ReportNo = reverseNo,
                WorkOrderId = original.WorkOrderId,
                WoNo = original.WoNo,
                WoOperationId = original.WoOperationId,
                StepSeq = original.StepSeq,
                DispatchId = original.DispatchId,
                WorkCenterId = original.WorkCenterId,
                OperatorId = actorId > 0 ? actorId : original.OperatorId,
                ActionType = MesReportActionTypes.Reverse,
                GoodQty = -original.GoodQty,
                NgQty = -original.NgQty,
                ScrapQty = -original.ScrapQty,
                WorkMinutes = -original.WorkMinutes,
                BarcodeCode = original.BarcodeCode,
                DefectReason = original.DefectReason,
                IsReversed = false,
                ReversalOfId = original.Id,
                OccurredAt = now,
                Remark = reason ?? $"撤销冲回报工 {original.ReportNo}",
                CreatedBy = actorId,
                CreatedAt = now,
                UpdatedBy = actorId,
                UpdatedAt = now
            };

            await db.Insertable(reversal).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (original.DispatchId is > 0 && updatedOp is not null && updatedOp.Status != MesWorkOrderOperationStatuses.Completed)
            {
                await db.Updateable<MesDispatch>()
                    .SetColumns(d => new MesDispatch
                    {
                        Status = MesDispatchStatuses.InProgress,
                        UpdatedBy = actorId,
                        UpdatedAt = now
                    })
                    .Where(d => d.TenantId == tenantId
                                && d.Id == original.DispatchId.Value
                                && !d.IsDeleted
                                && d.Status == MesDispatchStatuses.Completed)
                    .ExecuteCommandAsync(ct);
            }

            var maxStepSeq = ops.Max(o => o.StepSeq);
            var hookCtx = new MesReportHookContext
            {
                TenantId = tenantId,
                ReportId = reversal.Id,
                ReportNo = reversal.ReportNo,
                WorkOrderId = wo.Id,
                WoNo = wo.WoNo,
                WoOperationId = targetOp.Id,
                StepSeq = targetOp.StepSeq,
                OperationCode = targetOp.OperationCode,
                OperationName = targetOp.OperationName,
                WorkCenterId = original.WorkCenterId,
                DispatchId = original.DispatchId,
                OperatorId = reversal.OperatorId,
                GoodQty = reversal.GoodQty,
                NgQty = reversal.NgQty,
                ScrapQty = reversal.ScrapQty,
                WorkMinutes = reversal.WorkMinutes,
                BarcodeCode = reversal.BarcodeCode,
                DefectReason = reversal.DefectReason,
                OccurredAt = now,
                ReversalOfId = original.Id,
                IsFinalOperation = targetOp.StepSeq == maxStepSeq
            };

            foreach (var hook in _hooks)
            {
                await hook.OnReportReversedAsync(hookCtx, ct);
            }

            reversalRecord = reversal;
        }, ct);
        }
        catch
        {
            await workOrderService.ApplyOperationReportAsync(new ApplyOperationReportRequest
            {
                WorkOrderId = wo.Id,
                WorkOrderOperationId = targetOp.Id,
                InQtyDelta = 0m,
                GoodQtyDelta = original.GoodQty,
                NgQtyDelta = original.NgQty,
                ScrapQtyDelta = original.ScrapQty
            }, CancellationToken.None);
            throw;
        }

        return await GetReportByIdAsync(reversalRecord!.Id, ct);
    }

    public async Task<PdaMesScanWorkOrderDto> ScanWorkOrderForPdaAsync(
        string code,
        long? workCenterId = null,
        int? stepSeq = null,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var raw = code?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new BizException("请输入或扫描工单号、派工单号、工序码或条码", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        MesWorkOrder? wo = null;
        long? preferredOpId = null;
        long? preferredDispatchId = null;
        string matchedBy = "work_order";
        PdaMesMatchedBarcodeDto? matchedBarcode = null;

        // 1) 优先匹配派工单号（DP-...）
        var dispatchMatch = await db.Queryable<MesDispatch>()
            .Where(d => d.TenantId == tenantId && !d.IsDeleted && d.DispatchNo == raw)
            .FirstAsync(ct);

        if (dispatchMatch is not null)
        {
            if (dispatchMatch.Status == MesDispatchStatuses.Cancelled)
            {
                throw new BizException($"派工单 '{raw}' 已取消，无法作业", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == dispatchMatch.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct);
            preferredOpId = dispatchMatch.WoOperationId;
            preferredDispatchId = dispatchMatch.Id;
            matchedBy = "dispatch";
        }

        // 2) 匹配工单号（支持 WO-xxx 或 WO-xxx:10 工序后缀）
        if (wo is null)
        {
            var woNoCandidate = raw;
            int? parsedStep = stepSeq;
            var sepIndex = raw.IndexOf(':');
            if (sepIndex > 0 && sepIndex < raw.Length - 1 && int.TryParse(raw[(sepIndex + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                woNoCandidate = raw[..sepIndex].Trim();
                parsedStep ??= parsed;
            }

            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.WoNo == woNoCandidate)
                .FirstAsync(ct);

            if (wo is not null)
            {
                matchedBy = parsedStep.HasValue && sepIndex > 0 ? "operation" : "work_order";
                stepSeq = parsedStep;
            }
        }

        // 3) 匹配条码（bc_barcode）
        if (wo is null)
        {
            var barcode = await db.Queryable<BcBarcode>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.Code == raw)
                .FirstAsync(ct);

            if (barcode is not null)
            {
                if (barcode.ValidStatus == BarcodeValidStatuses.Void)
                {
                    throw new BizException($"条码 '{raw}' 已作废，请核对标签", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }

                MdMaterial? bMat = barcode.MaterialId is > 0
                    ? await db.Queryable<MdMaterial>().Where(m => m.Id == barcode.MaterialId.Value && m.TenantId == tenantId && !m.IsDeleted).FirstAsync(ct)
                    : null;

                matchedBarcode = new PdaMesMatchedBarcodeDto
                {
                    Code = barcode.Code,
                    Kind = barcode.Kind,
                    MaterialId = barcode.MaterialId,
                    MaterialCode = bMat?.Code,
                    MaterialName = bMat?.Name,
                    LotNo = barcode.LotNo,
                    Qty = barcode.Qty
                };

                if (string.Equals(barcode.SourcePage, "mes_work_order", StringComparison.OrdinalIgnoreCase) && barcode.SourceId is > 0)
                {
                    wo = await db.Queryable<MesWorkOrder>()
                        .Where(w => w.Id == barcode.SourceId.Value && w.TenantId == tenantId && !w.IsDeleted)
                        .FirstAsync(ct);
                }
                else if (barcode.MaterialId is > 0)
                {
                    wo = await db.Queryable<MesWorkOrder>()
                        .Where(w => w.TenantId == tenantId
                                    && !w.IsDeleted
                                    && w.MaterialId == barcode.MaterialId.Value
                                    && (w.Status == MesWorkOrderStatuses.Released || w.Status == MesWorkOrderStatuses.InProgress))
                        .OrderBy(w => w.Priority)
                        .OrderByDescending(w => w.Id)
                        .FirstAsync(ct);
                }

                if (wo is not null)
                {
                    matchedBy = "barcode";
                }
            }
        }

        // 4) 匹配工作中心编码（定位该工作中心当前优先级最高的待作业派工任务）
        if (wo is null)
        {
            var wc = await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.Code == raw)
                .FirstAsync(ct);

            if (wc is not null)
            {
                var wcDispatch = await db.Queryable<MesDispatch>()
                    .Where(d => d.TenantId == tenantId
                                && !d.IsDeleted
                                && d.WorkCenterId == wc.Id
                                && (d.Status == MesDispatchStatuses.Dispatched || d.Status == MesDispatchStatuses.InProgress))
                    .OrderBy(d => d.Priority)
                    .OrderBy(d => d.ScheduledDate)
                    .FirstAsync(ct);

                if (wcDispatch is not null)
                {
                    wo = await db.Queryable<MesWorkOrder>()
                        .Where(w => w.Id == wcDispatch.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
                        .FirstAsync(ct);
                    preferredOpId = wcDispatch.WoOperationId;
                    preferredDispatchId = wcDispatch.Id;
                    matchedBy = "work_center";
                }
            }
        }

        // 5) 匹配工序编码（在已下达/生产中工单中按工作中心优先定位）
        if (wo is null)
        {
            var activeWos = await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId
                            && !w.IsDeleted
                            && (w.Status == MesWorkOrderStatuses.Released || w.Status == MesWorkOrderStatuses.InProgress))
                .OrderBy(w => w.Priority)
                .ToListAsync(ct);

            if (activeWos.Count > 0)
            {
                var activeWoIds = activeWos.Select(w => w.Id).ToList();
                var matchedOpQuery = db.Queryable<MesWorkOrderOperation>()
                    .Where(o => o.TenantId == tenantId
                                && !o.IsDeleted
                                && activeWoIds.Contains(o.WorkOrderId)
                                && o.OperationCode == raw
                                && o.Status != MesWorkOrderOperationStatuses.Completed);
                if (workCenterId is > 0)
                {
                    var wcId = workCenterId.Value;
                    matchedOpQuery = matchedOpQuery.Where(o => o.WorkCenterId == wcId);
                }

                var matchedOp = await matchedOpQuery.OrderBy(o => o.StepSeq).FirstAsync(ct);
                if (matchedOp is not null)
                {
                    wo = activeWos.FirstOrDefault(w => w.Id == matchedOp.WorkOrderId);
                    preferredOpId = matchedOp.Id;
                    matchedBy = "operation";
                }
            }
        }

        if (wo is null)
        {
            throw new BizException($"未找到与 '{raw}' 匹配的工单、派工单、工序或条码", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        if (wo.Status is MesWorkOrderStatuses.Draft or MesWorkOrderStatuses.Cancelled or MesWorkOrderStatuses.Closed)
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，不允许 PDA 工位作业",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderBy(o => o.StepSeq)
            .ToListAsync(ct);

        if (ops.Count == 0)
        {
            throw new BizException($"工单 '{wo.WoNo}' 没有工序明细，无法进行工位作业", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var mat = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == wo.MaterialId && m.TenantId == tenantId && !m.IsDeleted)
            .FirstAsync(ct);
        var uom = wo.UomId > 0
            ? await db.Queryable<MdUom>().Where(u => u.Id == wo.UomId && u.TenantId == tenantId && !u.IsDeleted).FirstAsync(ct)
            : null;

        var opIds = ops.Select(o => o.Id).ToList();
        var activeDispatches = await db.Queryable<MesDispatch>()
            .Where(d => d.TenantId == tenantId
                        && !d.IsDeleted
                        && opIds.Contains(d.WoOperationId)
                        && d.Status != MesDispatchStatuses.Cancelled)
            .OrderBy(d => d.Priority)
            .OrderByDescending(d => d.Id)
            .ToListAsync(ct);

        var dispatchByOp = activeDispatches
            .GroupBy(d => d.WoOperationId)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(d => d.Status != MesDispatchStatuses.Completed) ?? g.First());

        var wcIds = ops.Where(o => o.WorkCenterId is > 0).Select(o => o.WorkCenterId!.Value)
            .Concat(wo.WorkCenterId is > 0 ? [wo.WorkCenterId.Value] : [])
            .Concat(activeDispatches.Select(d => d.WorkCenterId))
            .Distinct()
            .ToList();
        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>().Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        var assigneeIds = activeDispatches.Where(d => d.AssigneeUserId is > 0).Select(d => d.AssigneeUserId!.Value).Distinct().ToList();
        var userMap = assigneeIds.Count > 0
            ? (await db.Queryable<SysUser>().Where(u => u.TenantId == tenantId && !u.IsDeleted && assigneeIds.Contains(u.Id)).ToListAsync(ct))
            .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        if (!preferredOpId.HasValue && stepSeq is > 0)
        {
            preferredOpId = ops.FirstOrDefault(o => o.StepSeq == stepSeq.Value)?.Id;
        }

        if (!preferredOpId.HasValue && workCenterId is > 0)
        {
            preferredOpId = ops.FirstOrDefault(o => o.WorkCenterId == workCenterId.Value && o.Status != MesWorkOrderOperationStatuses.Completed)?.Id;
        }

        preferredOpId ??= ops.FirstOrDefault(o => o.Status == MesWorkOrderOperationStatuses.InProgress)?.Id
            ?? ops.FirstOrDefault(o => o.Status == MesWorkOrderOperationStatuses.Dispatched)?.Id
            ?? ops.FirstOrDefault(o => o.Status != MesWorkOrderOperationStatuses.Completed)?.Id
            ?? ops[0].Id;

        if (!preferredDispatchId.HasValue && preferredOpId.HasValue && dispatchByOp.TryGetValue(preferredOpId.Value, out var matchedDisp))
        {
            preferredDispatchId = matchedDisp.Id;
        }

        MesWorkCenter? woWc = wo.WorkCenterId.HasValue && wcMap.TryGetValue(wo.WorkCenterId.Value, out var ww) ? ww : null;

        return new PdaMesScanWorkOrderDto
        {
            MatchedBy = matchedBy,
            ScannedCode = raw,
            WorkOrder = new PdaMesWorkOrderSummaryDto
            {
                Id = wo.Id,
                WoNo = wo.WoNo,
                MaterialId = wo.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                UomName = uom?.Name ?? string.Empty,
                PlanQty = wo.PlanQty,
                CompletedQty = wo.CompletedQty,
                GoodQty = wo.GoodQty,
                NgQty = wo.NgQty,
                ScrapQty = wo.ScrapQty,
                Status = wo.Status,
                WorkCenterId = wo.WorkCenterId,
                WorkCenterName = woWc?.Name
            },
            SelectedOperationId = preferredOpId,
            SelectedDispatchId = preferredDispatchId,
            MatchedBarcode = matchedBarcode,
            Operations = ops.Select(op =>
            {
                dispatchByOp.TryGetValue(op.Id, out var activeDisp);
                var effWcId = activeDisp?.WorkCenterId ?? op.WorkCenterId ?? wo.WorkCenterId;
                MesWorkCenter? opWc = effWcId.HasValue && wcMap.TryGetValue(effWcId.Value, out var owc) ? owc : null;
                SysUser? assignee = activeDisp?.AssigneeUserId is > 0 && userMap.TryGetValue(activeDisp.AssigneeUserId.Value, out var au) ? au : null;
                var processed = op.GoodQty + op.NgQty + op.ScrapQty;

                return new PdaMesOperationTaskDto
                {
                    WoOperationId = op.Id,
                    StepSeq = op.StepSeq,
                    OperationCode = op.OperationCode,
                    OperationName = op.OperationName,
                    WorkCenterId = effWcId,
                    WorkCenterCode = opWc?.Code,
                    WorkCenterName = opWc?.Name,
                    NeedReport = op.NeedReport,
                    NeedQc = op.NeedQc,
                    QcCheckpointType = op.QcCheckpointType,
                    PredecessorStepSeq = op.PredecessorStepSeq,
                    PlanQty = op.PlanQty,
                    InQty = op.InQty,
                    GoodQty = op.GoodQty,
                    NgQty = op.NgQty,
                    ScrapQty = op.ScrapQty,
                    RemainingQty = Math.Max(0m, op.PlanQty - processed),
                    Status = op.Status,
                    ActiveDispatchId = activeDisp?.Id,
                    ActiveDispatchNo = activeDisp?.DispatchNo,
                    AssigneeUserId = activeDisp?.AssigneeUserId,
                    AssigneeUserName = assignee is null ? null : (string.IsNullOrWhiteSpace(assignee.Name) ? assignee.Account : assignee.Name)
                };
            }).ToList()
        };
    }

    public async Task<IReadOnlyList<PdaMesDefectOptionDto>> GetPdaDefectOptionsAsync(CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var rows = await db.Queryable<QmDefect>()
            .Where(d => d.TenantId == tenantId && !d.IsDeleted && d.Status == MasterDataStatus.Enabled)
            .OrderBy(d => d.Code)
            .ToListAsync(ct);

        return rows.Select(d => new PdaMesDefectOptionDto
        {
            Id = d.Id,
            Code = d.Code,
            Name = d.Name,
            Level = d.Level
        }).ToList();
    }

    // ==================== 内部辅助 ====================

    private async Task<(MesWorkOrder Wo, List<MesWorkOrderOperation> Ops, MesWorkOrderOperation TargetOp, MesDispatch? Dispatch)>
        ResolveTargetAsync(
            long tenantId,
            long? workOrderId,
            string? woNo,
            long? woOperationId,
            int? stepSeq,
            long? dispatchId,
            CancellationToken ct)
    {
        MesDispatch? dispatch = null;
        if (dispatchId is > 0)
        {
            dispatch = await db.Queryable<MesDispatch>()
                .Where(d => d.Id == dispatchId.Value && d.TenantId == tenantId && !d.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的派工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (dispatch.Status == MesDispatchStatuses.Cancelled)
            {
                throw new BizException($"派工单 '{dispatch.DispatchNo}' 已取消，不允许报工", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            workOrderId ??= dispatch.WorkOrderId;
            woOperationId ??= dispatch.WoOperationId;
        }

        MesWorkOrder? wo = null;
        if (workOrderId is > 0)
        {
            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == workOrderId.Value && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct);
        }
        else if (!string.IsNullOrWhiteSpace(woNo))
        {
            var trimmedNo = woNo.Trim();
            wo = await db.Queryable<MesWorkOrder>()
                .Where(w => w.WoNo == trimmedNo && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct);
        }
        else if (woOperationId is > 0)
        {
            var opDirect = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.Id == woOperationId.Value && o.TenantId == tenantId && !o.IsDeleted)
                .FirstAsync(ct);
            if (opDirect is not null)
            {
                wo = await db.Queryable<MesWorkOrder>()
                    .Where(w => w.Id == opDirect.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
                    .FirstAsync(ct);
            }
        }

        if (wo is null)
        {
            throw new BizException("指定的生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderBy(o => o.StepSeq)
            .ToListAsync(ct);

        if (ops.Count == 0)
        {
            throw new BizException($"工单 '{wo.WoNo}' 没有工序明细，无法执行报工", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var targetOp = woOperationId is > 0
            ? ops.FirstOrDefault(o => o.Id == woOperationId.Value)
            : stepSeq is > 0
                ? ops.FirstOrDefault(o => o.StepSeq == stepSeq.Value)
                : ops.Count == 1 ? ops[0] : null;

        if (targetOp is null)
        {
            throw new BizException("未找到指定的工单工序", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        return (wo, ops, targetOp, dispatch);
    }

    private static void ValidateWorkOrderAndOpExecutable(MesWorkOrder wo, MesWorkOrderOperation op, string actionLabel)
    {
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress))
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，不允许{actionLabel}",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        if (op.Status == MesWorkOrderOperationStatuses.Paused)
        {
            throw new BizException(
                $"工序 [{op.StepSeq} {op.OperationName}] 已暂停，不允许{actionLabel}",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        if (op.Status == MesWorkOrderOperationStatuses.Completed)
        {
            throw new BizException(
                $"工序 [{op.StepSeq} {op.OperationName}] 已完工，不允许重复{actionLabel}",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }
    }

    private async Task<decimal> ResolveOverReportPercentAsync(long materialId, CancellationToken ct)
    {
        try
        {
            var val = await paramResolver.GetAsync<decimal>(
                MesExecutionParamKeys.OverReportPercent,
                new ParamResolveContext(MaterialId: materialId),
                ct);
            return Math.Max(0m, val);
        }
        catch (BizException)
        {
            return 0m;
        }
    }

    private async Task UpdateDispatchesOnStartAsync(
        long tenantId,
        long woOperationId,
        long? dispatchId,
        long actorId,
        DateTime now,
        CancellationToken ct)
    {
        var q = db.Updateable<MesDispatch>()
            .SetColumns(d => new MesDispatch
            {
                Status = MesDispatchStatuses.InProgress,
                UpdatedBy = actorId,
                UpdatedAt = now
            });

        if (dispatchId is > 0)
        {
            await q.Where(d => d.TenantId == tenantId
                               && d.Id == dispatchId.Value
                               && !d.IsDeleted
                               && d.Status == MesDispatchStatuses.Dispatched)
                .ExecuteCommandAsync(ct);
        }
        else
        {
            await q.Where(d => d.TenantId == tenantId
                               && d.WoOperationId == woOperationId
                               && !d.IsDeleted
                               && d.Status == MesDispatchStatuses.Dispatched)
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task UpdateDispatchesOnCompleteAsync(
        long tenantId,
        long woOperationId,
        long? dispatchId,
        bool opCompleted,
        long actorId,
        DateTime now,
        CancellationToken ct)
    {
        if (opCompleted)
        {
            await db.Updateable<MesDispatch>()
                .SetColumns(d => new MesDispatch
                {
                    Status = MesDispatchStatuses.Completed,
                    UpdatedBy = actorId,
                    UpdatedAt = now
                })
                .Where(d => d.TenantId == tenantId
                            && d.WoOperationId == woOperationId
                            && !d.IsDeleted
                            && (d.Status == MesDispatchStatuses.Dispatched || d.Status == MesDispatchStatuses.InProgress))
                .ExecuteCommandAsync(ct);
        }
        else if (dispatchId is > 0)
        {
            await db.Updateable<MesDispatch>()
                .SetColumns(d => new MesDispatch
                {
                    Status = MesDispatchStatuses.InProgress,
                    UpdatedBy = actorId,
                    UpdatedAt = now
                })
                .Where(d => d.TenantId == tenantId
                            && d.Id == dispatchId.Value
                            && !d.IsDeleted
                            && d.Status == MesDispatchStatuses.Dispatched)
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task<MesReport?> FindByIdempotencyKeyAsync(
        long tenantId,
        string actionType,
        string idempotencyKey,
        CancellationToken ct)
        => await db.Queryable<MesReport>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.ActionType == actionType
                        && r.IdempotencyKey == idempotencyKey)
            .FirstAsync(ct);

    private async Task<string> NextReportNoAsync(long tenantId, CancellationToken ct)
        => await serialNumberGenerator.NextAsync(
            tenantId,
            MesExecutionNumberRules.Report,
            async (candidate, token) => await db.Queryable<MesReport>()
                .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.ReportNo == candidate, token),
            MesExecutionNumberRules.ReportDefaultPattern,
            ct);

    private async Task<MesReport> RequireReportAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesReport>()
               .Where(r => r.Id == id && r.TenantId == tenantId && !r.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("报工记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task EnsureNoFrozenIpqcAsync(
        long tenantId,
        long workOrderId,
        long materialId,
        IReadOnlyList<MesWorkOrderOperation> ops,
        MesWorkOrderOperation targetOp,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("qm_stage_inspection", false))
        {
            return;
        }

        var relevantOpIds = ops
            .Where(o => o.StepSeq <= targetOp.StepSeq)
            .Select(o => o.Id)
            .ToList();

        var frozen = await db.Queryable<QmStageInspection>()
            .Where(x => x.TenantId == tenantId
                        && !x.IsDeleted
                        && x.WorkOrderId == workOrderId
                        && x.Stage == QmsStages.Ipqc
                        && x.Result == QmsStageInspectResults.Fail
                        && x.IsWipFrozen
                        && !x.WipFreezeReleased
                        && (x.WoOperationId == null || relevantOpIds.Contains(x.WoOperationId.Value)))
            .OrderByDescending(x => x.Id)
            .FirstAsync(ct);

        if (frozen is not null)
        {
            throw new BizException(
                $"工序存在不合格且已冻结在制的 IPQC 检验单「{frozen.InspectNo}」，请先完成不合格评审放行解冻后再作业",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        if (!await IsIpqcGateActiveAsync(tenantId, materialId, ct))
        {
            return;
        }

        var pending = await db.Queryable<QmStageInspection>()
            .Where(x => x.TenantId == tenantId
                        && !x.IsDeleted
                        && x.WorkOrderId == workOrderId
                        && x.Stage == QmsStages.Ipqc
                        && x.Result == QmsStageInspectResults.Pending
                        && (x.WoOperationId == null || relevantOpIds.Contains(x.WoOperationId.Value)))
            .OrderByDescending(x => x.Id)
            .FirstAsync(ct);

        if (pending is not null)
        {
            var msg = pending.WoOperationId == targetOp.Id
                ? $"当前工序存在待判定的 IPQC 检验单「{pending.InspectNo}」，请先完成首检/过程检判定后再继续报工"
                : $"前道工序存在待判定的 IPQC 检验单「{pending.InspectNo}」，请先完成首检/过程检判定后再继续下道工序报工";
            throw new BizException(
                msg,
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }
    }

    private async Task<bool> IsIpqcGateActiveAsync(long tenantId, long materialId, CancellationToken ct)
    {
        var material = materialId > 0
            ? await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && m.Id == materialId && !m.IsDeleted)
                .FirstAsync(ct)
            : null;

        string? treePath = null;
        if (material?.CategoryId is > 0)
        {
            var category = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.TenantId == tenantId && c.Id == material.CategoryId.Value && !c.IsDeleted)
                .FirstAsync(ct);
            treePath = category?.TreePath;
        }

        var paramCtx = new ParamResolveContext(
            MaterialId: materialId > 0 ? materialId : null,
            CategoryAncestorIds: material?.CategoryId is > 0 ? [material.CategoryId.Value] : null,
            CategoryTreePath: treePath);

        try
        {
            var enabled = await paramResolver.GetAsync<bool>(QmsEngineParamKeys.GateIpqcEnabled, paramCtx, ct);
            if (!enabled)
            {
                return false;
            }
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            // 参数未注册时默认开启
        }

        if (materialId > 0 && db.DbMaintenance.IsAnyTable("qm_gate_override", false))
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var overrides = await db.Queryable<QmGateOverride>()
                .Where(o => o.TenantId == tenantId
                            && !o.IsDeleted
                            && o.Status == MasterDataStatus.Enabled
                            && (o.Stage == QmsStages.Ipqc || o.Stage == QmsStages.AllStages)
                            && o.MaterialId == materialId
                            && o.PartnerId == null)
                .ToListAsync(ct);

            var active = overrides
                .Where(o => IsOverrideEffectiveOn(o.EffectiveFrom, o.EffectiveTo, now))
                .OrderByDescending(o => o.Stage == QmsStages.Ipqc)
                .ThenByDescending(o => o.UpdatedAt)
                .FirstOrDefault();

            if (active is { IsBypassed: true })
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsOverrideEffectiveOn(DateTime? from, DateTime? to, DateTime now)
    {
        if (from.HasValue)
        {
            var start = from.Value.TimeOfDay == TimeSpan.Zero ? from.Value.Date : from.Value;
            var target = from.Value.TimeOfDay == TimeSpan.Zero ? now.Date : now;
            if (target < start) return false;
        }

        if (to.HasValue)
        {
            if (to.Value.TimeOfDay == TimeSpan.Zero)
            {
                if (now.Date > to.Value.Date) return false;
            }
            else if (now > to.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<List<MesReportDto>> MapReportDtosAsync(
        long tenantId,
        IReadOnlyList<MesReport> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var woIds = rows.Select(r => r.WorkOrderId).Distinct().ToList();
        var opIds = rows.Select(r => r.WoOperationId).Distinct().ToList();
        var wcIds = rows.Where(r => r.WorkCenterId is > 0).Select(r => r.WorkCenterId!.Value).Distinct().ToList();
        var userIds = rows.Where(r => r.OperatorId > 0).Select(r => r.OperatorId).Distinct().ToList();

        var woMap = (await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIds.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var matIds = woMap.Values.Select(w => w.MaterialId).Distinct().ToList();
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

        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        var userMap = userIds.Count > 0
            ? (await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && userIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, SysUser>();

        return rows.Select(r =>
        {
            woMap.TryGetValue(r.WorkOrderId, out var wo);
            MdMaterial? mat = wo is not null && matMap.TryGetValue(wo.MaterialId, out var m) ? m : null;
            opMap.TryGetValue(r.WoOperationId, out var op);
            MesWorkCenter? wc = r.WorkCenterId.HasValue && wcMap.TryGetValue(r.WorkCenterId.Value, out var w) ? w : null;
            userMap.TryGetValue(r.OperatorId, out var opUser);

            return new MesReportDto
            {
                Id = r.Id,
                ReportNo = r.ReportNo,
                WorkOrderId = r.WorkOrderId,
                WoNo = r.WoNo,
                MaterialId = wo?.MaterialId ?? 0,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WoOperationId = r.WoOperationId,
                StepSeq = r.StepSeq,
                OperationCode = op?.OperationCode ?? string.Empty,
                OperationName = op?.OperationName ?? string.Empty,
                DispatchId = r.DispatchId,
                WorkCenterId = r.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                OperatorId = r.OperatorId,
                OperatorName = opUser is null ? r.OperatorId.ToString(CultureInfo.InvariantCulture) : (string.IsNullOrWhiteSpace(opUser.Name) ? opUser.Account : opUser.Name),
                ActionType = r.ActionType,
                GoodQty = r.GoodQty,
                NgQty = r.NgQty,
                ScrapQty = r.ScrapQty,
                WorkMinutes = r.WorkMinutes,
                BarcodeCode = r.BarcodeCode,
                DefectReason = r.DefectReason,
                IsReversed = r.IsReversed,
                ReversalOfId = r.ReversalOfId,
                OccurredAt = r.OccurredAt,
                IdempotencyKey = r.IdempotencyKey,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt
            };
        }).ToList();
    }
}
