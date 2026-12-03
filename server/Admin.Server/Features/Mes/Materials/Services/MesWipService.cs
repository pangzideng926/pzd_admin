using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Services;

/// <summary>
/// 在制品（WIP）数量账、投入产出汇总与平衡对账服务实现（B4-04）。
/// 严格维护 <c>WipQty = IssuedQty - ReturnedQty + BackflushQty - ConsumedByCompletionQty - ScrapQty</c>。
/// </summary>
public sealed class MesWipService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IMesWipService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<WipBalanceDto> RecordWipMoveAsync(
        RecordWipMoveRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.WorkOrderId <= 0 || request.MaterialId <= 0)
        {
            throw new BizException("工单 ID 与物料 ID 不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (!MesWipMoveTypes.IsValid(request.MoveType))
        {
            throw new BizException($"无效的 WIP 变动类型 '{request.MoveType}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.Qty <= 0m)
        {
            throw new BizException("WIP 变动数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var moveType = MesWipMoveTypes.Normalize(request.MoveType);
        var qty = Math.Round(request.Qty, 6, MidpointRounding.AwayFromZero);

        var (balance, wo) = await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var workOrder = await db.Queryable<MesWorkOrder>()
                .Where(w => w.Id == request.WorkOrderId && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            var lineSideWhId = request.LineSideWarehouseId is > 0
                ? request.LineSideWarehouseId.Value
                : (workOrder.LineSideWarehouseId ?? 0);

            var bal = await db.Queryable<MesWipBalance>()
                .Where(b => b.TenantId == tenantId
                            && !b.IsDeleted
                            && b.WorkOrderId == workOrder.Id
                            && b.MaterialId == request.MaterialId
                            && b.LineSideWarehouseId == lineSideWhId)
                .FirstAsync(ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var userId = currentUser.UserId ?? 0;

            var isNew = bal is null;
            if (bal is null)
            {
                var uomId = request.UomId is > 0
                    ? request.UomId.Value
                    : await db.Queryable<MdMaterial>()
                        .Where(m => m.Id == request.MaterialId && m.TenantId == tenantId && !m.IsDeleted)
                        .Select(m => m.StockUomId)
                        .FirstAsync(ct);

                bal = new MesWipBalance
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = workOrder.OrgId > 0 ? workOrder.OrgId : (currentUser.OrgId ?? 0),
                    WorkOrderId = workOrder.Id,
                    WoNo = workOrder.WoNo,
                    MaterialId = request.MaterialId,
                    UomId = uomId,
                    LineSideWarehouseId = lineSideWhId,
                    Version = 1,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                };
            }

            decimal wipDelta;
            switch (moveType)
            {
                case MesWipMoveTypes.Issue:
                case MesWipMoveTypes.Supplement:
                    bal.IssuedQty += qty;
                    wipDelta = qty;
                    break;
                case MesWipMoveTypes.IssueReversal:
                    bal.IssuedQty -= qty;
                    wipDelta = -qty;
                    break;
                case MesWipMoveTypes.Return:
                    bal.ReturnedQty += qty;
                    wipDelta = -qty;
                    break;
                case MesWipMoveTypes.ReturnReversal:
                    bal.ReturnedQty -= qty;
                    wipDelta = qty;
                    break;
                case MesWipMoveTypes.Backflush:
                    bal.BackflushQty += qty;
                    wipDelta = qty;
                    break;
                case MesWipMoveTypes.BackflushReversal:
                    bal.BackflushQty -= qty;
                    wipDelta = -qty;
                    break;
                case MesWipMoveTypes.Completion:
                    bal.ConsumedByCompletionQty += qty;
                    wipDelta = -qty;
                    break;
                case MesWipMoveTypes.CompletionReversal:
                    bal.ConsumedByCompletionQty -= qty;
                    wipDelta = qty;
                    break;
                case MesWipMoveTypes.Scrap:
                    bal.ScrapQty += qty;
                    wipDelta = -qty;
                    break;
                case MesWipMoveTypes.ScrapReversal:
                    bal.ScrapQty -= qty;
                    wipDelta = qty;
                    break;
                default:
                    throw new BizException($"不支持的 WIP 变动类型 '{moveType}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            bal.WipQty = ComputeExpectedWipQty(bal);

            if (bal.IssuedQty < 0m
                || bal.ReturnedQty < 0m
                || bal.BackflushQty < 0m
                || bal.ConsumedByCompletionQty < 0m
                || bal.ScrapQty < 0m
                || bal.WipQty < 0m)
            {
                throw new BizException(
                    $"在制数量守恒校验失败：变动后在制余额或累计数量不能为负数（当前在制 {bal.WipQty:0.####}）",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            bal.UpdatedBy = userId;
            bal.UpdatedAt = now;

            if (isNew)
            {
                await db.Insertable(bal).ExecuteCommandAsync(ct);
            }
            else
            {
                bal.Version += 1;
                await db.Updateable(bal)
                    .UpdateColumns(x => new
                    {
                        x.IssuedQty,
                        x.ReturnedQty,
                        x.BackflushQty,
                        x.ConsumedByCompletionQty,
                        x.ScrapQty,
                        x.WipQty,
                        x.Version,
                        x.UpdatedBy,
                        x.UpdatedAt
                    })
                    .ExecuteCommandAsync(ct);
            }

            var ledger = new MesWipLedger
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = bal.OrgId,
                WipBalanceId = bal.Id,
                WorkOrderId = workOrder.Id,
                WoNo = workOrder.WoNo,
                OperationId = request.OperationId,
                StepSeq = request.StepSeq,
                MaterialId = bal.MaterialId,
                LineSideWarehouseId = bal.LineSideWarehouseId,
                MoveType = moveType,
                QtyDelta = wipDelta,
                WipAfter = bal.WipQty,
                SourcePage = string.IsNullOrWhiteSpace(request.SourcePage) ? "mes_wip" : request.SourcePage.Trim(),
                SourceId = request.SourceId,
                SourceNo = string.IsNullOrWhiteSpace(request.SourceNo) ? null : request.SourceNo.Trim(),
                PostingId = request.PostingId,
                OperatorId = userId,
                OccurredAt = now,
                TraceId = TraceContext.CurrentTraceId,
                Remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim(),
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            };
            await db.Insertable(ledger).ExecuteCommandAsync(ct);

            return (bal, workOrder);
        }, ct);

        var mapped = await MapBalanceDtosAsync(tenantId, [balance], new Dictionary<long, MesWorkOrder> { [wo.Id] = wo }, ct);
        return mapped[0];
    }

    public async Task<WorkOrderWipSummaryDto> GetWorkOrderWipSummaryAsync(
        long workOrderId,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await db.Queryable<MesWorkOrder>()
            .Where(w => w.Id == workOrderId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var balances = await db.Queryable<MesWipBalance>()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.WorkOrderId == wo.Id)
            .OrderBy(b => b.LineSideWarehouseId)
            .OrderBy(b => b.MaterialId)
            .ToListAsync(ct);

        var ledgers = await db.Queryable<MesWipLedger>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.WorkOrderId == wo.Id)
            .ToListAsync(ct);

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && !m.IsDeleted && m.WorkOrderId == wo.Id)
            .ToListAsync(ct);

        var woOps = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && !o.IsDeleted && o.WorkOrderId == wo.Id)
            .OrderBy(o => o.StepSeq)
            .ToListAsync(ct);

        var balanceDtos = await MapBalanceDtosAsync(tenantId, balances, new Dictionary<long, MesWorkOrder> { [wo.Id] = wo }, ct);

        var lineSideGroups = balanceDtos
            .GroupBy(b => new { b.LineSideWarehouseId, Code = b.LineSideWarehouseCode ?? "DEFAULT", Name = b.LineSideWarehouseName ?? "默认/未指定线边仓" })
            .Select(g => new LineSideWipSummaryDto
            {
                LineSideWarehouseId = g.Key.LineSideWarehouseId,
                WarehouseCode = g.Key.Code,
                WarehouseName = g.Key.Name,
                IssuedQty = g.Sum(x => x.IssuedQty),
                ReturnedQty = g.Sum(x => x.ReturnedQty),
                BackflushQty = g.Sum(x => x.BackflushQty),
                ConsumedByCompletionQty = g.Sum(x => x.ConsumedByCompletionQty),
                ScrapQty = g.Sum(x => x.ScrapQty),
                WipQty = g.Sum(x => x.WipQty)
            })
            .ToList();

        var opWip = woOps.Select(o => new OperationWipSummaryDto
        {
            WorkOrderOperationId = o.Id,
            StepSeq = o.StepSeq,
            OperationId = o.OperationId,
            OperationCode = o.OperationCode,
            OperationName = o.OperationName,
            PlanQty = o.PlanQty,
            InQty = o.InQty,
            GoodQty = o.GoodQty,
            NgQty = o.NgQty,
            ScrapQty = o.ScrapQty,
            OperationWipQty = Math.Max(0m, o.InQty - o.GoodQty - o.NgQty - o.ScrapQty),
            Status = o.Status
        }).ToList();

        var totalIssued = balances.Sum(b => b.IssuedQty);
        var totalReturned = balances.Sum(b => b.ReturnedQty);
        var totalBackflush = balances.Sum(b => b.BackflushQty);
        var totalConsumed = balances.Sum(b => b.ConsumedByCompletionQty);
        var totalScrap = balances.Sum(b => b.ScrapQty);
        var totalWip = balances.Sum(b => b.WipQty);

        var ledgerSum = ledgers.Sum(l => l.QtyDelta);
        var woMatIssued = woMats.Sum(m => m.IssuedQty);
        var woMatReturned = woMats.Sum(m => m.ReturnedQty);
        var woMatBackflush = woMats.Sum(m => m.BackflushQty);

        var equationOk = balances.All(b => b.WipQty == ComputeExpectedWipQty(b) && b.WipQty >= 0m);
        var ledgerOk = totalWip == ledgerSum;
        var woMatchOk = totalIssued == woMatIssued && totalReturned == woMatReturned && totalBackflush == woMatBackflush;
        var isBalanced = equationOk && ledgerOk && woMatchOk;

        var mismatchReasons = new List<string>();
        if (!equationOk) mismatchReasons.Add("在制余额行存在公式或负值异常");
        if (!ledgerOk) mismatchReasons.Add($"在制余额合计({totalWip:0.####})与流水净额({ledgerSum:0.####})不一致");
        if (!woMatchOk) mismatchReasons.Add("WIP 累计领/退/倒扣数量与工单用料明细不一致");

        return new WorkOrderWipSummaryDto
        {
            WorkOrderId = wo.Id,
            WoNo = wo.WoNo,
            WorkOrderStatus = wo.Status,
            PlanQty = wo.PlanQty,
            CompletedQty = wo.CompletedQty,
            GoodQty = wo.GoodQty,
            NgQty = wo.NgQty,
            ScrapQty = wo.ScrapQty,
            TotalIssuedQty = totalIssued,
            TotalReturnedQty = totalReturned,
            TotalBackflushQty = totalBackflush,
            TotalConsumedByCompletionQty = totalConsumed,
            TotalScrapQty = totalScrap,
            TotalWipQty = totalWip,
            IsBalanced = isBalanced,
            BalanceCheckMessage = isBalanced ? "投入产出与在制余额完全平衡" : string.Join("；", mismatchReasons),
            LineSideSummary = lineSideGroups,
            OperationWip = opWip,
            MaterialBalances = balanceDtos
        };
    }

    public async Task<PagedResult<WipBalanceDto>> GetWipPageAsync(
        WipQuery query,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesWipBalance>()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted);

        if (MesMaterialHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(b => b.LineSideWarehouseId == 0 || allowedWhIds.Contains(b.LineSideWarehouseId));
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(b => b.WorkOrderId == woId);
        }

        if (query.MaterialId is > 0)
        {
            var matId = query.MaterialId.Value;
            q = q.Where(b => b.MaterialId == matId);
        }

        if (query.LineSideWarehouseId is > 0)
        {
            var whId = query.LineSideWarehouseId.Value;
            q = q.Where(b => b.LineSideWarehouseId == whId);
        }

        if (query.OnlyNonZero)
        {
            q = q.Where(b => b.WipQty > 0m);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            var matchedMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && (m.Code.Contains(kw) || m.Name.Contains(kw)))
                .Select(m => m.Id)
                .ToListAsync(ct);

            q = matchedMatIds.Count > 0
                ? q.Where(b => b.WoNo.Contains(kw) || matchedMatIds.Contains(b.MaterialId))
                : q.Where(b => b.WoNo.Contains(kw));
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(b => b.UpdatedAt)
            .OrderByDescending(b => b.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapBalanceDtosAsync(tenantId, rows, null, ct);
        return new PagedResult<WipBalanceDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<PagedResult<WipLedgerDto>> GetWipLedgersAsync(
        WipLedgerQuery query,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesWipLedger>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted);

        if (MesMaterialHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(l => l.LineSideWarehouseId == 0 || allowedWhIds.Contains(l.LineSideWarehouseId));
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(l => l.WorkOrderId == woId);
        }

        if (query.MaterialId is > 0)
        {
            var matId = query.MaterialId.Value;
            q = q.Where(l => l.MaterialId == matId);
        }

        if (query.LineSideWarehouseId is > 0)
        {
            var whId = query.LineSideWarehouseId.Value;
            q = q.Where(l => l.LineSideWarehouseId == whId);
        }

        if (!string.IsNullOrWhiteSpace(query.MoveType))
        {
            var mt = MesWipMoveTypes.Normalize(query.MoveType);
            q = q.Where(l => l.MoveType == mt);
        }

        if (!string.IsNullOrWhiteSpace(query.SourcePage))
        {
            var sp = query.SourcePage.Trim();
            q = q.Where(l => l.SourcePage == sp);
        }

        if (query.SourceId is > 0)
        {
            var sid = query.SourceId.Value;
            q = q.Where(l => l.SourceId == sid);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(l => l.OccurredAt)
            .OrderByDescending(l => l.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        if (rows.Count == 0)
        {
            return new PagedResult<WipLedgerDto>
            {
                Items = [],
                Total = total.Value,
                Page = page,
                PageSize = pageSize
            };
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.LineSideWarehouseId).Where(id => id > 0).Distinct().ToList();

        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();

        var items = rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId, out var mat);
            whMap.TryGetValue(r.LineSideWarehouseId, out var wh);
            return new WipLedgerDto
            {
                Id = r.Id,
                WipBalanceId = r.WipBalanceId,
                WorkOrderId = r.WorkOrderId,
                WoNo = r.WoNo,
                OperationId = r.OperationId,
                StepSeq = r.StepSeq,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                LineSideWarehouseId = r.LineSideWarehouseId,
                LineSideWarehouseName = wh?.Name,
                MoveType = r.MoveType,
                QtyDelta = r.QtyDelta,
                WipAfter = r.WipAfter,
                SourcePage = r.SourcePage,
                SourceId = r.SourceId,
                SourceNo = r.SourceNo,
                PostingId = r.PostingId,
                OperatorId = r.OperatorId,
                OccurredAt = r.OccurredAt,
                TraceId = r.TraceId,
                Remark = r.Remark
            };
        }).ToList();

        return new PagedResult<WipLedgerDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    private static decimal ComputeExpectedWipQty(MesWipBalance b)
        => Math.Round(
            b.IssuedQty - b.ReturnedQty + b.BackflushQty - b.ConsumedByCompletionQty - b.ScrapQty,
            6,
            MidpointRounding.AwayFromZero);

    private async Task<List<WipBalanceDto>> MapBalanceDtosAsync(
        long tenantId,
        IReadOnlyList<MesWipBalance> rows,
        IReadOnlyDictionary<long, MesWorkOrder>? preloadedWos,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var woIds = rows.Select(r => r.WorkOrderId).Distinct().ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var uomIds = rows.Select(r => r.UomId).Where(id => id > 0).Distinct().ToList();
        var whIds = rows.Select(r => r.LineSideWarehouseId).Where(id => id > 0).Distinct().ToList();

        var woMap = preloadedWos is not null
            ? preloadedWos
            : (await db.Queryable<MesWorkOrder>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();

        return rows.Select(b =>
        {
            woMap.TryGetValue(b.WorkOrderId, out var wo);
            matMap.TryGetValue(b.MaterialId, out var mat);
            uomMap.TryGetValue(b.UomId, out var uom);
            whMap.TryGetValue(b.LineSideWarehouseId, out var wh);
            var expected = ComputeExpectedWipQty(b);

            return new WipBalanceDto
            {
                Id = b.Id,
                WorkOrderId = b.WorkOrderId,
                WoNo = b.WoNo,
                WorkOrderStatus = wo?.Status ?? string.Empty,
                MaterialId = b.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                UomId = b.UomId,
                UomCode = uom?.Code ?? string.Empty,
                UomName = uom?.Name ?? string.Empty,
                LineSideWarehouseId = b.LineSideWarehouseId,
                LineSideWarehouseCode = wh?.Code,
                LineSideWarehouseName = wh?.Name,
                IssuedQty = b.IssuedQty,
                ReturnedQty = b.ReturnedQty,
                BackflushQty = b.BackflushQty,
                ConsumedByCompletionQty = b.ConsumedByCompletionQty,
                ScrapQty = b.ScrapQty,
                WipQty = b.WipQty,
                IsEquationBalanced = b.WipQty == expected && b.WipQty >= 0m,
                UpdatedAt = b.UpdatedAt
            };
        }).ToList();
    }
}
