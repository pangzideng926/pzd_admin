using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Picking.Services;

/// <summary>
/// 波次管理（<c>wms_wave</c>）核心服务实现（S1 B1-04）。
/// 支持手工合并建波、按路线/承运商自动分组建波、波次释放（合并/分单拣货）、波次拆分与波次回退。
/// </summary>
public sealed class WaveService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    IPickingService pickingService,
    IInventoryReservationService reservationService,
    ISerialNumberGenerator serialNumberGenerator,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IWaveService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record ResolvedWaveSource(
        string SourcePage,
        long SourceId,
        string SourceNo,
        long WarehouseId,
        string? RouteCode,
        string? Carrier,
        decimal TotalQty);

    public async Task<PagedResult<WaveSummaryDto>> GetPageAsync(
        WavePageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim();
        var groupBy = string.IsNullOrWhiteSpace(query.GroupBy) ? null : WaveGroupByModes.Normalize(query.GroupBy);
        var keyword = query.Keyword?.Trim();

        var q = db.Queryable<WmsWave>()
            .WhereIF(hasWhScope, w => allowedWhIds.Contains(w.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, w => w.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(status is not null, w => w.Status == status!)
            .WhereIF(groupBy is not null, w => w.GroupBy == groupBy!)
            .WhereIF(!string.IsNullOrEmpty(keyword), w =>
                w.WaveNo.Contains(keyword!)
                || (w.RouteCode != null && w.RouteCode.Contains(keyword!))
                || (w.Carrier != null && w.Carrier.Contains(keyword!))
                || (w.Remark != null && w.Remark.Contains(keyword!)))
            .OrderByDescending(w => w.CreatedAt)
            .OrderByDescending(w => w.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var summaries = await MapWaveSummariesAsync(rows, ct);

        return new PagedResult<WaveSummaryDto>
        {
            Items = summaries,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<WaveDetailDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var wave = await db.Queryable<WmsWave>().Where(w => w.Id == id).FirstAsync(ct)
            ?? throw new BizException($"波次 {id} 不存在", 404, 404);

        EnsureWarehouseAccess(wave.WarehouseId);
        return await BuildWaveDetailAsync(wave, ct);
    }

    public async Task<WaveDetailDto> CreateAsync(CreateWaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Orders is not { Count: > 0 })
        {
            throw new BizException("创建波次必须至少包含一张来源单据", 422, 422);
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var resolved = await ResolveAndValidateSourcesAsync(request.WarehouseId, request.Orders, ct);
            var warehouseId = resolved[0].WarehouseId;
            EnsureWarehouseAccess(warehouseId);

            var groupBy = WaveGroupByModes.Normalize(request.GroupBy);
            var routeCode = !string.IsNullOrWhiteSpace(request.RouteCode)
                ? request.RouteCode.Trim()
                : resolved.Select(r => r.RouteCode).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            var carrier = !string.IsNullOrWhiteSpace(request.Carrier)
                ? request.Carrier.Trim()
                : resolved.Select(r => r.Carrier).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

            var wave = await InsertWaveWithOrdersAsync(
                warehouseId,
                groupBy,
                routeCode,
                carrier,
                WavePickStrategies.Normalize(request.PickStrategy),
                request.Remark,
                resolved,
                ct);

            return await BuildWaveDetailAsync(wave, ct);
        }, ct);
    }

    public async Task<IReadOnlyList<WaveDetailDto>> AutoGroupAsync(
        AutoGroupWaveRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.WarehouseId <= 0)
        {
            throw new BizException("按路线或承运商自动分组创建波次必须指定仓库", 422, 422);
        }

        EnsureWarehouseAccess(request.WarehouseId);
        var groupBy = WaveGroupByModes.Normalize(request.GroupBy);
        if (groupBy is not (WaveGroupByModes.Route or WaveGroupByModes.Carrier))
        {
            throw new BizException("自动分组仅支持按 route（路线）或 carrier（承运商）分组", 422, 422);
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var inputs = request.Orders;
            if (inputs.Count == 0)
            {
                // 若未显式传入订单列表，自动拉取当前仓库已审核未成波的销售发货单与销售订单
                inputs = await LoadUnwavedAuditedSourcesAsync(request.WarehouseId, ct);
            }

            if (inputs.Count == 0)
            {
                throw new BizException("当前仓库没有可分组的已审核来源单据", 422, 422);
            }

            var resolved = await ResolveAndValidateSourcesAsync(request.WarehouseId, inputs, ct);
            var groups = groupBy == WaveGroupByModes.Route
                ? resolved.GroupBy(r => string.IsNullOrWhiteSpace(r.RouteCode) ? "DEFAULT_ROUTE" : r.RouteCode!, StringComparer.OrdinalIgnoreCase)
                : resolved.GroupBy(r => string.IsNullOrWhiteSpace(r.Carrier) ? "DEFAULT_CARRIER" : r.Carrier!, StringComparer.OrdinalIgnoreCase);

            var result = new List<WaveDetailDto>();
            foreach (var grp in groups)
            {
                var grpItems = grp.ToList();
                var routeCode = groupBy == WaveGroupByModes.Route ? grp.Key : grpItems.Select(x => x.RouteCode).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                var carrier = groupBy == WaveGroupByModes.Carrier ? grp.Key : grpItems.Select(x => x.Carrier).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

                var wave = await InsertWaveWithOrdersAsync(
                    request.WarehouseId,
                    groupBy,
                    routeCode,
                    carrier,
                    WavePickStrategies.Normalize(request.PickStrategy),
                    request.Remark,
                    grpItems,
                    ct);

                result.Add(await BuildWaveDetailAsync(wave, ct));
            }

            return (IReadOnlyList<WaveDetailDto>)result;
        }, ct);
    }

    public async Task<WaveDetailDto> ReleaseAsync(
        long id,
        ReleaseWaveRequest? request = null,
        CancellationToken ct = default)
    {
        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.Wave, [id], ct);
            var wave = await db.Queryable<WmsWave>().Where(w => w.Id == id).FirstAsync(ct)
                ?? throw new BizException($"波次 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(wave.WarehouseId);

            if (!string.Equals(wave.Status, WaveStatuses.Draft, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"波次当前状态为「{wave.Status}」，仅草稿状态允许释放", 422, 422);
            }

            var orders = await db.Queryable<WmsWaveOrder>()
                .Where(o => o.WaveId == id && o.Status == WaveOrderStatuses.Active)
                .OrderBy(o => o.Id)
                .ToListAsync(ct);

            if (orders.Count == 0)
            {
                throw new BizException("波次下没有有效来源单据，无法释放", 422, 422);
            }

            var strategy = WavePickStrategies.Normalize(request?.PickStrategy ?? wave.PickStrategy);
            if (strategy == WavePickStrategies.Merge)
            {
                var sources = orders.Select(o => (o.SourcePage, o.SourceId)).ToList();
                await pickingService.CreateForWaveAsync(
                    wave.Id,
                    wave.WarehouseId,
                    sources,
                    request?.AssigneeUserId,
                    autoRelease: true,
                    remark: $"波次 {wave.WaveNo} 合并拣货单",
                    ct);
            }
            else
            {
                foreach (var order in orders)
                {
                    await pickingService.CreateForWaveAsync(
                        wave.Id,
                        wave.WarehouseId,
                        [(order.SourcePage, order.SourceId)],
                        request?.AssigneeUserId,
                        autoRelease: true,
                        remark: $"波次 {wave.WaveNo} 分单拣货（{order.SourceNo}）",
                        ct);
                }
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            foreach (var order in orders)
            {
                order.Status = WaveOrderStatuses.Released;
                order.UpdatedBy = userId;
                order.UpdatedAt = now;
                await db.Updateable(order)
                    .UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            wave.PickStrategy = strategy;
            wave.Status = WaveStatuses.Released;
            wave.ReleasedAt = now;
            wave.UpdatedBy = userId;
            wave.UpdatedAt = now;
            await db.Updateable(wave)
                .UpdateColumns(x => new { x.PickStrategy, x.Status, x.ReleasedAt, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<WaveDetailDto> SplitAsync(
        long id,
        SplitWaveRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OrderIds is not { Count: > 0 })
        {
            throw new BizException("必须指定要拆分的来源单据 ID", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();
        long newWaveId = 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.Wave, [id], ct);
            var wave = await db.Queryable<WmsWave>().Where(w => w.Id == id).FirstAsync(ct)
                ?? throw new BizException($"波次 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(wave.WarehouseId);

            if (wave.Status is WaveStatuses.Completed or WaveStatuses.Cancelled)
            {
                throw new BizException($"波次当前状态为「{wave.Status}」，不允许拆分", 422, 422);
            }

            var orders = await db.Queryable<WmsWaveOrder>()
                .Where(o => o.WaveId == id && (o.Status == WaveOrderStatuses.Active || o.Status == WaveOrderStatuses.Released))
                .OrderBy(o => o.Id)
                .ToListAsync(ct);

            var targetIdSet = request.OrderIds.Where(x => x > 0).ToHashSet();
            var toSplit = orders
                .Where(o => targetIdSet.Contains(o.Id) || targetIdSet.Contains(o.SourceId))
                .ToList();

            if (toSplit.Count == 0)
            {
                throw new BizException("未匹配到波次内可拆分的单据", 422, 422);
            }
            if (toSplit.Count >= orders.Count)
            {
                throw new BizException("不能将波次全部单据拆出，至少保留 1 张单据", 422, 422);
            }

            var splitSourcePairs = toSplit.Select(o => (o.SourcePage, o.SourceId)).ToHashSet();

            // 校验关联拣货单是否已开始拣货
            var wavePickLists = await db.Queryable<WmsPickList>()
                .Where(p => p.WaveId == id && p.Status != PickListStatuses.Cancelled)
                .ToListAsync(ct);

            var pickIds = wavePickLists.Select(p => p.Id).ToList();
            var pickLines = pickIds.Count > 0
                ? await db.Queryable<WmsPickListLine>()
                    .Where(l => pickIds.Contains(l.PickListId) && l.Status != PickListLineStatuses.Cancelled)
                    .ToListAsync(ct)
                : [];

            var pickById = wavePickLists.ToDictionary(p => p.Id);
            foreach (var pl in pickLines)
            {
                if (pl.SourcePage is null || pl.SourceId is null) continue;
                if (!splitSourcePairs.Contains((pl.SourcePage, pl.SourceId.Value))) continue;

                var pick = pickById[pl.PickListId];
                if (pick.Status is PickListStatuses.Picking or PickListStatuses.Picked or PickListStatuses.Packed
                    || pl.PickedQty > 0m
                    || pl.ShortQty > 0m)
                {
                    throw new BizException($"单据 {pl.SourceNo ?? pl.SourceId.ToString()} 所属拣货单已开始拣货，不允许拆分", 422, 422);
                }
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;

            // 若原波次已释放，清理被拆出单据对应的拣货单/拣货行及由拣货单新建的预留
            if (wavePickLists.Count > 0)
            {
                foreach (var pick in wavePickLists)
                {
                    var linesOfPick = pickLines.Where(l => l.PickListId == pick.Id).ToList();
                    var removedLines = linesOfPick
                        .Where(l => l.SourcePage is not null && l.SourceId is not null
                                    && splitSourcePairs.Contains((l.SourcePage, l.SourceId.Value)))
                        .ToList();

                    if (removedLines.Count == 0) continue;

                    // 释放被移出拣货行自身新建的预留
                    foreach (var rl in removedLines.Where(l => l.ReservationOwnedByPick && l.ReservationId is > 0))
                    {
                        var res = await db.Queryable<InvReservation>().Where(r => r.Id == rl.ReservationId!.Value).FirstAsync(ct);
                        if (res is not null
                            && string.Equals(res.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                            && res.RemainingQty > 0m)
                        {
                            await reservationService.ReleaseByIdAsync(res.Id, res.RemainingQty, $"波次 {wave.WaveNo} 拆分释放预留", ct);
                        }
                    }

                    if (removedLines.Count == linesOfPick.Count)
                    {
                        // 分单拣货单整单取消
                        foreach (var rl in removedLines)
                        {
                            rl.Status = PickListLineStatuses.Cancelled;
                            rl.UpdatedBy = userId;
                            rl.UpdatedAt = now;
                            await db.Updateable(rl).UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt }).ExecuteCommandAsync(ct);
                        }
                        pick.Status = PickListStatuses.Cancelled;
                        pick.CancelledAt = now;
                        pick.UpdatedBy = userId;
                        pick.UpdatedAt = now;
                        await db.Updateable(pick).UpdateColumns(x => new { x.Status, x.CancelledAt, x.UpdatedBy, x.UpdatedAt }).ExecuteCommandAsync(ct);
                    }
                    else
                    {
                        // 合并拣货单：仅取消拆出明细行并重算剩余行 PickSeq 与计划总数
                        var removedIds = removedLines.Select(x => x.Id).ToHashSet();
                        foreach (var rl in removedLines)
                        {
                            rl.Status = PickListLineStatuses.Cancelled;
                            rl.UpdatedBy = userId;
                            rl.UpdatedAt = now;
                            await db.Updateable(rl).UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt }).ExecuteCommandAsync(ct);
                        }

                        var keptLines = linesOfPick
                            .Where(l => !removedIds.Contains(l.Id))
                            .OrderBy(l => l.PickSeq)
                            .ToList();
                        for (var i = 0; i < keptLines.Count; i++)
                        {
                            keptLines[i].PickSeq = i + 1;
                            keptLines[i].UpdatedBy = userId;
                            keptLines[i].UpdatedAt = now;
                            await db.Updateable(keptLines[i]).UpdateColumns(x => new { x.PickSeq, x.UpdatedBy, x.UpdatedAt }).ExecuteCommandAsync(ct);
                        }

                        pick.TotalPlanQty = keptLines.Sum(l => l.PlanQty);
                        pick.UpdatedBy = userId;
                        pick.UpdatedAt = now;
                        await db.Updateable(pick).UpdateColumns(x => new { x.TotalPlanQty, x.UpdatedBy, x.UpdatedAt }).ExecuteCommandAsync(ct);
                    }
                }
            }

            // 标记原波次单据为 SplitOut，并创建新波次（Draft 状态）
            var splitIds = toSplit.Select(o => o.Id).ToHashSet();
            foreach (var oldOrd in toSplit)
            {
                oldOrd.Status = WaveOrderStatuses.SplitOut;
                oldOrd.UpdatedBy = userId;
                oldOrd.UpdatedAt = now;
                await db.Updateable(oldOrd)
                    .UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            var remainingOrders = orders.Where(o => !splitIds.Contains(o.Id)).ToList();
            wave.OrderCount = remainingOrders.Count;
            wave.TotalQty = remainingOrders.Sum(o => o.TotalQty);
            wave.UpdatedBy = userId;
            wave.UpdatedAt = now;
            await db.Updateable(wave)
                .UpdateColumns(x => new { x.OrderCount, x.TotalQty, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            var newSources = toSplit.Select(o => new ResolvedWaveSource(
                o.SourcePage,
                o.SourceId,
                o.SourceNo,
                wave.WarehouseId,
                o.RouteCode,
                o.Carrier,
                o.TotalQty)).ToList();

            var newWave = await InsertWaveWithOrdersAsync(
                wave.WarehouseId,
                wave.GroupBy,
                toSplit.Select(o => o.RouteCode).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? wave.RouteCode,
                toSplit.Select(o => o.Carrier).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? wave.Carrier,
                wave.PickStrategy,
                string.IsNullOrWhiteSpace(request.Remark) ? $"从波次 {wave.WaveNo} 拆分" : request.Remark.Trim(),
                newSources,
                ct);
            newWaveId = newWave.Id;
        }, ct);

        return await GetByIdAsync(newWaveId, ct);
    }

    public async Task<WaveDetailDto> RollbackAsync(
        long id,
        RollbackWaveRequest? request = null,
        CancellationToken ct = default)
    {
        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PickingTables.Wave, [id], ct);
            var wave = await db.Queryable<WmsWave>().Where(w => w.Id == id).FirstAsync(ct)
                ?? throw new BizException($"波次 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(wave.WarehouseId);

            if (string.Equals(wave.Status, WaveStatuses.Completed, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("波次已完成，禁止回退", 422, 422);
            }

            var targetStatus = string.Equals(request?.TargetStatus?.Trim(), WaveStatuses.Cancelled, StringComparison.OrdinalIgnoreCase)
                ? WaveStatuses.Cancelled
                : WaveStatuses.Draft;

            var pickLists = await db.Queryable<WmsPickList>()
                .Where(p => p.WaveId == id && p.Status != PickListStatuses.Cancelled)
                .ToListAsync(ct);

            foreach (var pick in pickLists)
            {
                if (pick.Status is PickListStatuses.Picking or PickListStatuses.Picked or PickListStatuses.Packed
                    || pick.TotalPickedQty > 0m
                    || pick.TotalShortQty > 0m)
                {
                    throw new BizException($"关联拣货单 {pick.PickNo} 已发生实际拣货作业，拒绝回退", 422, 422);
                }

                var hasShortageOrPack = await db.Queryable<WmsPickShortage>().Where(s => s.PickListId == pick.Id).AnyAsync(ct)
                                        || await db.Queryable<WmsPackRecord>().Where(p => p.PickListId == pick.Id).AnyAsync(ct);
                if (hasShortageOrPack)
                {
                    throw new BizException($"关联拣货单 {pick.PickNo} 已有缺货或打包记录，拒绝回退", 422, 422);
                }
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;

            // 取消全部关联未拣货拣货单并释放由拣货单新建的预留
            foreach (var pick in pickLists)
            {
                await pickingService.CancelAsync(
                    pick.Id,
                    new CancelPickListRequest { Reason = request?.Reason ?? $"波次 {wave.WaveNo} 回退" },
                    ct);
            }

            var waveOrders = await db.Queryable<WmsWaveOrder>()
                .Where(o => o.WaveId == id && o.Status != WaveOrderStatuses.SplitOut)
                .ToListAsync(ct);

            var nextOrderStatus = targetStatus == WaveStatuses.Cancelled
                ? WaveOrderStatuses.Cancelled
                : WaveOrderStatuses.Active;

            foreach (var ord in waveOrders)
            {
                ord.Status = nextOrderStatus;
                ord.UpdatedBy = userId;
                ord.UpdatedAt = now;
                await db.Updateable(ord).UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt }).ExecuteCommandAsync(ct);
            }

            wave.Status = targetStatus;
            if (targetStatus == WaveStatuses.Draft)
            {
                wave.ReleasedAt = null;
            }
            else
            {
                wave.CancelledAt = now;
            }
            if (!string.IsNullOrWhiteSpace(request?.Reason))
            {
                wave.Remark = string.IsNullOrWhiteSpace(wave.Remark)
                    ? $"回退：{request.Reason.Trim()}"
                    : $"{wave.Remark}；回退：{request.Reason.Trim()}";
            }
            wave.UpdatedBy = userId;
            wave.UpdatedAt = now;

            await db.Updateable(wave)
                .UpdateColumns(x => new { x.Status, x.ReleasedAt, x.CancelledAt, x.Remark, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public Task<WaveDetailDto> CancelAsync(long id, string? reason = null, CancellationToken ct = default)
        => RollbackAsync(id, new RollbackWaveRequest { TargetStatus = WaveStatuses.Cancelled, Reason = reason }, ct);

    private async Task<List<WaveSourceOrderInput>> LoadUnwavedAuditedSourcesAsync(long warehouseId, CancellationToken ct)
    {
        var wavedOrderPairs = (await db.Queryable<WmsWaveOrder>()
                .Where(o => o.Status == WaveOrderStatuses.Active || o.Status == WaveOrderStatuses.Released)
                .Select(o => new { o.SourcePage, o.SourceId })
                .ToListAsync(ct))
            .Select(x => (x.SourcePage.ToLowerInvariant(), x.SourceId))
            .ToHashSet();

        var result = new List<WaveSourceOrderInput>();

        var deliveries = await db.Queryable<WmsSalDeliveryHeader>()
            .Where(h => h.WarehouseId == warehouseId && h.DocStatus == DocStatuses.Audited)
            .OrderBy(h => h.Id)
            .ToListAsync(ct);

        foreach (var d in deliveries)
        {
            if (wavedOrderPairs.Contains((SalesDocTypes.Delivery, d.Id))) continue;
            result.Add(new WaveSourceOrderInput
            {
                SourcePage = SalesDocTypes.Delivery,
                SourceId = d.Id,
                Carrier = d.Carrier
            });
        }

        var orders = await db.Queryable<WmsSalOrderHeader>()
            .Where(h => h.WarehouseId == warehouseId && h.DocStatus == DocStatuses.Audited && h.Progress != DocProgresses.Completed)
            .OrderBy(h => h.Id)
            .ToListAsync(ct);

        foreach (var o in orders)
        {
            if (wavedOrderPairs.Contains((SalesDocTypes.Order, o.Id))) continue;
            result.Add(new WaveSourceOrderInput
            {
                SourcePage = SalesDocTypes.Order,
                SourceId = o.Id
            });
        }

        return result;
    }

    private async Task<List<ResolvedWaveSource>> ResolveAndValidateSourcesAsync(
        long? explicitWarehouseId,
        IReadOnlyList<WaveSourceOrderInput> inputs,
        CancellationToken ct)
    {
        var resolved = new List<ResolvedWaveSource>(inputs.Count);
        var seen = new HashSet<(string, long)>();
        long? whId = explicitWarehouseId is > 0 ? explicitWarehouseId : null;

        var activeWaveOrders = (await db.Queryable<WmsWaveOrder>()
                .Where(o => o.Status == WaveOrderStatuses.Active || o.Status == WaveOrderStatuses.Released)
                .Select(o => new { o.SourcePage, o.SourceId })
                .ToListAsync(ct))
            .Select(x => (x.SourcePage.ToLowerInvariant(), x.SourceId))
            .ToHashSet();

        foreach (var inp in inputs)
        {
            var srcPage = string.IsNullOrWhiteSpace(inp.SourcePage)
                ? SalesDocTypes.Order
                : inp.SourcePage.Trim().ToLowerInvariant();
            if (inp.SourceId <= 0)
            {
                throw new BizException("来源单据 ID 无效", 422, 422);
            }
            if (!seen.Add((srcPage, inp.SourceId)))
            {
                throw new BizException("波次中存在重复的来源单据", 422, 422);
            }
            if (activeWaveOrders.Contains((srcPage, inp.SourceId)))
            {
                throw new BizException($"来源单据 {srcPage}:{inp.SourceId} 已加入其他有效波次，不可重复加入", 422, 422);
            }

            if (srcPage == SalesDocTypes.Order)
            {
                var h = await db.Queryable<WmsSalOrderHeader>().Where(x => x.Id == inp.SourceId).FirstAsync(ct)
                    ?? throw new BizException($"销售订单 {inp.SourceId} 不存在", 404, 404);
                if (h.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"销售订单 {h.DocNo} 未处于已审核状态，不允许加入波次", 422, 422);
                }
                var lines = await db.Queryable<WmsSalOrderLine>().Where(l => l.HeaderId == h.Id).ToListAsync(ct);
                var docWh = h.WarehouseId ?? lines.Select(l => l.WarehouseId).FirstOrDefault(x => x is > 0) ?? 0;
                if (docWh <= 0)
                {
                    throw new BizException($"销售订单 {h.DocNo} 未指定仓库", 422, 422);
                }
                whId ??= docWh;
                if (whId.Value != docWh)
                {
                    throw new BizException("同一波次不允许合并不同仓库的单据", 422, 422);
                }

                var qty = lines.Sum(l => Math.Max(0m, l.Qty - l.ExecutedQty));
                if (qty <= 0m)
                {
                    throw new BizException($"销售订单 {h.DocNo} 待发数量为 0", 422, 422);
                }

                resolved.Add(new ResolvedWaveSource(
                    SalesDocTypes.Order,
                    h.Id,
                    h.DocNo,
                    docWh,
                    string.IsNullOrWhiteSpace(inp.RouteCode) ? null : inp.RouteCode.Trim(),
                    string.IsNullOrWhiteSpace(inp.Carrier) ? null : inp.Carrier.Trim(),
                    qty));
            }
            else if (srcPage == SalesDocTypes.Delivery)
            {
                var h = await db.Queryable<WmsSalDeliveryHeader>().Where(x => x.Id == inp.SourceId).FirstAsync(ct)
                    ?? throw new BizException($"销售发货单 {inp.SourceId} 不存在", 404, 404);
                if (h.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"销售发货单 {h.DocNo} 未处于已审核状态，不允许加入波次", 422, 422);
                }
                var lines = await db.Queryable<WmsSalDeliveryLine>().Where(l => l.HeaderId == h.Id).ToListAsync(ct);
                var docWh = h.WarehouseId ?? lines.Select(l => l.WarehouseId).FirstOrDefault(x => x is > 0) ?? 0;
                if (docWh <= 0)
                {
                    throw new BizException($"销售发货单 {h.DocNo} 未指定仓库", 422, 422);
                }
                whId ??= docWh;
                if (whId.Value != docWh)
                {
                    throw new BizException("同一波次不允许合并不同仓库的单据", 422, 422);
                }

                var qty = lines.Sum(l => l.Qty);
                if (qty <= 0m)
                {
                    throw new BizException($"销售发货单 {h.DocNo} 明细数量为 0", 422, 422);
                }

                resolved.Add(new ResolvedWaveSource(
                    SalesDocTypes.Delivery,
                    h.Id,
                    h.DocNo,
                    docWh,
                    string.IsNullOrWhiteSpace(inp.RouteCode) ? null : inp.RouteCode.Trim(),
                    string.IsNullOrWhiteSpace(inp.Carrier) ? h.Carrier : inp.Carrier.Trim(),
                    qty));
            }
            else
            {
                throw new BizException($"波次暂不支持来源单据类型 '{srcPage}'", 422, 422);
            }
        }

        return resolved;
    }

    private async Task<WmsWave> InsertWaveWithOrdersAsync(
        long warehouseId,
        string groupBy,
        string? routeCode,
        string? carrier,
        string pickStrategy,
        string? remark,
        IReadOnlyList<ResolvedWaveSource> sources,
        CancellationToken ct)
    {
        var (tenantId, userId) = ResolveActor();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var waveNo = await serialNumberGenerator.NextAsync(
            tenantId,
            PickingNumberRules.Wave,
            (no, c) => db.Queryable<WmsWave>().Where(w => w.WaveNo == no).AnyAsync(c),
            PickingNumberRules.DefaultWavePattern,
            ct);

        var wh = await db.Queryable<MdWarehouse>().Where(w => w.Id == warehouseId).FirstAsync(ct);
        var waveId = SnowFlakeSingle.Instance.NextId();

        var wave = new WmsWave
        {
            Id = waveId,
            TenantId = tenantId,
            OrgId = wh?.OrgId ?? 0,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            WaveNo = waveNo,
            WarehouseId = warehouseId,
            GroupBy = groupBy,
            RouteCode = routeCode,
            Carrier = carrier,
            Status = WaveStatuses.Draft,
            OrderCount = sources.Count,
            TotalQty = sources.Sum(s => s.TotalQty),
            PickStrategy = pickStrategy,
            Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim()
        };

        var orderEntities = sources.Select(s => new WmsWaveOrder
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            WaveId = waveId,
            SourcePage = s.SourcePage,
            SourceId = s.SourceId,
            SourceNo = s.SourceNo,
            RouteCode = s.RouteCode,
            Carrier = s.Carrier,
            TotalQty = s.TotalQty,
            Status = WaveOrderStatuses.Active
        }).ToList();

        await db.Insertable(wave).ExecuteCommandAsync(ct);
        await db.Insertable(orderEntities).ExecuteCommandAsync(ct);

        return wave;
    }

    private async Task<IReadOnlyList<WaveSummaryDto>> MapWaveSummariesAsync(
        IReadOnlyList<WmsWave> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0) return [];

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id);

        return rows.Select(r =>
        {
            whMap.TryGetValue(r.WarehouseId, out var wh);
            return new WaveSummaryDto
            {
                Id = r.Id,
                WaveNo = r.WaveNo,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                GroupBy = r.GroupBy,
                RouteCode = r.RouteCode,
                Carrier = r.Carrier,
                Status = r.Status,
                OrderCount = r.OrderCount,
                TotalQty = r.TotalQty,
                PickStrategy = r.PickStrategy,
                ReleasedAt = r.ReleasedAt,
                CompletedAt = r.CompletedAt,
                CancelledAt = r.CancelledAt,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt
            };
        }).ToList();
    }

    private async Task<WaveDetailDto> BuildWaveDetailAsync(WmsWave wave, CancellationToken ct)
    {
        var summary = (await MapWaveSummariesAsync([wave], ct))[0];

        var orders = await db.Queryable<WmsWaveOrder>()
            .Where(o => o.WaveId == wave.Id)
            .OrderBy(o => o.Id)
            .ToListAsync(ct);

        var picks = await pickingService.GetPageAsync(
            new PickListPageQuery { WaveId = wave.Id, Page = 1, PageSize = 100 },
            ct);

        return new WaveDetailDto
        {
            Id = summary.Id,
            WaveNo = summary.WaveNo,
            WarehouseId = summary.WarehouseId,
            WarehouseCode = summary.WarehouseCode,
            WarehouseName = summary.WarehouseName,
            GroupBy = summary.GroupBy,
            RouteCode = summary.RouteCode,
            Carrier = summary.Carrier,
            Status = summary.Status,
            OrderCount = summary.OrderCount,
            TotalQty = summary.TotalQty,
            PickStrategy = summary.PickStrategy,
            ReleasedAt = summary.ReleasedAt,
            CompletedAt = summary.CompletedAt,
            CancelledAt = summary.CancelledAt,
            Remark = summary.Remark,
            CreatedAt = summary.CreatedAt,
            Orders = orders.Select(o => new WaveOrderDto
            {
                Id = o.Id,
                WaveId = o.WaveId,
                SourcePage = o.SourcePage,
                SourceId = o.SourceId,
                SourceNo = o.SourceNo,
                RouteCode = o.RouteCode,
                Carrier = o.Carrier,
                TotalQty = o.TotalQty,
                Status = o.Status
            }).ToList(),
            PickLists = picks.Items
        };
    }

    private bool TryGetRestrictedWarehouses(out IReadOnlyList<long> allowedWarehouseIds)
    {
        if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses)
        {
            allowedWarehouseIds = dataScopeContext.Current.AllowedWarehouseIds;
            return true;
        }

        allowedWarehouseIds = [];
        return false;
    }

    private void EnsureWarehouseAccess(long warehouseId)
    {
        if (TryGetRestrictedWarehouses(out _) && !dataScopeContext!.Current.HasWarehouseAccess(warehouseId))
        {
            throw new BizException("当前用户无权操作所选仓库的波次", 403, 403);
        }
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);
}
