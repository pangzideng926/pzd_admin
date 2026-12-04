using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 统一库存过账内核默认实现（Spec §11.7）：
/// 1. 基于 <c>inv_posting</c> 实现严格幂等重放；
/// 2. 经 <c>IDbLockManager.ExecuteImmediateAsync</c> 开启事务串行化，按维度升序锁定 <c>inv_balance</c> / <c>inv_lock</c> / <c>bc_barcode</c>；
/// 3. 拦截盘点冻结库位及物理停用/冻结仓位（支持盘点调整单 <c>AllowedStocktakeId</c> 豁免）；
/// 4. 严格执行负库存禁令、待核行可用归零、锁定消耗与释放、调拨在途、只追加流水及反向冲销；
/// 5. 同步校验并驱动 <c>IBarcodePostingApplier</c> 与 <c>IContainerService</c> 联动。
/// </summary>
public sealed class InventoryPostingKernel(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    IInventoryFreezeService freezeService,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IBarcodePostingApplier? barcodeApplier = null,
    IContainerService? containerService = null,
    TimeProvider? timeProvider = null) : IInventoryPostingKernel
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PostingBatchResult> PostAsync(PostingBatchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequestShape(request);

        var (tenantId, userId) = ResolveActor();
        var idempotencyKey = request.IdempotencyKey.Trim();

        // 快速路径幂等检查（避免重复请求争用写锁）
        var preReplay = await TryLoadIdempotentReplayAsync(idempotencyKey, ct);
        if (preReplay is not null)
        {
            return preReplay;
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            // 事务锁内二次幂等检查（保证并发同 Key 严格只执行一次）
            var lockedReplay = await TryLoadIdempotentReplayAsync(idempotencyKey, ct);
            if (lockedReplay is not null)
            {
                return lockedReplay;
            }

            var now = request.OccurredAt?.ToUniversalTime() ?? _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var postingId = SnowFlakeSingle.Instance.NextId();

            // 1. 预加载并锁定 Reverse 关联的原过账记录
            var reverseContextMap = await PrepareAndLockReversalsAsync(request.Commands, ct);

            // 2. 收集全部涉及的维度、锁定、在途与条码 ID，按升序加锁防死锁
            var state = await AcquireLocksAndLoadStateAsync(
                tenantId,
                request,
                reverseContextMap,
                ct);

            // 3. 对所有涉及写入的仓库与库位执行盘点冻结及物理仓位可用性校验
            foreach (var (whId, locId) in state.TouchedLocations)
            {
                await freezeService.EnsureNotFrozenAsync(whId, locId, request.AllowedStocktakeId, ct);
            }

            // 4. 逐条执行过账指令
            var commandResults = new List<PostingCommandResult>(request.Commands.Count);
            for (var i = 0; i < request.Commands.Count; i++)
            {
                var cmd = request.Commands[i];
                var cmdResult = await ExecuteCommandAsync(
                    i,
                    postingId,
                    tenantId,
                    userId,
                    now,
                    traceId,
                    request,
                    cmd,
                    state,
                    reverseContextMap,
                    ct);

                commandResults.Add(cmdResult);
            }

            // 5. 统一落库变更
            await PersistStateAsync(state, ct);

            var result = new PostingBatchResult
            {
                PostingId = postingId,
                IdempotencyKey = idempotencyKey,
                Duplicated = false,
                PostedAt = now,
                TraceId = traceId,
                CommandResults = commandResults
            };

            var posting = new InvPosting
            {
                Id = postingId,
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                IdempotencyKey = idempotencyKey,
                SourcePage = request.SourcePage.Trim(),
                SourceId = request.SourceId,
                SourceLineId = request.SourceLineId,
                Action = request.Action.Trim(),
                SeqNo = request.SeqNo,
                CommandsJson = JsonSerializer.Serialize(request.Commands, AdminJsonOptions.Default),
                ResultJson = JsonSerializer.Serialize(result, AdminJsonOptions.Default),
                IsReversed = false,
                ReversedByPostingId = null,
                PostedAt = now,
                TraceId = traceId
            };

            await db.Insertable(posting).ExecuteCommandAsync(ct);

            return result;
        }, ct);
    }

    private async Task<PostingBatchResult?> TryLoadIdempotentReplayAsync(string idempotencyKey, CancellationToken ct)
    {
        var existing = await db.Queryable<InvPosting>()
            .Where(p => p.IdempotencyKey == idempotencyKey)
            .FirstAsync(ct);

        if (existing is null)
        {
            return null;
        }

        var snapshot = JsonSerializer.Deserialize<PostingBatchResult>(existing.ResultJson, AdminJsonOptions.Default)
                       ?? throw new InvalidOperationException($"过账记录 {existing.Id} 的 ResultJson 反序列化失败");

        return snapshot.AsDuplicatedReplay();
    }

    private async Task<Dictionary<long, ReversalContext>> PrepareAndLockReversalsAsync(
        IReadOnlyList<PostingCommand> commands,
        CancellationToken ct)
    {
        var originalPostingIds = commands
            .Where(c => string.Equals(InventoryPostingCommandTypes.Normalize(c.CommandType), InventoryPostingCommandTypes.Reverse, StringComparison.Ordinal))
            .Select(c => c.OriginalPostingId ?? 0)
            .Where(id => id > 0)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        var result = new Dictionary<long, ReversalContext>();
        if (originalPostingIds.Count == 0)
        {
            return result;
        }

        await dbLockManager.LockRowsAsync(db, "inv_posting", originalPostingIds, ct);

        var postings = (await db.Queryable<InvPosting>()
                .Where(p => originalPostingIds.Contains(p.Id))
                .ToListAsync(ct))
            .ToDictionary(p => p.Id);

        foreach (var id in originalPostingIds)
        {
            if (!postings.TryGetValue(id, out var origPosting))
            {
                throw new BizException($"原过账记录 {id} 不存在", 404, 404);
            }

            if (origPosting.IsReversed)
            {
                throw new BizException($"原过账记录 {id} 已冲销，不能重复冲销", 422, 422);
            }

            var origCommands = JsonSerializer.Deserialize<List<PostingCommand>>(origPosting.CommandsJson, AdminJsonOptions.Default) ?? [];
            var origResult = JsonSerializer.Deserialize<PostingBatchResult>(origPosting.ResultJson, AdminJsonOptions.Default)
                             ?? throw new InvalidOperationException($"原过账记录 {id} 结果快照损坏");

            var origLedgers = (await db.Queryable<InvLedger>()
                    .Where(l => l.PostingId == origPosting.Id)
                    .OrderBy(l => l.Id)
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

            result[id] = new ReversalContext(origPosting, origCommands, origResult, origLedgers);
        }

        return result;
    }

    private async Task<KernelExecutionState> AcquireLocksAndLoadStateAsync(
        long tenantId,
        PostingBatchRequest request,
        IReadOnlyDictionary<long, ReversalContext> reversalContexts,
        CancellationToken ct)
    {
        var rawDimensions = new HashSet<InventoryDimensionKey>();
        var touchedLocations = new SortedSet<(long WarehouseId, long LocationId)>();
        var lockIdsToLoad = new HashSet<long>();
        var reservationIdsToLoad = new HashSet<long>();
        var transitIdsToLoad = new HashSet<long>();
        var barcodeIdsToLock = new HashSet<long>();
        var implicitTransitKeys = new List<(InventoryDimensionKey Key, long? SourceId, long? SourceLineId)>();

        void AddDimension(InventoryDimensionKey key)
        {
            var norm = key.Normalize();
            rawDimensions.Add(norm);
            touchedLocations.Add((norm.WarehouseId, norm.LocationId));
        }

        foreach (var cmd in request.Commands)
        {
            var type = InventoryPostingCommandTypes.Normalize(cmd.CommandType);
            switch (type)
            {
                case InventoryPostingCommandTypes.In:
                case InventoryPostingCommandTypes.TransitOut:
                case InventoryPostingCommandTypes.Lock:
                    AddDimension(cmd.Key!);
                    break;

                case InventoryPostingCommandTypes.Out:
                    AddDimension(cmd.Key!);
                    if (cmd.ConsumeReservationId is > 0)
                    {
                        reservationIdsToLoad.Add(cmd.ConsumeReservationId.Value);
                    }
                    break;

                case InventoryPostingCommandTypes.Move:
                    AddDimension(cmd.Key!);
                    AddDimension(cmd.ToKey!);
                    break;

                case InventoryPostingCommandTypes.TransitIn:
                    AddDimension(cmd.Key!);
                    if (cmd.InTransitId.HasValue)
                    {
                        transitIdsToLoad.Add(cmd.InTransitId.Value);
                    }
                    else
                    {
                        implicitTransitKeys.Add((cmd.Key!.Normalize(), request.SourceId, cmd.SourceLineId ?? request.SourceLineId));
                    }
                    break;

                case InventoryPostingCommandTypes.Unlock:
                    if (cmd.LockId.HasValue)
                    {
                        lockIdsToLoad.Add(cmd.LockId.Value);
                    }
                    if (cmd.Key is not null)
                    {
                        AddDimension(cmd.Key);
                    }
                    break;

                case InventoryPostingCommandTypes.Reverse:
                    var rev = reversalContexts[cmd.OriginalPostingId!.Value];
                    foreach (var origLedger in rev.LedgersById.Values)
                    {
                        AddDimension(new InventoryDimensionKey(
                            origLedger.MaterialId,
                            origLedger.WarehouseId,
                            origLedger.LocationId,
                            origLedger.LotNo));
                    }
                    foreach (var origCmd in rev.OriginalCommands)
                    {
                        if (origCmd.Key is not null) AddDimension(origCmd.Key);
                        if (origCmd.ToKey is not null) AddDimension(origCmd.ToKey);
                    }
                    foreach (var origCmdRes in rev.OriginalResult.CommandResults)
                    {
                        if (origCmdRes.LockId.HasValue) lockIdsToLoad.Add(origCmdRes.LockId.Value);
                        foreach (var lid in origCmdRes.AffectedLockIds) lockIdsToLoad.Add(lid);
                        foreach (var c in origCmdRes.ConsumedLocks) lockIdsToLoad.Add(c.LockId);
                        foreach (var cr in origCmdRes.ConsumedReservations) reservationIdsToLoad.Add(cr.ReservationId);
                        if (origCmdRes.InTransitId.HasValue) transitIdsToLoad.Add(origCmdRes.InTransitId.Value);
                        foreach (var snap in origCmdRes.BarcodeSnapshots)
                        {
                            barcodeIdsToLock.Add(snap.OriginalBarcodeId);
                            if (snap.SplitChildBarcodeId.HasValue)
                            {
                                barcodeIdsToLock.Add(snap.SplitChildBarcodeId.Value);
                            }
                        }
                    }
                    break;
            }

            foreach (var spec in cmd.GetEffectiveBarcodes())
            {
                barcodeIdsToLock.Add(spec.BarcodeId);
            }
        }

        // 若 Unlock 仅传 LockId 未传 Key，预先查出对应 InvLock 补齐维度
        if (lockIdsToLoad.Count > 0)
        {
            var preLocks = await db.Queryable<InvLock>()
                .Where(l => lockIdsToLoad.Contains(l.Id))
                .ToListAsync(ct);

            foreach (var lk in preLocks)
            {
                AddDimension(new InventoryDimensionKey(lk.MaterialId, lk.WarehouseId, lk.LocationId, lk.LotNo));
            }
        }

        // 解析隐式 TransitIn 对应的 InvInTransit ID
        foreach (var (key, sourceId, sourceLineId) in implicitTransitKeys)
        {
            var matched = await db.Queryable<InvInTransit>()
                .Where(t => t.MaterialId == key.MaterialId
                         && t.LotNo == key.LotNo
                         && t.ToWarehouseId == key.WarehouseId
                         && (t.Status == InventoryInTransitStatuses.Open || t.Status == InventoryInTransitStatuses.Partial))
                .WhereIF(sourceId.HasValue && sourceId.Value > 0, t => t.SourceId == sourceId!.Value)
                .WhereIF(sourceLineId.HasValue, t => t.SourceLineId == sourceLineId!.Value)
                .OrderBy(t => t.DispatchedAt)
                .OrderBy(t => t.Id)
                .Select(t => t.Id)
                .ToListAsync(ct);

            foreach (var tid in matched)
            {
                transitIdsToLoad.Add(tid);
            }
        }

        // 按维度升序排序，顺序锁定 inv_balance
        var sortedDimensions = rawDimensions.OrderBy(k => k).ToList();
        var balances = new Dictionary<InventoryDimensionKey, InvBalance>();

        if (sortedDimensions.Count > 0)
        {
            var materialIds = sortedDimensions.Select(d => d.MaterialId).Distinct().ToList();
            var whIds = sortedDimensions.Select(d => d.WarehouseId).Distinct().ToList();

            var candidateBalances = await db.Queryable<InvBalance>()
                .Where(b => materialIds.Contains(b.MaterialId) && whIds.Contains(b.WarehouseId))
                .ToListAsync(ct);

            var dimSet = sortedDimensions.ToHashSet();
            var matchedBalances = candidateBalances
                .Where(b => dimSet.Contains(new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo)))
                .OrderBy(b => new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo))
                .ToList();

            if (matchedBalances.Count > 0)
            {
                await dbLockManager.LockRowsAsync(db, "inv_balance", matchedBalances.Select(b => b.Id), ct);

                var lockedIds = matchedBalances.Select(b => b.Id).ToList();
                var reloaded = await db.Queryable<InvBalance>()
                    .Where(b => lockedIds.Contains(b.Id))
                    .ToListAsync(ct);

                foreach (var b in reloaded)
                {
                    var key = new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo);
                    balances[key] = b;
                }
            }

            // 加载涉及维度的有效锁定记录（以及被点名冲销/解锁的锁定记录）并按 ID 升序加锁
            var candidateLocks = await db.Queryable<InvLock>()
                .Where(l => (materialIds.Contains(l.MaterialId)
                             && whIds.Contains(l.WarehouseId)
                             && l.Status != InventoryLockStatuses.Released)
                            || lockIdsToLoad.Contains(l.Id))
                .ToListAsync(ct);

            var matchedLockIds = candidateLocks
                .Where(l => lockIdsToLoad.Contains(l.Id)
                            || dimSet.Contains(new InventoryDimensionKey(l.MaterialId, l.WarehouseId, l.LocationId, l.LotNo)))
                .Select(l => l.Id)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            var locksById = new Dictionary<long, InvLock>();
            if (matchedLockIds.Count > 0)
            {
                await dbLockManager.LockRowsAsync(db, "inv_lock", matchedLockIds, ct);
                var reloadedLocks = await db.Queryable<InvLock>()
                    .Where(l => matchedLockIds.Contains(l.Id))
                    .OrderBy(l => l.LockedAt)
                    .OrderBy(l => l.Id)
                    .ToListAsync(ct);

                foreach (var lk in reloadedLocks)
                {
                    locksById[lk.Id] = lk;
                }
            }

            // 加载涉及维度的有效预留记录（以及被点名冲销/消耗的预留记录）并按 ID 升序加锁
            var reservationsById = new Dictionary<long, InvReservation>();
            if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
            {
                var candidateReservations = await db.Queryable<InvReservation>()
                    .Where(r => (materialIds.Contains(r.MaterialId)
                                 && whIds.Contains(r.WarehouseId)
                                 && r.Status == InventoryReservationStatuses.Active)
                                || reservationIdsToLoad.Contains(r.Id))
                    .ToListAsync(ct);

                var matchedResIds = candidateReservations
                    .Where(r => reservationIdsToLoad.Contains(r.Id)
                                || dimSet.Contains(new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo)))
                    .Select(r => r.Id)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToList();

                if (matchedResIds.Count > 0)
                {
                    await dbLockManager.LockRowsAsync(db, "inv_reservation", matchedResIds, ct);
                    var reloadedRes = await db.Queryable<InvReservation>()
                        .Where(r => matchedResIds.Contains(r.Id))
                        .OrderBy(r => r.ReservedAt)
                        .OrderBy(r => r.Id)
                        .ToListAsync(ct);

                    foreach (var res in reloadedRes)
                    {
                        reservationsById[res.Id] = res;
                    }
                }
            }

            // 锁定涉及的在途记录
            var transitsById = new Dictionary<long, InvInTransit>();
            if (transitIdsToLoad.Count > 0)
            {
                var orderedTransitIds = transitIdsToLoad.OrderBy(id => id).ToList();
                await dbLockManager.LockRowsAsync(db, "inv_in_transit", orderedTransitIds, ct);
                var reloadedTransits = await db.Queryable<InvInTransit>()
                    .Where(t => orderedTransitIds.Contains(t.Id))
                    .OrderBy(t => t.Id)
                    .ToListAsync(ct);

                foreach (var tr in reloadedTransits)
                {
                    transitsById[tr.Id] = tr;
                }
            }

            // 锁定涉及的条码记录
            if (barcodeIdsToLock.Count > 0)
            {
                var orderedBarcodeIds = barcodeIdsToLock.OrderBy(id => id).ToList();
                await dbLockManager.LockRowsAsync(db, "bc_barcode", orderedBarcodeIds, ct);
            }

            return new KernelExecutionState(
                tenantId,
                sortedDimensions,
                touchedLocations,
                balances,
                locksById,
                reservationsById,
                transitsById);
        }

        return new KernelExecutionState(tenantId, sortedDimensions, touchedLocations, balances, [], [], []);
    }

    private async Task<PostingCommandResult> ExecuteCommandAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        IReadOnlyDictionary<long, ReversalContext> reversalContexts,
        CancellationToken ct)
    {
        var cmdType = InventoryPostingCommandTypes.Normalize(cmd.CommandType);
        return cmdType switch
        {
            InventoryPostingCommandTypes.In => await ExecuteInAsync(index, postingId, tenantId, operatorId, now, traceId, batch, cmd, state, ct),
            InventoryPostingCommandTypes.Out => await ExecuteOutAsync(index, postingId, tenantId, operatorId, now, traceId, batch, cmd, state, ct),
            InventoryPostingCommandTypes.Move => await ExecuteMoveAsync(index, postingId, tenantId, operatorId, now, traceId, batch, cmd, state, ct),
            InventoryPostingCommandTypes.TransitOut => await ExecuteTransitOutAsync(index, postingId, tenantId, operatorId, now, traceId, batch, cmd, state, ct),
            InventoryPostingCommandTypes.TransitIn => await ExecuteTransitInAsync(index, postingId, tenantId, operatorId, now, traceId, batch, cmd, state, ct),
            InventoryPostingCommandTypes.Lock => await ExecuteLockAsync(index, tenantId, operatorId, now, batch, cmd, state, ct),
            InventoryPostingCommandTypes.Unlock => await ExecuteUnlockAsync(index, operatorId, now, cmd, state, ct),
            InventoryPostingCommandTypes.Reverse => await ExecuteReverseAsync(index, postingId, tenantId, operatorId, now, traceId, batch, cmd, state, reversalContexts, ct),
            _ => throw new BizException($"不支持的过账指令类型 '{cmd.CommandType}'", 422, 422)
        };
    }

    private async Task<PostingCommandResult> ExecuteInAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        var key = cmd.Key!.Normalize();
        var changeType = RequireValidChangeType(cmd.ChangeType);
        var balance = state.GetOrCreateBalance(key, operatorId, now);

        var hadStockBefore = balance.OnHand > 0m;
        balance.OnHand += cmd.Qty;
        balance.FirstInDate ??= now;
        MergeBalanceExpireDate(balance, cmd.ExpireDate, hadStockBefore);

        long? createdLockId = null;
        if (!string.IsNullOrWhiteSpace(cmd.LockReason))
        {
            var reason = InventoryLockReasons.Normalize(cmd.LockReason);
            balance.Locked += cmd.Qty;

            var lk = new InvLock
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = operatorId,
                CreatedAt = now,
                UpdatedBy = operatorId,
                UpdatedAt = now,
                IsDeleted = false,
                MaterialId = key.MaterialId,
                WarehouseId = key.WarehouseId,
                LocationId = key.LocationId,
                LotNo = key.NormalizedLotNo,
                Qty = cmd.Qty,
                ReleasedQty = 0m,
                Reason = reason,
                DetailReason = NormalizeText(cmd.DetailReason),
                SourcePage = batch.SourcePage.Trim(),
                SourceId = batch.SourceId,
                SourceNo = NormalizeText(batch.SourceNo),
                LockedBy = operatorId,
                LockedAt = now,
                Status = InventoryLockStatuses.Active
            };
            state.AddNewLock(lk);
            createdLockId = lk.Id;
        }

        EnsureBalanceInvariants(balance);
        state.TouchBalance(balance, operatorId, now);

        var ledger = CreateLedger(
            tenantId, postingId, operatorId, now, traceId, batch, cmd, key,
            changeType, InventoryDirections.In, cmd.Qty, balance.OnHand, balance.Locked, null);
        state.NewLedgers.Add(ledger);

        var (barcodeResults, barcodeSnapshots) = await ApplyInboundBarcodesAsync(
            tenantId, operatorId, now, batch, cmd, key, changeType, ledger.Id, state, ct);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.In,
            LedgerIds = [ledger.Id],
            LockId = createdLockId,
            AffectedLockIds = createdLockId.HasValue ? [createdLockId.Value] : [],
            BalanceAfter = balance.OnHand,
            LockedAfter = balance.Locked,
            BarcodeResults = barcodeResults,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteOutAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        var key = cmd.Key!.Normalize();
        var changeType = RequireValidChangeType(cmd.ChangeType);
        var balance = state.TryGetBalance(key);

        var consumedLocks = new List<PostingLockConsumption>();
        var consumedReservations = new List<PostingReservationConsumption>();

        if (cmd.FromLockReasons is { Count: > 0 })
        {
            var allowedReasons = cmd.FromLockReasons
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r =>
                {
                    if (!InventoryLockReasons.IsValid(r))
                    {
                        throw new BizException($"不支持的锁定原因 '{r}'", 422, 422);
                    }
                    return InventoryLockReasons.Normalize(r);
                })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Spec §11.6 混合消耗：先按既有顺序消耗允许动用的锁，不足部分改从自身预留/可用库存出；
            var availableLocks = state.GetActiveLocks(key, allowedReasons);
            var releasable = availableLocks.Sum(l => l.Qty - l.ReleasedQty);
            var currentLocked = balance?.Locked ?? 0m;
            var maxLockUsable = Math.Min(releasable, currentLocked);

            var lockConsume = Math.Min(cmd.Qty, maxLockUsable);
            var availableConsume = cmd.Qty - lockConsume;

            if (balance is null)
            {
                var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                throw new BizException($"{matPrefix}库存不足：可动用锁定 {FormatQty(0m)}，可用 {FormatQty(0m)}", 422, 422);
            }

            decimal reserveConsume = 0m;
            if (availableConsume > 0m)
            {
                // 涉及可用库存消耗时与非锁出库一致：待核维度可用量按 0 拦截；纯锁消耗（R=0）保持不拦截
                if (balance.NeedsCheck)
                {
                    var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                    throw new BizException($"{matPrefix}当前维度库存待核，可用量为 0，请等待一致性核对或盘点调整处理", 422, 422);
                }

                reserveConsume = ConsumeMatchingReservations(
                    cmd, key, balance, availableConsume, operatorId, now, state, consumedReservations);
                var freeAvailableNeed = availableConsume - reserveConsume;

                if (balance.Available < freeAvailableNeed)
                {
                    var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                    throw new BizException($"{matPrefix}库存不足：可动用锁定 {FormatQty(lockConsume)}，可用 {FormatQty(balance.Available + reserveConsume)}", 422, 422);
                }
            }

            var remaining = lockConsume;
            foreach (var lk in availableLocks)
            {
                if (remaining <= 0m) break;
                var lockAvail = lk.Qty - lk.ReleasedQty;
                if (lockAvail <= 0m) continue;

                var take = Math.Min(remaining, lockAvail);
                lk.ReleasedQty += take;
                lk.Status = lk.ReleasedQty >= lk.Qty ? InventoryLockStatuses.Released : InventoryLockStatuses.Partial;
                lk.ReleasedBy = operatorId;
                lk.ReleasedAt = now;
                state.MarkLockModified(lk, operatorId, now);

                consumedLocks.Add(new PostingLockConsumption(lk.Id, take));
                remaining -= take;
            }

            balance.Locked -= lockConsume;
            balance.Reserved -= reserveConsume;
            balance.OnHand -= cmd.Qty;
        }
        else
        {
            if (balance is not null && balance.NeedsCheck)
            {
                var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                throw new BizException($"{matPrefix}当前维度库存待核，可用量为 0，请等待一致性核对或盘点调整处理", 422, 422);
            }

            var matchingRes = FindMatchingReservations(cmd, key, state);
            var maxOwnReserved = balance is null
                ? 0m
                : Math.Min(matchingRes.Sum(r => r.RemainingQty), balance.Reserved);
            var reserveConsume = Math.Min(cmd.Qty, maxOwnReserved);
            var freeAvailableNeed = cmd.Qty - reserveConsume;
            var freeAvailable = balance?.Available ?? 0m;

            if (balance is null || freeAvailable < freeAvailableNeed)
            {
                var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                throw new BizException($"{matPrefix}可用不足，当前可发 {FormatQty(freeAvailable + maxOwnReserved)}", 422, 422);
            }

            if (reserveConsume > 0m)
            {
                ConsumeReservationList(matchingRes, reserveConsume, operatorId, now, state, consumedReservations);
                balance.Reserved -= reserveConsume;
            }

            balance.OnHand -= cmd.Qty;
        }

        EnsureBalanceInvariants(balance);
        state.TouchBalance(balance, operatorId, now);

        var ledger = CreateLedger(
            tenantId, postingId, operatorId, now, traceId, batch, cmd, key,
            changeType, InventoryDirections.Out, cmd.Qty, balance.OnHand, balance.Locked, null);
        state.NewLedgers.Add(ledger);

        var isScrap = cmd.IsScrap || string.Equals(changeType, InventoryChangeTypes.ScrapOutbound, StringComparison.OrdinalIgnoreCase);
        var (barcodeResults, barcodeSnapshots) = await ApplyOutboundBarcodesAsync(
            tenantId,
            operatorId,
            now,
            batch,
            cmd,
            key,
            isScrap ? BarcodePostingActions.ScrapIssue : BarcodePostingActions.Issue,
            toWarehouseId: null,
            toLocationId: null,
            allowPartialSplit: true,
            ledgerIds: [ledger.Id],
            state,
            ct);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.Out,
            LedgerIds = [ledger.Id],
            AffectedLockIds = consumedLocks.Select(c => c.LockId).ToList(),
            BalanceAfter = balance.OnHand,
            LockedAfter = balance.Locked,
            ReservedAfter = balance.Reserved,
            BarcodeResults = barcodeResults,
            ConsumedLocks = consumedLocks,
            ConsumedReservations = consumedReservations,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteMoveAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        var fromKey = cmd.Key!.Normalize();
        var toKey = cmd.ToKey!.Normalize();

        if (fromKey == toKey)
        {
            throw new BizException("移库源维度与目标维度相同，无需移库", 422, 422);
        }

        if (fromKey.MaterialId != toKey.MaterialId || fromKey.LotNo != toKey.LotNo)
        {
            throw new BizException("移库前后物料与批号必须保持一致", 422, 422);
        }

        var (outChangeType, inChangeType) = ResolveMoveChangeTypes(cmd);

        var fromBalance = state.TryGetBalance(fromKey);
        if (fromBalance is not null && fromBalance.NeedsCheck)
        {
            var matPrefix = await FormatMaterialPrefixAsync(fromKey.MaterialId, fromKey.LotNo, ct);
            throw new BizException($"{matPrefix}当前维度库存待核，可用量为 0，请等待一致性核对或盘点调整处理", 422, 422);
        }

        var available = fromBalance?.Available ?? 0m;
        if (fromBalance is null || available < cmd.Qty)
        {
            var matPrefix = await FormatMaterialPrefixAsync(fromKey.MaterialId, fromKey.LotNo, ct);
            throw new BizException($"{matPrefix}可用不足，当前可发 {FormatQty(available)}", 422, 422);
        }

        var toBalance = state.GetOrCreateBalance(toKey, operatorId, now);

        fromBalance.OnHand -= cmd.Qty;
        EnsureBalanceInvariants(fromBalance);
        state.TouchBalance(fromBalance, operatorId, now);

        var toHadStockBefore = toBalance.OnHand > 0m;
        toBalance.OnHand += cmd.Qty;
        toBalance.FirstInDate ??= fromBalance.FirstInDate ?? now;
        MergeBalanceExpireDate(toBalance, cmd.ExpireDate ?? fromBalance.ExpireDate, toHadStockBefore);
        EnsureBalanceInvariants(toBalance);
        state.TouchBalance(toBalance, operatorId, now);

        var outLedger = CreateLedger(
            tenantId, postingId, operatorId, now, traceId, batch, cmd, fromKey,
            outChangeType, InventoryDirections.Out, cmd.Qty, fromBalance.OnHand, fromBalance.Locked, null);
        var inLedger = CreateLedger(
            tenantId, postingId, operatorId, now, traceId, batch, cmd, toKey,
            inChangeType, InventoryDirections.In, cmd.Qty, toBalance.OnHand, toBalance.Locked, null);

        state.NewLedgers.Add(outLedger);
        state.NewLedgers.Add(inLedger);

        var (barcodeResults, barcodeSnapshots) = await ApplyOutboundBarcodesAsync(
            tenantId,
            operatorId,
            now,
            batch,
            cmd,
            fromKey,
            BarcodePostingActions.Move,
            toWarehouseId: toKey.WarehouseId,
            toLocationId: toKey.LocationId,
            allowPartialSplit: false,
            ledgerIds: [outLedger.Id, inLedger.Id],
            state,
            ct);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.Move,
            LedgerIds = [outLedger.Id, inLedger.Id],
            BalanceAfter = toBalance.OnHand,
            LockedAfter = toBalance.Locked,
            BarcodeResults = barcodeResults,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteTransitOutAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        var key = cmd.Key!.Normalize();
        var toWarehouseId = cmd.ToWarehouseId!.Value;
        var changeType = string.IsNullOrWhiteSpace(cmd.ChangeType)
            ? InventoryChangeTypes.TransferOut
            : RequireValidChangeType(cmd.ChangeType);

        var fromBalance = state.TryGetBalance(key);
        if (fromBalance is not null && fromBalance.NeedsCheck)
        {
            var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
            throw new BizException($"{matPrefix}当前维度库存待核，可用量为 0，请等待一致性核对或盘点调整处理", 422, 422);
        }

        var available = fromBalance?.Available ?? 0m;
        if (fromBalance is null || available < cmd.Qty)
        {
            var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
            throw new BizException($"{matPrefix}可用不足，当前可发 {FormatQty(available)}", 422, 422);
        }

        fromBalance.OnHand -= cmd.Qty;
        EnsureBalanceInvariants(fromBalance);
        state.TouchBalance(fromBalance, operatorId, now);

        var ledger = CreateLedger(
            tenantId, postingId, operatorId, now, traceId, batch, cmd, key,
            changeType, InventoryDirections.Out, cmd.Qty, fromBalance.OnHand, fromBalance.Locked, null);
        state.NewLedgers.Add(ledger);

        var (barcodeResults, barcodeSnapshots) = await ApplyOutboundBarcodesAsync(
            tenantId,
            operatorId,
            now,
            batch,
            cmd,
            key,
            BarcodePostingActions.TransferOut,
            toWarehouseId: null,
            toLocationId: null,
            allowPartialSplit: false,
            ledgerIds: [ledger.Id],
            state,
            ct);

        var barcodeIds = barcodeResults.Select(r => r.BarcodeId).ToList();
        var transit = new InvInTransit
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now,
            IsDeleted = false,
            SourcePage = batch.SourcePage.Trim(),
            SourceId = batch.SourceId,
            SourceLineId = cmd.SourceLineId ?? batch.SourceLineId,
            SourceNo = NormalizeText(batch.SourceNo),
            MaterialId = key.MaterialId,
            LotNo = key.NormalizedLotNo,
            FromWarehouseId = key.WarehouseId,
            FromLocationId = key.LocationId,
            ToWarehouseId = toWarehouseId,
            Qty = cmd.Qty,
            ConfirmedQty = 0m,
            BarcodeIdsJson = barcodeIds.Count > 0 ? JsonSerializer.Serialize(barcodeIds, AdminJsonOptions.Default) : null,
            Status = InventoryInTransitStatuses.Open,
            DispatchedAt = now,
            ClosedAt = null,
            TraceId = traceId
        };
        state.AddNewTransit(transit);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.TransitOut,
            LedgerIds = [ledger.Id],
            InTransitId = transit.Id,
            BalanceAfter = fromBalance.OnHand,
            LockedAfter = fromBalance.Locked,
            BarcodeResults = barcodeResults,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteTransitInAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        var key = cmd.Key!.Normalize();
        var changeType = string.IsNullOrWhiteSpace(cmd.ChangeType)
            ? InventoryChangeTypes.TransferIn
            : RequireValidChangeType(cmd.ChangeType);

        InvInTransit transit;
        if (cmd.InTransitId.HasValue)
        {
            transit = state.TryGetTransit(cmd.InTransitId.Value)
                      ?? throw new BizException($"在途记录 {cmd.InTransitId.Value} 不存在", 404, 404);
        }
        else
        {
            transit = state.FindOpenTransit(key.MaterialId, key.NormalizedLotNo, key.WarehouseId, batch.SourceId, cmd.SourceLineId ?? batch.SourceLineId)
                      ?? throw new BizException("未找到匹配的可确认在途记录", 422, 422);
        }

        if (transit.Status is InventoryInTransitStatuses.Closed or InventoryInTransitStatuses.Reversed)
        {
            throw new BizException($"在途记录 {transit.Id} 状态为 '{transit.Status}'，不能再确认调入", 422, 422);
        }

        if (transit.ToWarehouseId != key.WarehouseId || transit.MaterialId != key.MaterialId || transit.LotNo != key.LotNo)
        {
            throw new BizException("调入确认物料、批号或目标仓库与在途记录不一致", 422, 422);
        }

        var unconfirmed = transit.Qty - transit.ConfirmedQty;
        if (cmd.Qty > unconfirmed)
        {
            throw new BizException($"调入数量 {FormatQty(cmd.Qty)} 超出未确认在途数量 {FormatQty(unconfirmed)}", 422, 422);
        }

        transit.ConfirmedQty += cmd.Qty;
        if (transit.ConfirmedQty >= transit.Qty)
        {
            transit.Status = InventoryInTransitStatuses.Closed;
            transit.ClosedAt = now;
        }
        else
        {
            transit.Status = InventoryInTransitStatuses.Partial;
        }
        state.MarkTransitModified(transit, operatorId, now);

        var toBalance = state.GetOrCreateBalance(key, operatorId, now);
        var toHadStockBefore = toBalance.OnHand > 0m;
        toBalance.OnHand += cmd.Qty;
        toBalance.FirstInDate ??= now;
        MergeBalanceExpireDate(toBalance, cmd.ExpireDate, toHadStockBefore);
        EnsureBalanceInvariants(toBalance);
        state.TouchBalance(toBalance, operatorId, now);

        var ledger = CreateLedger(
            tenantId, postingId, operatorId, now, traceId, batch, cmd, key,
            changeType, InventoryDirections.In, cmd.Qty, toBalance.OnHand, toBalance.Locked, null);
        state.NewLedgers.Add(ledger);

        var (barcodeResults, barcodeSnapshots) = await ApplyTransitInBarcodesAsync(
            tenantId, operatorId, now, batch, cmd, key, transit, ledger.Id, state, ct);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.TransitIn,
            LedgerIds = [ledger.Id],
            InTransitId = transit.Id,
            BalanceAfter = toBalance.OnHand,
            LockedAfter = toBalance.Locked,
            BarcodeResults = barcodeResults,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteLockAsync(
        int index,
        long tenantId,
        long operatorId,
        DateTime now,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        var key = cmd.Key!.Normalize();
        var reason = InventoryLockReasons.Normalize(cmd.LockReason);
        var balance = state.TryGetBalance(key);
        var available = balance?.Available ?? 0m;

        if (balance is null || available < cmd.Qty)
        {
            var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
            throw new BizException($"{matPrefix}可用不足，无法锁定：当前可用 {FormatQty(available)}", 422, 422);
        }

        balance.Locked += cmd.Qty;
        EnsureBalanceInvariants(balance);
        state.TouchBalance(balance, operatorId, now);

        var lk = new InvLock
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now,
            IsDeleted = false,
            MaterialId = key.MaterialId,
            WarehouseId = key.WarehouseId,
            LocationId = key.LocationId,
            LotNo = key.NormalizedLotNo,
            Qty = cmd.Qty,
            ReleasedQty = 0m,
            Reason = reason,
            DetailReason = NormalizeText(cmd.DetailReason),
            SourcePage = batch.SourcePage.Trim(),
            SourceId = batch.SourceId,
            SourceNo = NormalizeText(batch.SourceNo),
            LockedBy = operatorId,
            LockedAt = now,
            Status = InventoryLockStatuses.Active
        };
        state.AddNewLock(lk);

        var (barcodeResults, barcodeSnapshots) = await ApplyOptionalQualityInspectBarcodesAsync(
            batch, cmd, key, state, ct);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.Lock,
            LockId = lk.Id,
            AffectedLockIds = [lk.Id],
            BalanceAfter = balance.OnHand,
            LockedAfter = balance.Locked,
            BarcodeResults = barcodeResults,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteUnlockAsync(
        int index,
        long operatorId,
        DateTime now,
        PostingCommand cmd,
        KernelExecutionState state,
        CancellationToken ct)
    {
        List<InvLock> candidates;
        InventoryDimensionKey key;

        if (cmd.LockId.HasValue)
        {
            var lk = state.TryGetLock(cmd.LockId.Value)
                     ?? throw new BizException($"锁定记录 {cmd.LockId.Value} 不存在", 404, 404);

            if (lk.Status == InventoryLockStatuses.Released || lk.Qty <= lk.ReleasedQty)
            {
                throw new BizException($"锁定记录 {lk.Id} 已全部释放", 422, 422);
            }

            key = new InventoryDimensionKey(lk.MaterialId, lk.WarehouseId, lk.LocationId, lk.LotNo);
            if (cmd.Key is not null && cmd.Key.Normalize() != key)
            {
                throw new BizException("解锁维度与指定锁定记录不一致", 422, 422);
            }

            candidates = [lk];
        }
        else
        {
            key = cmd.Key!.Normalize();
            HashSet<string>? reasons = null;
            if (!string.IsNullOrWhiteSpace(cmd.LockReason))
            {
                reasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    InventoryLockReasons.Normalize(cmd.LockReason)
                };
            }
            candidates = state.GetActiveLocks(key, reasons);
        }

        var balance = state.TryGetBalance(key);
        var releasable = candidates.Sum(l => l.Qty - l.ReleasedQty);
        var currentLocked = balance?.Locked ?? 0m;
        var maxUnlockable = Math.Min(releasable, currentLocked);

        if (balance is null || maxUnlockable < cmd.Qty)
        {
            throw new BizException($"锁定数量不足，当前可解锁 {FormatQty(maxUnlockable)}", 422, 422);
        }

        var remaining = cmd.Qty;
        var consumedLocks = new List<PostingLockConsumption>();
        foreach (var lk in candidates)
        {
            if (remaining <= 0m) break;
            var lockAvail = lk.Qty - lk.ReleasedQty;
            if (lockAvail <= 0m) continue;

            var take = Math.Min(remaining, lockAvail);
            lk.ReleasedQty += take;
            lk.Status = lk.ReleasedQty >= lk.Qty ? InventoryLockStatuses.Released : InventoryLockStatuses.Partial;
            lk.ReleasedBy = operatorId;
            lk.ReleasedAt = now;
            if (!string.IsNullOrWhiteSpace(cmd.DetailReason))
            {
                lk.DetailReason = string.IsNullOrWhiteSpace(lk.DetailReason)
                    ? cmd.DetailReason.Trim()
                    : $"{lk.DetailReason}；解锁：{cmd.DetailReason.Trim()}";
            }
            state.MarkLockModified(lk, operatorId, now);

            consumedLocks.Add(new PostingLockConsumption(lk.Id, take));
            remaining -= take;
        }

        balance.Locked -= cmd.Qty;
        EnsureBalanceInvariants(balance);
        state.TouchBalance(balance, operatorId, now);

        var (barcodeResults, barcodeSnapshots) = await ApplyOptionalQualityInspectBarcodesAsync(
            null, cmd, key, state, ct);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.Unlock,
            LockId = consumedLocks.Count == 1 ? consumedLocks[0].LockId : null,
            AffectedLockIds = consumedLocks.Select(c => c.LockId).ToList(),
            BalanceAfter = balance.OnHand,
            LockedAfter = balance.Locked,
            ConsumedLocks = consumedLocks,
            BarcodeResults = barcodeResults,
            BarcodeSnapshots = barcodeSnapshots
        };
    }

    private async Task<PostingCommandResult> ExecuteReverseAsync(
        int index,
        long postingId,
        long tenantId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        KernelExecutionState state,
        IReadOnlyDictionary<long, ReversalContext> reversalContexts,
        CancellationToken ct)
    {
        var origPostingId = cmd.OriginalPostingId!.Value;
        var rev = reversalContexts[origPostingId];
        if (rev.OriginalPosting.IsReversed)
        {
            throw new BizException($"原过账记录 {origPostingId} 已冲销，不能重复冲销", 422, 422);
        }

        var reversalLedgerIds = new List<long>();
        var affectedLockIds = new List<long>();
        var allBarcodeResults = new List<BarcodePostingResult>();
        decimal? lastBalanceAfter = null;
        decimal? lastLockedAfter = null;

        // 按原指令逆序冲销
        for (var i = rev.OriginalCommands.Count - 1; i >= 0; i--)
        {
            var origCmd = rev.OriginalCommands[i];
            var origRes = rev.OriginalResult.CommandResults[i];
            var origType = InventoryPostingCommandTypes.Normalize(origCmd.CommandType);

            switch (origType)
            {
                case InventoryPostingCommandTypes.In:
                {
                    var key = origCmd.Key!.Normalize();
                    var balance = state.TryGetBalance(key);
                    var qty = origCmd.Qty;

                    if (origRes.LockId.HasValue)
                    {
                        var lk = state.TryGetLock(origRes.LockId.Value)
                                 ?? throw new BizException($"原入库锁定记录 {origRes.LockId.Value} 不存在", 404, 404);
                        var unreleased = lk.Qty - lk.ReleasedQty;
                        var needAvailable = qty - unreleased;
                        var available = balance?.Available ?? 0m;

                        if (balance is null || balance.OnHand < qty || balance.Locked < unreleased || available < needAvailable)
                        {
                            var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                            throw new BizException($"{matPrefix}库存不足，无法撤销：当前可用 {FormatQty(available)}", 422, 422);
                        }

                        if (unreleased > 0m)
                        {
                            lk.ReleasedQty = lk.Qty;
                            lk.Status = InventoryLockStatuses.Released;
                            lk.ReleasedBy = operatorId;
                            lk.ReleasedAt = now;
                            state.MarkLockModified(lk, operatorId, now);
                            affectedLockIds.Add(lk.Id);
                        }

                        balance.Locked -= unreleased;
                        balance.OnHand -= qty;
                    }
                    else
                    {
                        var available = balance?.Available ?? 0m;
                        if (balance is null || available < qty)
                        {
                            var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                            throw new BizException($"{matPrefix}库存不足，无法撤销：当前可用 {FormatQty(available)}", 422, 422);
                        }

                        balance.OnHand -= qty;
                    }

                    EnsureBalanceInvariants(balance);
                    state.TouchBalance(balance, operatorId, now);

                    var origLedger = rev.LedgersById[origRes.LedgerIds[0]];
                    var revLedger = CreateLedger(
                        tenantId, postingId, operatorId, now, traceId, batch, cmd, key,
                        origLedger.ChangeType, InventoryDirections.Opposite(origLedger.Direction), origLedger.Qty,
                        balance.OnHand, balance.Locked, origLedger.Id);
                    state.NewLedgers.Add(revLedger);
                    reversalLedgerIds.Add(revLedger.Id);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [revLedger.Id], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = balance.OnHand;
                    lastLockedAfter = balance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.Out:
                {
                    var key = origCmd.Key!.Normalize();
                    var balance = state.GetOrCreateBalance(key, operatorId, now);
                    balance.OnHand += origCmd.Qty;

                    foreach (var consumed in origRes.ConsumedLocks)
                    {
                        var lk = state.TryGetLock(consumed.LockId)
                                 ?? throw new BizException($"原锁定记录 {consumed.LockId} 不存在", 404, 404);
                        lk.ReleasedQty = Math.Max(0m, lk.ReleasedQty - consumed.Qty);
                        lk.Status = lk.ReleasedQty <= 0m ? InventoryLockStatuses.Active : InventoryLockStatuses.Partial;
                        if (lk.Status == InventoryLockStatuses.Active)
                        {
                            lk.ReleasedBy = null;
                            lk.ReleasedAt = null;
                        }
                        state.MarkLockModified(lk, operatorId, now);
                        affectedLockIds.Add(lk.Id);
                        balance.Locked += consumed.Qty;
                    }

                    foreach (var consumedRes in origRes.ConsumedReservations)
                    {
                        var res = state.TryGetReservation(consumedRes.ReservationId);
                        if (res is not null
                            && (string.Equals(res.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(res.Status, InventoryReservationStatuses.Consumed, StringComparison.OrdinalIgnoreCase))
                            && res.ConsumedQty >= consumedRes.Qty)
                        {
                            res.ConsumedQty -= consumedRes.Qty;
                            if (res.RemainingQty > 0m)
                            {
                                res.Status = InventoryReservationStatuses.Active;
                            }
                            state.MarkReservationModified(res, operatorId, now);
                            balance.Reserved += consumedRes.Qty;
                        }
                    }

                    EnsureBalanceInvariants(balance);
                    state.TouchBalance(balance, operatorId, now);

                    var origLedger = rev.LedgersById[origRes.LedgerIds[0]];
                    var revLedger = CreateLedger(
                        tenantId, postingId, operatorId, now, traceId, batch, cmd, key,
                        origLedger.ChangeType, InventoryDirections.Opposite(origLedger.Direction), origLedger.Qty,
                        balance.OnHand, balance.Locked, origLedger.Id);
                    state.NewLedgers.Add(revLedger);
                    reversalLedgerIds.Add(revLedger.Id);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [revLedger.Id], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = balance.OnHand;
                    lastLockedAfter = balance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.Move:
                {
                    var fromKey = origCmd.Key!.Normalize();
                    var toKey = origCmd.ToKey!.Normalize();
                    var qty = origCmd.Qty;

                    var toBalance = state.TryGetBalance(toKey);
                    var toAvailable = toBalance?.Available ?? 0m;
                    if (toBalance is null || toAvailable < qty)
                    {
                        var matPrefix = await FormatMaterialPrefixAsync(toKey.MaterialId, toKey.LotNo, ct);
                        throw new BizException($"{matPrefix}库存不足，无法撤销：当前可用 {FormatQty(toAvailable)}", 422, 422);
                    }

                    var fromBalance = state.GetOrCreateBalance(fromKey, operatorId, now);

                    toBalance.OnHand -= qty;
                    EnsureBalanceInvariants(toBalance);
                    state.TouchBalance(toBalance, operatorId, now);

                    fromBalance.OnHand += qty;
                    EnsureBalanceInvariants(fromBalance);
                    state.TouchBalance(fromBalance, operatorId, now);

                    var origOutLedger = rev.LedgersById[origRes.LedgerIds[0]];
                    var origInLedger = rev.LedgersById[origRes.LedgerIds[1]];

                    var revOutLedger = CreateLedger(
                        tenantId, postingId, operatorId, now, traceId, batch, cmd, toKey,
                        origInLedger.ChangeType, InventoryDirections.Opposite(origInLedger.Direction), origInLedger.Qty,
                        toBalance.OnHand, toBalance.Locked, origInLedger.Id);
                    var revInLedger = CreateLedger(
                        tenantId, postingId, operatorId, now, traceId, batch, cmd, fromKey,
                        origOutLedger.ChangeType, InventoryDirections.Opposite(origOutLedger.Direction), origOutLedger.Qty,
                        fromBalance.OnHand, fromBalance.Locked, origOutLedger.Id);

                    state.NewLedgers.Add(revOutLedger);
                    state.NewLedgers.Add(revInLedger);
                    reversalLedgerIds.Add(revOutLedger.Id);
                    reversalLedgerIds.Add(revInLedger.Id);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [revOutLedger.Id, revInLedger.Id], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = fromBalance.OnHand;
                    lastLockedAfter = fromBalance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.TransitOut:
                {
                    var fromKey = origCmd.Key!.Normalize();
                    var transit = state.TryGetTransit(origRes.InTransitId!.Value)
                                  ?? throw new BizException($"在途记录 {origRes.InTransitId.Value} 不存在", 404, 404);

                    if (transit.ConfirmedQty > 0m || transit.Status != InventoryInTransitStatuses.Open)
                    {
                        throw new BizException("调拨在途记录已有调入确认或已关闭，无法撤销调出", 422, 422);
                    }

                    transit.Status = InventoryInTransitStatuses.Reversed;
                    transit.ClosedAt = now;
                    state.MarkTransitModified(transit, operatorId, now);

                    var fromBalance = state.GetOrCreateBalance(fromKey, operatorId, now);
                    fromBalance.OnHand += origCmd.Qty;
                    EnsureBalanceInvariants(fromBalance);
                    state.TouchBalance(fromBalance, operatorId, now);

                    var origLedger = rev.LedgersById[origRes.LedgerIds[0]];
                    var revLedger = CreateLedger(
                        tenantId, postingId, operatorId, now, traceId, batch, cmd, fromKey,
                        origLedger.ChangeType, InventoryDirections.Opposite(origLedger.Direction), origLedger.Qty,
                        fromBalance.OnHand, fromBalance.Locked, origLedger.Id);
                    state.NewLedgers.Add(revLedger);
                    reversalLedgerIds.Add(revLedger.Id);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [revLedger.Id], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = fromBalance.OnHand;
                    lastLockedAfter = fromBalance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.TransitIn:
                {
                    var toKey = origCmd.Key!.Normalize();
                    var transit = state.TryGetTransit(origRes.InTransitId!.Value)
                                  ?? throw new BizException($"在途记录 {origRes.InTransitId.Value} 不存在", 404, 404);

                    var toBalance = state.TryGetBalance(toKey);
                    var available = toBalance?.Available ?? 0m;
                    if (toBalance is null || available < origCmd.Qty)
                    {
                        var matPrefix = await FormatMaterialPrefixAsync(toKey.MaterialId, toKey.LotNo, ct);
                        throw new BizException($"{matPrefix}库存不足，无法撤销：当前可用 {FormatQty(available)}", 422, 422);
                    }

                    transit.ConfirmedQty = Math.Max(0m, transit.ConfirmedQty - origCmd.Qty);
                    transit.Status = transit.ConfirmedQty <= 0m ? InventoryInTransitStatuses.Open : InventoryInTransitStatuses.Partial;
                    transit.ClosedAt = null;
                    state.MarkTransitModified(transit, operatorId, now);

                    toBalance.OnHand -= origCmd.Qty;
                    EnsureBalanceInvariants(toBalance);
                    state.TouchBalance(toBalance, operatorId, now);

                    var origLedger = rev.LedgersById[origRes.LedgerIds[0]];
                    var revLedger = CreateLedger(
                        tenantId, postingId, operatorId, now, traceId, batch, cmd, toKey,
                        origLedger.ChangeType, InventoryDirections.Opposite(origLedger.Direction), origLedger.Qty,
                        toBalance.OnHand, toBalance.Locked, origLedger.Id);
                    state.NewLedgers.Add(revLedger);
                    reversalLedgerIds.Add(revLedger.Id);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [revLedger.Id], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = toBalance.OnHand;
                    lastLockedAfter = toBalance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.Lock:
                {
                    var key = origCmd.Key!.Normalize();
                    var lk = state.TryGetLock(origRes.LockId!.Value)
                             ?? throw new BizException($"原锁定记录 {origRes.LockId.Value} 不存在", 404, 404);

                    if (lk.ReleasedQty > 0m)
                    {
                        throw new BizException("原锁定记录已被部分或全部释放，不能直接撤销", 422, 422);
                    }

                    var balance = state.TryGetBalance(key);
                    if (balance is null || balance.Locked < origCmd.Qty)
                    {
                        throw new BizException($"库存锁定不足，无法撤销：当前锁定 {FormatQty(balance?.Locked ?? 0m)}", 422, 422);
                    }

                    lk.ReleasedQty = lk.Qty;
                    lk.Status = InventoryLockStatuses.Released;
                    lk.ReleasedBy = operatorId;
                    lk.ReleasedAt = now;
                    state.MarkLockModified(lk, operatorId, now);
                    affectedLockIds.Add(lk.Id);

                    balance.Locked -= origCmd.Qty;
                    EnsureBalanceInvariants(balance);
                    state.TouchBalance(balance, operatorId, now);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = balance.OnHand;
                    lastLockedAfter = balance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.Unlock:
                {
                    var firstLock = origRes.ConsumedLocks.Count > 0 ? state.TryGetLock(origRes.ConsumedLocks[0].LockId) : null;
                    var key = origCmd.Key?.Normalize()
                              ?? (firstLock is not null
                                  ? new InventoryDimensionKey(firstLock.MaterialId, firstLock.WarehouseId, firstLock.LocationId, firstLock.LotNo)
                                  : throw new BizException("无法确定原解锁记录维度", 422, 422));

                    var balance = state.TryGetBalance(key);
                    var available = balance?.Available ?? 0m;
                    if (balance is null || available < origCmd.Qty)
                    {
                        var matPrefix = await FormatMaterialPrefixAsync(key.MaterialId, key.LotNo, ct);
                        throw new BizException($"{matPrefix}库存不足，无法撤销：当前可用 {FormatQty(available)}", 422, 422);
                    }

                    foreach (var consumed in origRes.ConsumedLocks)
                    {
                        var lk = state.TryGetLock(consumed.LockId)
                                 ?? throw new BizException($"原锁定记录 {consumed.LockId} 不存在", 404, 404);
                        lk.ReleasedQty = Math.Max(0m, lk.ReleasedQty - consumed.Qty);
                        lk.Status = lk.ReleasedQty <= 0m ? InventoryLockStatuses.Active : InventoryLockStatuses.Partial;
                        if (lk.Status == InventoryLockStatuses.Active)
                        {
                            lk.ReleasedBy = null;
                            lk.ReleasedAt = null;
                        }
                        state.MarkLockModified(lk, operatorId, now);
                        affectedLockIds.Add(lk.Id);
                    }

                    balance.Locked += origCmd.Qty;
                    EnsureBalanceInvariants(balance);
                    state.TouchBalance(balance, operatorId, now);

                    var bcRes = await ReverseBarcodesAsync(
                        tenantId, operatorId, now, batch, cmd, origRes.BarcodeSnapshots, [], state, ct);
                    allBarcodeResults.AddRange(bcRes);

                    lastBalanceAfter = balance.OnHand;
                    lastLockedAfter = balance.Locked;
                    break;
                }

                case InventoryPostingCommandTypes.Reverse:
                    throw new BizException("不支持对冲销记录执行二次冲销", 422, 422);
            }
        }

        rev.OriginalPosting.IsReversed = true;
        rev.OriginalPosting.ReversedByPostingId = postingId;
        state.MarkPostingReversed(rev.OriginalPosting, operatorId, now);

        return new PostingCommandResult
        {
            CommandIndex = index,
            CommandType = InventoryPostingCommandTypes.Reverse,
            LedgerIds = reversalLedgerIds,
            AffectedLockIds = affectedLockIds.Distinct().ToList(),
            ReversedPostingId = origPostingId,
            BalanceAfter = lastBalanceAfter,
            LockedAfter = lastLockedAfter,
            BarcodeResults = allBarcodeResults
        };
    }

    private async Task<(IReadOnlyList<BarcodePostingResult> Results, IReadOnlyList<PostingBarcodeSnapshot> Snapshots)>
        ApplyInboundBarcodesAsync(
            long tenantId,
            long operatorId,
            DateTime now,
            PostingBatchRequest batch,
            PostingCommand cmd,
            InventoryDimensionKey key,
            string changeType,
            long ledgerId,
            KernelExecutionState state,
            CancellationToken ct)
    {
        var specs = cmd.GetEffectiveBarcodes();
        if (specs.Count == 0)
        {
            return ([], []);
        }

        var applier = RequireBarcodeApplier();
        var loaded = await LoadAndValidateBarcodesAsync(specs, cmd.Qty, key, allowPartialSplit: false, ct);

        var qualityStatus = !string.IsNullOrWhiteSpace(cmd.QualityStatus)
            ? cmd.QualityStatus
            : cmd.LockReason switch
            {
                InventoryLockReasons.QcPending => BarcodeQualityStatuses.Uninspected,
                InventoryLockReasons.QcUnqualified => BarcodeQualityStatuses.Unqualified,
                _ => null
            };

        var applierCmds = new List<BarcodePostingCommand>(loaded.Count);
        var snapshots = new List<PostingBarcodeSnapshot>(loaded.Count);

        foreach (var (bc, effQty) in loaded)
        {
            var flow = BarcodeFlowStatuses.Normalize(bc.FlowStatus);
            if (flow is not (BarcodeFlowStatuses.Created or BarcodeFlowStatuses.Received or BarcodeFlowStatuses.Issued))
            {
                throw new BizException($"条码「{bc.Code}」当前流转状态为 '{bc.FlowStatus}'，不允许入库过账", 422, 422);
            }

            var action = flow == BarcodeFlowStatuses.Issued || string.Equals(changeType, InventoryChangeTypes.SalesReturnInbound, StringComparison.OrdinalIgnoreCase)
                ? BarcodePostingActions.Return
                : BarcodePostingActions.Putaway;

            snapshots.Add(new PostingBarcodeSnapshot(
                bc.Id, null, effQty, bc.FlowStatus, bc.QualityStatus, bc.WarehouseId, bc.LocationId, bc.ContainerId));

            applierCmds.Add(new BarcodePostingCommand(
                bc.Id,
                action,
                batch.SourcePage.Trim(),
                batch.SourceId,
                NormalizeText(batch.SourceNo),
                effQty,
                key.WarehouseId,
                key.LocationId,
                bc.ContainerId,
                qualityStatus,
                Remark: cmd.Remark ?? batch.Remark));
        }

        var results = await applier.ApplyBatchAsync(applierCmds, ct);

        for (var i = 0; i < loaded.Count; i++)
        {
            var (bc, effQty) = loaded[i];
            state.NewLedgerBarcodes.Add(new InvLedgerBarcode
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = operatorId,
                CreatedAt = now,
                UpdatedBy = operatorId,
                UpdatedAt = now,
                IsDeleted = false,
                LedgerId = ledgerId,
                BarcodeId = results[i].BarcodeId,
                BarcodeCode = results[i].Code,
                MaterialId = key.MaterialId,
                LotNo = key.NormalizedLotNo,
                Qty = effQty,
                ContainerId = bc.ContainerId
            });
        }

        return (results, snapshots);
    }

    private async Task<(IReadOnlyList<BarcodePostingResult> Results, IReadOnlyList<PostingBarcodeSnapshot> Snapshots)>
        ApplyOutboundBarcodesAsync(
            long tenantId,
            long operatorId,
            DateTime now,
            PostingBatchRequest batch,
            PostingCommand cmd,
            InventoryDimensionKey fromKey,
            string barcodeAction,
            long? toWarehouseId,
            long? toLocationId,
            bool allowPartialSplit,
            IReadOnlyList<long> ledgerIds,
            KernelExecutionState state,
            CancellationToken ct)
    {
        var specs = cmd.GetEffectiveBarcodes();
        if (specs.Count == 0)
        {
            return ([], []);
        }

        var applier = RequireBarcodeApplier();
        var loaded = await LoadAndValidateBarcodesAsync(specs, cmd.Qty, fromKey, allowPartialSplit, ct);

        var snapshots = new List<PostingBarcodeSnapshot>(loaded.Count);
        var fullMoveContainerBarcodes = new List<BcBarcode>();
        var applierCmds = new List<BarcodePostingCommand>(loaded.Count);

        foreach (var (bc, effQty) in loaded)
        {
            if (!string.Equals(bc.FlowStatus, BarcodeFlowStatuses.InStock, StringComparison.OrdinalIgnoreCase)
                || bc.WarehouseId != fromKey.WarehouseId
                || bc.LocationId != fromKey.LocationId)
            {
                throw new BizException($"条码「{bc.Code}」不在指定仓位或未在库，不能执行当前过账", 422, 422);
            }

            if (bc.ContainerId.HasValue && effQty == bc.Qty)
            {
                fullMoveContainerBarcodes.Add(bc);
            }

            snapshots.Add(new PostingBarcodeSnapshot(
                bc.Id, null, effQty, bc.FlowStatus, bc.QualityStatus, bc.WarehouseId, bc.LocationId, bc.ContainerId));

            applierCmds.Add(new BarcodePostingCommand(
                bc.Id,
                barcodeAction,
                batch.SourcePage.Trim(),
                batch.SourceId,
                NormalizeText(batch.SourceNo),
                effQty,
                toWarehouseId,
                toLocationId,
                Remark: cmd.Remark ?? batch.Remark));
        }

        // 先驱动容器跟随或拆箱（必须在 BarcodePostingApplier 清空 ContainerId 前调用）
        if (fullMoveContainerBarcodes.Count > 0 && containerService is not null)
        {
            await ApplyContainerMovementsAsync(
                tenantId,
                fullMoveContainerBarcodes,
                toWarehouseId,
                toLocationId,
                batch.SourcePage.Trim(),
                batch.SourceId,
                NormalizeText(batch.SourceNo),
                cmd.Remark ?? batch.Remark,
                ct);
        }

        var results = await applier.ApplyBatchAsync(applierCmds, ct);

        // 若触发批号码部分出库拆出新码，记录 SplitChildBarcodeId 以支持冲销与台账追踪
        for (var i = 0; i < results.Count; i++)
        {
            var res = results[i];
            if (res.SplitChildBarcodeId.HasValue)
            {
                snapshots[i] = snapshots[i] with { SplitChildBarcodeId = res.SplitChildBarcodeId.Value };
            }

            var targetBarcodeId = res.SplitChildBarcodeId ?? res.BarcodeId;
            var targetCode = res.SplitChildCode ?? res.Code;
            var containerId = res.SplitChildBarcodeId.HasValue ? null : loaded[i].Barcode.ContainerId;

            foreach (var ledgerId in ledgerIds)
            {
                state.NewLedgerBarcodes.Add(new InvLedgerBarcode
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = operatorId,
                    CreatedAt = now,
                    UpdatedBy = operatorId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    LedgerId = ledgerId,
                    BarcodeId = targetBarcodeId,
                    BarcodeCode = targetCode,
                    MaterialId = fromKey.MaterialId,
                    LotNo = fromKey.NormalizedLotNo,
                    Qty = res.AffectedQty,
                    ContainerId = containerId
                });
            }
        }

        return (results, snapshots);
    }

    private async Task<(IReadOnlyList<BarcodePostingResult> Results, IReadOnlyList<PostingBarcodeSnapshot> Snapshots)>
        ApplyTransitInBarcodesAsync(
            long tenantId,
            long operatorId,
            DateTime now,
            PostingBatchRequest batch,
            PostingCommand cmd,
            InventoryDimensionKey toKey,
            InvInTransit transit,
            long ledgerId,
            KernelExecutionState state,
            CancellationToken ct)
    {
        var specs = cmd.GetEffectiveBarcodes();
        if (specs.Count == 0)
        {
            return ([], []);
        }

        var applier = RequireBarcodeApplier();
        var loaded = await LoadAndValidateBarcodesAsync(specs, cmd.Qty, toKey, allowPartialSplit: false, ct);

        HashSet<long>? transitBarcodeSet = null;
        if (!string.IsNullOrWhiteSpace(transit.BarcodeIdsJson))
        {
            var ids = JsonSerializer.Deserialize<List<long>>(transit.BarcodeIdsJson, AdminJsonOptions.Default);
            if (ids is { Count: > 0 })
            {
                transitBarcodeSet = ids.ToHashSet();
            }
        }

        var applierCmds = new List<BarcodePostingCommand>(loaded.Count);
        var snapshots = new List<PostingBarcodeSnapshot>(loaded.Count);

        foreach (var (bc, effQty) in loaded)
        {
            if (!string.Equals(bc.FlowStatus, BarcodeFlowStatuses.InTransit, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{bc.Code}」当前非在途状态，不能执行调入确认", 422, 422);
            }

            if (transitBarcodeSet is not null && !transitBarcodeSet.Contains(bc.Id))
            {
                throw new BizException($"条码「{bc.Code}」不属于当前在途调拨记录", 422, 422);
            }

            snapshots.Add(new PostingBarcodeSnapshot(
                bc.Id, null, effQty, bc.FlowStatus, bc.QualityStatus, bc.WarehouseId, bc.LocationId, bc.ContainerId));

            applierCmds.Add(new BarcodePostingCommand(
                bc.Id,
                BarcodePostingActions.TransferIn,
                batch.SourcePage.Trim(),
                batch.SourceId,
                NormalizeText(batch.SourceNo),
                effQty,
                toKey.WarehouseId,
                toKey.LocationId,
                bc.ContainerId,
                cmd.QualityStatus,
                Remark: cmd.Remark ?? batch.Remark));
        }

        var results = await applier.ApplyBatchAsync(applierCmds, ct);

        for (var i = 0; i < loaded.Count; i++)
        {
            state.NewLedgerBarcodes.Add(new InvLedgerBarcode
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = operatorId,
                CreatedAt = now,
                UpdatedBy = operatorId,
                UpdatedAt = now,
                IsDeleted = false,
                LedgerId = ledgerId,
                BarcodeId = results[i].BarcodeId,
                BarcodeCode = results[i].Code,
                MaterialId = toKey.MaterialId,
                LotNo = toKey.NormalizedLotNo,
                Qty = results[i].AffectedQty,
                ContainerId = loaded[i].Barcode.ContainerId
            });
        }

        return (results, snapshots);
    }

    private async Task<(IReadOnlyList<BarcodePostingResult> Results, IReadOnlyList<PostingBarcodeSnapshot> Snapshots)>
        ApplyOptionalQualityInspectBarcodesAsync(
            PostingBatchRequest? batch,
            PostingCommand cmd,
            InventoryDimensionKey key,
            KernelExecutionState state,
            CancellationToken ct)
    {
        var specs = cmd.GetEffectiveBarcodes();
        if (specs.Count == 0 || string.IsNullOrWhiteSpace(cmd.QualityStatus))
        {
            return ([], []);
        }

        var applier = RequireBarcodeApplier();
        var loaded = await LoadAndValidateBarcodesAsync(specs, cmd.Qty, key, allowPartialSplit: false, ct);
        var applierCmds = new List<BarcodePostingCommand>(loaded.Count);
        var snapshots = new List<PostingBarcodeSnapshot>(loaded.Count);

        foreach (var (bc, effQty) in loaded)
        {
            snapshots.Add(new PostingBarcodeSnapshot(
                bc.Id, null, effQty, bc.FlowStatus, bc.QualityStatus, bc.WarehouseId, bc.LocationId, bc.ContainerId));

            applierCmds.Add(new BarcodePostingCommand(
                bc.Id,
                BarcodePostingActions.Inspect,
                batch?.SourcePage.Trim() ?? "inv_lock",
                batch?.SourceId ?? 0,
                NormalizeText(batch?.SourceNo),
                QualityStatus: cmd.QualityStatus,
                Remark: cmd.Remark ?? batch?.Remark));
        }

        var results = await applier.ApplyBatchAsync(applierCmds, ct);
        return (results, snapshots);
    }

    private async Task<IReadOnlyList<BarcodePostingResult>> ReverseBarcodesAsync(
        long tenantId,
        long operatorId,
        DateTime now,
        PostingBatchRequest batch,
        PostingCommand cmd,
        IReadOnlyList<PostingBarcodeSnapshot> snapshots,
        IReadOnlyList<long> ledgerIds,
        KernelExecutionState state,
        CancellationToken ct)
    {
        if (snapshots.Count == 0)
        {
            return [];
        }

        var applier = RequireBarcodeApplier();
        var applierCmds = new List<BarcodePostingCommand>(snapshots.Count);

        foreach (var snap in snapshots)
        {
            var targetId = snap.SplitChildBarcodeId ?? snap.OriginalBarcodeId;
            applierCmds.Add(new BarcodePostingCommand(
                targetId,
                BarcodePostingActions.Reverse,
                batch.SourcePage.Trim(),
                batch.SourceId,
                NormalizeText(batch.SourceNo),
                RestoreFlowStatus: snap.BeforeFlowStatus,
                RestoreQualityStatus: snap.BeforeQualityStatus,
                RestoreWarehouseId: snap.BeforeWarehouseId,
                RestoreLocationId: snap.BeforeLocationId,
                RestoreContainerId: snap.SplitChildBarcodeId.HasValue ? null : snap.BeforeContainerId,
                Remark: cmd.Remark ?? batch.Remark));
        }

        var results = await applier.ApplyBatchAsync(applierCmds, ct);

        if (ledgerIds.Count > 0)
        {
            var targetIds = results.Select(r => r.BarcodeId).ToList();
            var bcMap = (await db.Queryable<BcBarcode>()
                    .Where(b => targetIds.Contains(b.Id))
                    .ToListAsync(ct))
                .ToDictionary(b => b.Id);

            foreach (var ledgerId in ledgerIds)
            {
                for (var i = 0; i < results.Count; i++)
                {
                    var res = results[i];
                    bcMap.TryGetValue(res.BarcodeId, out var bc);
                    state.NewLedgerBarcodes.Add(new InvLedgerBarcode
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = operatorId,
                        CreatedAt = now,
                        UpdatedBy = operatorId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        LedgerId = ledgerId,
                        BarcodeId = res.BarcodeId,
                        BarcodeCode = res.Code,
                        MaterialId = bc?.MaterialId ?? 0,
                        LotNo = InventoryLotHelper.NormalizeLotNo(bc?.LotNo),
                        Qty = snapshots[i].Qty,
                        ContainerId = bc?.ContainerId
                    });
                }
            }
        }

        return results;
    }

    private async Task<List<(BcBarcode Barcode, decimal EffectiveQty)>> LoadAndValidateBarcodesAsync(
        IReadOnlyList<BarcodePostingSpec> specs,
        decimal lineQty,
        InventoryDimensionKey key,
        bool allowPartialSplit,
        CancellationToken ct)
    {
        var ids = specs.Select(s => s.BarcodeId).ToList();
        if (ids.Any(id => id <= 0))
        {
            throw new BizException("条码 ID 无效", 422, 422);
        }

        var distinctIds = ids.Distinct().OrderBy(id => id).ToList();
        if (distinctIds.Count != ids.Count)
        {
            throw new BizException("同一过账行不能重复指定相同条码", 422, 422);
        }

        var bcMap = (await db.Queryable<BcBarcode>()
                .Where(b => distinctIds.Contains(b.Id))
                .ToListAsync(ct))
            .ToDictionary(b => b.Id);

        var loaded = new List<(BcBarcode Barcode, decimal EffectiveQty)>(specs.Count);
        decimal totalQty = 0m;

        foreach (var spec in specs)
        {
            if (!bcMap.TryGetValue(spec.BarcodeId, out var bc))
            {
                throw new BizException($"条码 {spec.BarcodeId} 不存在", 404, 404);
            }

            if (!string.Equals(bc.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{bc.Code}」已作废，不能过账", 422, 422);
            }

            if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"条码「{bc.Code}」为容器码，不能直接作为物料条码过账", 422, 422);
            }

            if (bc.MaterialId != key.MaterialId)
            {
                throw new BizException($"条码「{bc.Code}」物料与过账行物料不一致", 422, 422);
            }

            if (!string.Equals(InventoryLotHelper.NormalizeLotNo(bc.LotNo), key.LotNo, StringComparison.Ordinal))
            {
                throw new BizException($"条码「{bc.Code}」批号与过账行批号不一致", 422, 422);
            }

            var effQty = spec.Qty ?? bc.Qty;
            if (effQty <= 0m || effQty > bc.Qty)
            {
                throw new BizException($"条码「{bc.Code}」数量 {FormatQty(effQty)} 无效或超出条码当前数量 {FormatQty(bc.Qty)}", 422, 422);
            }

            if (effQty < bc.Qty)
            {
                if (!allowPartialSplit)
                {
                    throw new BizException($"当前过账动作不支持条码「{bc.Code}」部分数量操作，请整码过账或先拆码", 422, 422);
                }

                if (!string.Equals(bc.Kind, BarcodeKinds.Lot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"条码「{bc.Code}」为非批号码，不支持部分出库拆零", 422, 422);
                }
            }

            totalQty += effQty;
            loaded.Add((bc, effQty));
        }

        if (totalQty != lineQty)
        {
            throw new BizException($"条码数量合计 {FormatQty(totalQty)} 与过账行数量 {FormatQty(lineQty)} 不一致", 422, 422);
        }

        return loaded;
    }

    private async Task ApplyContainerMovementsAsync(
        long tenantId,
        IReadOnlyList<BcBarcode> movedBarcodes,
        long? toWarehouseId,
        long? toLocationId,
        string docPage,
        long docId,
        string? docNo,
        string? remark,
        CancellationToken ct)
    {
        if (containerService is null || movedBarcodes.Count == 0)
        {
            return;
        }

        var containerIds = movedBarcodes
            .Where(b => b.ContainerId.HasValue)
            .Select(b => b.ContainerId!.Value)
            .Distinct()
            .ToList();

        if (containerIds.Count == 0)
        {
            return;
        }

        var allContainers = (await db.Queryable<BcContainer>()
                .ToListAsync(ct))
            .ToDictionary(c => c.Id);

        long ResolveRootContainerId(long directContainerId)
        {
            var currId = directContainerId;
            var visited = new HashSet<long>();
            while (visited.Add(currId)
                   && allContainers.TryGetValue(currId, out var c)
                   && c.ParentContainerId.HasValue)
            {
                currId = c.ParentContainerId.Value;
            }
            return currId;
        }

        var grouped = movedBarcodes
            .Where(b => b.ContainerId.HasValue)
            .GroupBy(b => ResolveRootContainerId(b.ContainerId!.Value))
            .OrderBy(g => g.Key);

        foreach (var group in grouped)
        {
            await containerService.ApplyDocumentMovementAsync(
                new ContainerDocumentMovementRequest(
                    tenantId,
                    group.Key,
                    group.Select(b => b.Id).ToList(),
                    toWarehouseId,
                    toLocationId,
                    docPage,
                    docId,
                    docNo,
                    remark),
                ct);
        }
    }

    private async Task PersistStateAsync(KernelExecutionState state, CancellationToken ct)
    {
        foreach (var bal in state.NewBalances)
        {
            await db.Insertable(bal).ExecuteCommandAsync(ct);
        }

        foreach (var bal in state.ModifiedBalances)
        {
            await db.Updateable(bal)
                .UpdateColumns(b => new
                {
                    b.OnHand,
                    b.Locked,
                    b.Reserved,
                    b.NeedsCheck,
                    b.FirstInDate,
                    b.ExpireDate,
                    b.Version,
                    b.UpdatedBy,
                    b.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        foreach (var res in state.ModifiedReservations)
        {
            await db.Updateable(res)
                .UpdateColumns(r => new
                {
                    r.ConsumedQty,
                    r.Status,
                    r.UpdatedBy,
                    r.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        foreach (var chunk in state.NewLocks.Chunk(50))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        foreach (var lk in state.ModifiedLocks)
        {
            await db.Updateable(lk)
                .UpdateColumns(l => new
                {
                    l.ReleasedQty,
                    l.Status,
                    l.ReleasedBy,
                    l.ReleasedAt,
                    l.DetailReason,
                    l.UpdatedBy,
                    l.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        foreach (var chunk in state.NewTransits.Chunk(50))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        foreach (var tr in state.ModifiedTransits)
        {
            await db.Updateable(tr)
                .UpdateColumns(t => new
                {
                    t.ConfirmedQty,
                    t.Status,
                    t.ClosedAt,
                    t.UpdatedBy,
                    t.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        foreach (var chunk in state.NewLedgers.Chunk(50))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        foreach (var chunk in state.NewLedgerBarcodes.Chunk(50))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        foreach (var posting in state.ReversedPostings)
        {
            await db.Updateable(posting)
                .UpdateColumns(p => new
                {
                    p.IsReversed,
                    p.ReversedByPostingId,
                    p.UpdatedBy,
                    p.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }
    }

    private IBarcodePostingApplier RequireBarcodeApplier()
        => barcodeApplier ?? throw new InvalidOperationException("未注册 IBarcodePostingApplier 服务，无法处理条码过账");

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);

    private static InvLedger CreateLedger(
        long tenantId,
        long postingId,
        long operatorId,
        DateTime now,
        string? traceId,
        PostingBatchRequest batch,
        PostingCommand cmd,
        InventoryDimensionKey key,
        string changeType,
        string direction,
        decimal qty,
        decimal balanceAfter,
        decimal lockedAfter,
        long? reversalOfId)
        => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now,
            IsDeleted = false,
            MaterialId = key.MaterialId,
            WarehouseId = key.WarehouseId,
            LocationId = key.LocationId,
            LotNo = key.NormalizedLotNo,
            ChangeType = changeType,
            Direction = direction,
            Qty = qty,
            BalanceAfter = balanceAfter,
            LockedAfter = lockedAfter,
            SourcePage = batch.SourcePage.Trim(),
            SourceId = batch.SourceId,
            SourceLineId = cmd.SourceLineId ?? batch.SourceLineId,
            SourceNo = NormalizeText(batch.SourceNo),
            PostingId = postingId,
            ReversalOfId = reversalOfId,
            OperatorId = operatorId,
            OccurredAt = now,
            TraceId = traceId,
            Remark = NormalizeText(cmd.Remark) ?? NormalizeText(batch.Remark)
        };

    private static void ValidateRequestShape(PostingBatchRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            throw new BizException("过账幂等键不能为空", 400, 400);
        }

        if (string.IsNullOrWhiteSpace(request.SourcePage))
        {
            throw new BizException("来源页面标识不能为空", 400, 400);
        }

        if (request.SourceId <= 0)
        {
            throw new BizException("来源单据 ID 无效", 400, 400);
        }

        if (string.IsNullOrWhiteSpace(request.Action))
        {
            throw new BizException("过账动作标识不能为空", 400, 400);
        }

        if (request.Commands is null || request.Commands.Count == 0)
        {
            throw new BizException("过账指令列表不能为空", 400, 400);
        }

        foreach (var cmd in request.Commands)
        {
            if (cmd is null || !InventoryPostingCommandTypes.IsValid(cmd.CommandType))
            {
                throw new BizException($"不支持的过账指令类型 '{cmd?.CommandType}'", 422, 422);
            }

            var type = InventoryPostingCommandTypes.Normalize(cmd.CommandType);
            if (type == InventoryPostingCommandTypes.Reverse)
            {
                if (!cmd.OriginalPostingId.HasValue || cmd.OriginalPostingId.Value <= 0)
                {
                    throw new BizException("冲销指令必须指定有效的原过账记录 ID", 422, 422);
                }

                continue;
            }

            if (cmd.Qty <= 0m)
            {
                throw new BizException("过账数量必须大于 0", 422, 422);
            }

            if (type != InventoryPostingCommandTypes.Unlock || !cmd.LockId.HasValue)
            {
                ValidateDimensionKey(cmd.Key, "库存维度");
            }

            switch (type)
            {
                case InventoryPostingCommandTypes.In:
                    RequireValidChangeType(cmd.ChangeType);
                    if (!string.IsNullOrWhiteSpace(cmd.LockReason) && !InventoryLockReasons.IsValid(cmd.LockReason))
                    {
                        throw new BizException($"不支持的锁定原因 '{cmd.LockReason}'", 422, 422);
                    }
                    break;

                case InventoryPostingCommandTypes.Out:
                    RequireValidChangeType(cmd.ChangeType);
                    break;

                case InventoryPostingCommandTypes.Move:
                    ValidateDimensionKey(cmd.ToKey, "移库目标维度");
                    break;

                case InventoryPostingCommandTypes.TransitOut:
                    if (!cmd.ToWarehouseId.HasValue || cmd.ToWarehouseId.Value <= 0)
                    {
                        throw new BizException("仓间调出指令必须指定有效目标仓库 ID", 422, 422);
                    }
                    break;

                case InventoryPostingCommandTypes.Lock:
                    if (!InventoryLockReasons.IsValid(cmd.LockReason))
                    {
                        throw new BizException($"加锁指令必须指定有效的锁定原因 '{cmd.LockReason}'", 422, 422);
                    }
                    break;
            }
        }
    }

    private static void ValidateDimensionKey(InventoryDimensionKey? key, string label)
    {
        if (key is null || key.MaterialId <= 0 || key.WarehouseId <= 0 || key.LocationId <= 0)
        {
            throw new BizException($"{label}必须包含有效的物料、仓库和库位 ID", 422, 422);
        }
    }

    private static string RequireValidChangeType(string? changeType)
    {
        if (!InventoryChangeTypes.IsValid(changeType))
        {
            throw new BizException($"不支持的库存变动类型 '{changeType}'", 422, 422);
        }

        return InventoryChangeTypes.Normalize(changeType);
    }

    private static (string OutChangeType, string InChangeType) ResolveMoveChangeTypes(PostingCommand cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd.ChangeType)
            || string.Equals(cmd.ChangeType.Trim(), "move", StringComparison.OrdinalIgnoreCase)
            || string.Equals(cmd.ChangeType.Trim(), InventoryChangeTypes.MoveOut, StringComparison.OrdinalIgnoreCase))
        {
            var inType = string.IsNullOrWhiteSpace(cmd.TargetChangeType)
                ? InventoryChangeTypes.MoveIn
                : RequireValidChangeType(cmd.TargetChangeType);
            return (InventoryChangeTypes.MoveOut, inType);
        }

        var outType = RequireValidChangeType(cmd.ChangeType);
        var targetType = !string.IsNullOrWhiteSpace(cmd.TargetChangeType)
            ? RequireValidChangeType(cmd.TargetChangeType)
            : string.Equals(outType, InventoryChangeTypes.ScrapOutbound, StringComparison.OrdinalIgnoreCase)
                ? InventoryChangeTypes.ScrapTransferIn
                : InventoryChangeTypes.MoveIn;
        return (outType, targetType);
    }

    private static void MergeBalanceExpireDate(InvBalance balance, DateTime? incomingExpireDate, bool hadStockBefore)
    {
        if (!incomingExpireDate.HasValue)
        {
            return;
        }

        if (!hadStockBefore || !balance.ExpireDate.HasValue || incomingExpireDate.Value < balance.ExpireDate.Value)
        {
            balance.ExpireDate = incomingExpireDate.Value;
        }
    }

    private static void EnsureBalanceInvariants(InvBalance balance)
    {
        if (balance.OnHand < 0m)
        {
            throw new BizException("任何情况下不允许产生负库存", 422, 422);
        }

        if (balance.Locked < 0m || balance.Reserved < 0m || (balance.Locked + balance.Reserved) > balance.OnHand)
        {
            throw new BizException("锁定与预留库存不能小于 0 或合计大于在库库存", 422, 422);
        }
    }

    private static List<InvReservation> FindMatchingReservations(
        PostingCommand cmd,
        InventoryDimensionKey key,
        KernelExecutionState state)
    {
        if (cmd.ConsumeReservationId is > 0)
        {
            var r = state.TryGetReservation(cmd.ConsumeReservationId.Value);
            if (r is null
                || !string.Equals(r.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                || r.RemainingQty <= 0m)
            {
                return [];
            }

            var resKey = new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo).Normalize();
            if (resKey != key)
            {
                return [];
            }

            return [r];
        }

        if (!string.IsNullOrWhiteSpace(cmd.ConsumeReservationSourcePage) && cmd.ConsumeReservationSourceId is > 0)
        {
            return state.GetActiveReservations(
                key,
                cmd.ConsumeReservationSourcePage.Trim(),
                cmd.ConsumeReservationSourceId.Value,
                cmd.ConsumeReservationSourceLineId);
        }

        return [];
    }

    private static decimal ConsumeMatchingReservations(
        PostingCommand cmd,
        InventoryDimensionKey key,
        InvBalance balance,
        decimal maxNeed,
        long operatorId,
        DateTime now,
        KernelExecutionState state,
        List<PostingReservationConsumption> consumedReservations)
    {
        var matching = FindMatchingReservations(cmd, key, state);
        if (matching.Count == 0 || balance.Reserved <= 0m || maxNeed <= 0m)
        {
            return 0m;
        }

        var maxOwnReserved = Math.Min(matching.Sum(r => r.RemainingQty), balance.Reserved);
        var reserveConsume = Math.Min(maxNeed, maxOwnReserved);
        if (reserveConsume > 0m)
        {
            ConsumeReservationList(matching, reserveConsume, operatorId, now, state, consumedReservations);
        }

        return reserveConsume;
    }

    private static void ConsumeReservationList(
        IReadOnlyList<InvReservation> reservations,
        decimal amount,
        long operatorId,
        DateTime now,
        KernelExecutionState state,
        List<PostingReservationConsumption> consumedReservations)
    {
        var remaining = amount;
        foreach (var res in reservations)
        {
            if (remaining <= 0m) break;
            var rem = res.RemainingQty;
            if (rem <= 0m) continue;

            var take = Math.Min(remaining, rem);
            res.ConsumedQty += take;
            if (res.RemainingQty <= 0m)
            {
                res.Status = InventoryReservationStatuses.Consumed;
            }
            state.MarkReservationModified(res, operatorId, now);
            consumedReservations.Add(new PostingReservationConsumption(res.Id, take));
            remaining -= take;
        }
    }

    private async Task<string> FormatMaterialPrefixAsync(long materialId, string? lotNo, CancellationToken ct)
    {
        if (materialId <= 0)
        {
            return string.Empty;
        }

        string label;
        try
        {
            if (db.DbMaintenance.IsAnyTable("md_material", false))
            {
                var mat = await db.Queryable<MdMaterial>()
                    .Where(m => m.Id == materialId)
                    .Select(m => new { m.Code, m.Name })
                    .FirstAsync(ct);
                label = mat is not null
                    ? (string.IsNullOrWhiteSpace(mat.Name) ? mat.Code : $"{mat.Code} {mat.Name}".Trim())
                    : $"#{materialId}";
            }
            else
            {
                label = $"#{materialId}";
            }
        }
        catch
        {
            label = $"#{materialId}";
        }

        var lotPart = string.IsNullOrWhiteSpace(lotNo) ? string.Empty : $"（批号：{lotNo.Trim()}）";
        return $"物料「{label}」{lotPart}";
    }

    private static string FormatQty(decimal value)
        => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static string? NormalizeText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed record ReversalContext(
        InvPosting OriginalPosting,
        IReadOnlyList<PostingCommand> OriginalCommands,
        PostingBatchResult OriginalResult,
        IReadOnlyDictionary<long, InvLedger> LedgersById);

    private sealed class KernelExecutionState(
        long tenantId,
        IReadOnlyList<InventoryDimensionKey> sortedDimensions,
        SortedSet<(long WarehouseId, long LocationId)> touchedLocations,
        Dictionary<InventoryDimensionKey, InvBalance> balances,
        Dictionary<long, InvLock> locksById,
        Dictionary<long, InvReservation> reservationsById,
        Dictionary<long, InvInTransit> transitsById)
    {
        public IReadOnlyList<InventoryDimensionKey> SortedDimensions { get; } = sortedDimensions;
        public SortedSet<(long WarehouseId, long LocationId)> TouchedLocations { get; } = touchedLocations;

        public List<InvBalance> NewBalances { get; } = [];
        public HashSet<InvBalance> ModifiedBalances { get; } = [];
        public List<InvLock> NewLocks { get; } = [];
        public HashSet<InvLock> ModifiedLocks { get; } = [];
        public HashSet<InvReservation> ModifiedReservations { get; } = [];
        public List<InvInTransit> NewTransits { get; } = [];
        public HashSet<InvInTransit> ModifiedTransits { get; } = [];
        public List<InvLedger> NewLedgers { get; } = [];
        public List<InvLedgerBarcode> NewLedgerBarcodes { get; } = [];
        public List<InvPosting> ReversedPostings { get; } = [];

        public InvBalance? TryGetBalance(InventoryDimensionKey key)
            => balances.TryGetValue(key, out var bal) ? bal : null;

        public InvBalance GetOrCreateBalance(InventoryDimensionKey key, long operatorId, DateTime now)
        {
            if (balances.TryGetValue(key, out var existing))
            {
                return existing;
            }

            var created = new InvBalance
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = operatorId,
                CreatedAt = now,
                UpdatedBy = operatorId,
                UpdatedAt = now,
                IsDeleted = false,
                MaterialId = key.MaterialId,
                WarehouseId = key.WarehouseId,
                LocationId = key.LocationId,
                LotNo = key.NormalizedLotNo,
                OnHand = 0m,
                Locked = 0m,
                NeedsCheck = false,
                FirstInDate = null,
                Version = 1
            };

            balances[key] = created;
            NewBalances.Add(created);
            return created;
        }

        public void TouchBalance(InvBalance balance, long operatorId, DateTime now)
        {
            if (!NewBalances.Contains(balance))
            {
                balance.Version += 1;
                balance.UpdatedBy = operatorId;
                balance.UpdatedAt = now;
                ModifiedBalances.Add(balance);
            }
            else
            {
                balance.UpdatedBy = operatorId;
                balance.UpdatedAt = now;
            }
        }

        public void AddNewLock(InvLock lk)
        {
            locksById[lk.Id] = lk;
            NewLocks.Add(lk);
        }

        public InvLock? TryGetLock(long lockId)
            => locksById.TryGetValue(lockId, out var lk) ? lk : null;

        public List<InvLock> GetActiveLocks(InventoryDimensionKey key, IReadOnlySet<string>? reasons)
            => locksById.Values
                .Where(l => l.MaterialId == key.MaterialId
                         && l.WarehouseId == key.WarehouseId
                         && l.LocationId == key.LocationId
                         && l.LotNo == key.LotNo
                         && l.Status != InventoryLockStatuses.Released
                         && l.Qty > l.ReleasedQty
                         && (reasons is null || reasons.Contains(l.Reason)))
                .OrderBy(l => l.LockedAt)
                .ThenBy(l => l.Id)
                .ToList();

        public void MarkLockModified(InvLock lk, long operatorId, DateTime now)
        {
            lk.UpdatedBy = operatorId;
            lk.UpdatedAt = now;
            if (!NewLocks.Contains(lk))
            {
                ModifiedLocks.Add(lk);
            }
        }

        public InvReservation? TryGetReservation(long reservationId)
            => reservationsById.TryGetValue(reservationId, out var res) ? res : null;

        public List<InvReservation> GetActiveReservations(
            InventoryDimensionKey key,
            string sourcePage,
            long sourceId,
            long? sourceLineId)
            => reservationsById.Values
                .Where(r => r.MaterialId == key.MaterialId
                         && r.WarehouseId == key.WarehouseId
                         && r.LocationId == key.LocationId
                         && r.LotNo == key.LotNo
                         && string.Equals(r.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                         && r.RemainingQty > 0m
                         && string.Equals(r.SourcePage, sourcePage, StringComparison.OrdinalIgnoreCase)
                         && r.SourceId == sourceId
                         && (!sourceLineId.HasValue || sourceLineId.Value <= 0 || r.SourceLineId == sourceLineId.Value))
                .OrderBy(r => r.ReservedAt)
                .ThenBy(r => r.Id)
                .ToList();

        public void MarkReservationModified(InvReservation res, long operatorId, DateTime now)
        {
            res.UpdatedBy = operatorId;
            res.UpdatedAt = now;
            ModifiedReservations.Add(res);
        }

        public void AddNewTransit(InvInTransit transit)
        {
            transitsById[transit.Id] = transit;
            NewTransits.Add(transit);
        }

        public InvInTransit? TryGetTransit(long transitId)
            => transitsById.TryGetValue(transitId, out var tr) ? tr : null;

        public InvInTransit? FindOpenTransit(long materialId, string lotNo, long toWarehouseId, long sourceId, long? sourceLineId)
            => transitsById.Values
                .Where(t => t.MaterialId == materialId
                         && t.LotNo == lotNo
                         && t.ToWarehouseId == toWarehouseId
                         && (t.Status == InventoryInTransitStatuses.Open || t.Status == InventoryInTransitStatuses.Partial)
                         && (sourceId <= 0 || t.SourceId == sourceId)
                         && (!sourceLineId.HasValue || t.SourceLineId == sourceLineId.Value))
                .OrderBy(t => t.DispatchedAt)
                .ThenBy(t => t.Id)
                .FirstOrDefault();

        public void MarkTransitModified(InvInTransit tr, long operatorId, DateTime now)
        {
            tr.UpdatedBy = operatorId;
            tr.UpdatedAt = now;
            if (!NewTransits.Contains(tr))
            {
                ModifiedTransits.Add(tr);
            }
        }

        public void MarkPostingReversed(InvPosting posting, long operatorId, DateTime now)
        {
            posting.UpdatedBy = operatorId;
            posting.UpdatedAt = now;
            ReversedPostings.Add(posting);
        }
    }
}
