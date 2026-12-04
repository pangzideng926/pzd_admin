using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存预留服务实现（S1 B1-01）：
/// 1. 基于 <see cref="IDbLockManager.ExecuteImmediateAsync"/> 与按维度升序锁行保证高并发下绝不超预留；
/// 2. 严格维护 <c>inv_balance.reserved == SUM(active inv_reservation remaining)</c> 守恒。
/// </summary>
public sealed class InventoryReservationService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    IInventoryFreezeService freezeService,
    IParamResolver paramResolver,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IInventoryReservationService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<bool> IsReservationEnabledAsync(
        long tenantId,
        long? warehouseId = null,
        CancellationToken ct = default)
    {
        IDisposable? tenantScope = null;
        if (tenantId > 0 && currentTenant.TenantId != tenantId)
        {
            tenantScope = currentTenant.Change(tenantId);
        }

        using (tenantScope)
        {
            var ctx = warehouseId is > 0
                ? new ParamResolveContext(WarehouseId: warehouseId.Value)
                : ParamResolveContext.Empty;

            try
            {
                return await paramResolver.GetAsync<bool>(InventoryParamKeys.EnableReservation, ctx, ct);
            }
            catch (BizException ex) when (ex.Code == 404)
            {
                return false;
            }
        }
    }

    public async Task<InvReservationDto> ReserveAsync(
        ReserveStockRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var list = await ReserveBatchAsync([request], ct);
        return list[0];
    }

    public async Task<IReadOnlyList<InvReservationDto>> ReserveBatchAsync(
        IReadOnlyList<ReserveStockRequest> requests,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            return [];
        }

        foreach (var req in requests)
        {
            ValidateReserveRequest(req);
        }

        var (tenantId, userId) = ResolveActor();

        var created = await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var touchedLocations = requests
                .Select(r => (r.WarehouseId, r.LocationId))
                .Distinct()
                .OrderBy(x => x.WarehouseId)
                .ThenBy(x => x.LocationId)
                .ToList();

            foreach (var (whId, locId) in touchedLocations)
            {
                await freezeService.EnsureNotFrozenAsync(whId, locId, null, ct);
            }

            var sortedDimensions = requests
                .Select(r => new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo).Normalize())
                .Distinct()
                .OrderBy(k => k)
                .ToList();

            var balancesByDim = await LoadAndLockBalancesAsync(sortedDimensions, ct);
            var modifiedBalances = new HashSet<InvBalance>();
            var newReservations = new List<InvReservation>(requests.Count);

            foreach (var req in requests)
            {
                var key = new InventoryDimensionKey(req.MaterialId, req.WarehouseId, req.LocationId, req.LotNo).Normalize();
                balancesByDim.TryGetValue(key, out var bal);

                if (bal is not null && bal.NeedsCheck)
                {
                    var matPrefix = await FormatMaterialPrefixAsync(req.MaterialId, req.LotNo, ct);
                    throw new BizException($"{matPrefix}当前维度库存待核，可用量为 0，无法建立预留", 422, 422);
                }

                var available = bal?.Available ?? 0m;
                if (bal is null || available < req.Qty)
                {
                    var matPrefix = await FormatMaterialPrefixAsync(req.MaterialId, req.LotNo, ct);
                    throw new BizException($"{matPrefix}可用不足，无法预留：当前可用 {FormatQty(available)}，请求预留 {FormatQty(req.Qty)}", 422, 422);
                }

                bal.Reserved += req.Qty;
                bal.Version += 1;
                bal.UpdatedBy = userId;
                bal.UpdatedAt = now;
                modifiedBalances.Add(bal);

                var res = new InvReservation
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    WarehouseId = key.WarehouseId,
                    LocationId = key.LocationId,
                    MaterialId = key.MaterialId,
                    LotNo = key.NormalizedLotNo,
                    ReservedQty = req.Qty,
                    ConsumedQty = 0m,
                    ReleasedQty = 0m,
                    Status = InventoryReservationStatuses.Active,
                    SourcePage = req.SourcePage.Trim(),
                    SourceId = req.SourceId,
                    SourceLineId = req.SourceLineId,
                    SourceNo = NormalizeText(req.SourceNo),
                    ExpiresAt = req.ExpiresAt?.ToUniversalTime(),
                    ReservedBy = userId,
                    ReservedAt = now,
                    Remark = NormalizeText(req.Remark)
                };
                newReservations.Add(res);
            }

            await PersistBalanceUpdatesAsync(modifiedBalances, ct);
            foreach (var chunk in newReservations.Chunk(50))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            return newReservations;
        }, ct);

        return await MapReservationsAsync(created, ct);
    }

    public async Task<IReadOnlyList<PostingReservationConsumption>> ConsumeAsync(
        ConsumeReservationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Qty <= 0m)
        {
            throw new BizException("消耗预留数量必须大于 0", 422, 422);
        }

        if (request.ReservationId is not > 0
            && (string.IsNullOrWhiteSpace(request.SourcePage) || request.SourceId is not > 0))
        {
            throw new BizException("必须指定预留记录 ID 或来源单据标识", 422, 422);
        }

        var (_, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var normalizedLot = InventoryLotHelper.NormalizeLotNo(request.LotNo);
            var sourcePage = request.SourcePage?.Trim();

            var candidates = await db.Queryable<InvReservation>()
                .Where(r => r.Status == InventoryReservationStatuses.Active)
                .WhereIF(request.ReservationId is > 0, r => r.Id == request.ReservationId!.Value)
                .WhereIF(request.ReservationId is not > 0 && sourcePage != null && request.SourceId is > 0,
                    r => r.SourcePage == sourcePage! && r.SourceId == request.SourceId!.Value)
                .WhereIF(request.ReservationId is not > 0 && request.SourceLineId is > 0,
                    r => r.SourceLineId == request.SourceLineId!.Value)
                .WhereIF(request.MaterialId > 0, r => r.MaterialId == request.MaterialId)
                .WhereIF(request.WarehouseId > 0, r => r.WarehouseId == request.WarehouseId)
                .WhereIF(request.LocationId > 0, r => r.LocationId == request.LocationId)
                .WhereIF(request.MaterialId > 0 && request.WarehouseId > 0 && request.LocationId > 0,
                    r => r.LotNo == normalizedLot)
                .OrderBy(r => r.ReservedAt)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            var activeIds = candidates
                .Where(r => r.RemainingQty > 0m)
                .Select(r => r.Id)
                .OrderBy(id => id)
                .ToList();

            if (activeIds.Count == 0)
            {
                throw new BizException("未找到可消耗的有效库存预留记录", 422, 422);
            }

            await dbLockManager.LockRowsAsync(db, "inv_reservation", activeIds, ct);
            var lockedReservations = await db.Queryable<InvReservation>()
                .Where(r => activeIds.Contains(r.Id))
                .OrderBy(r => r.ReservedAt)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            var usable = lockedReservations
                .Where(r => r.Status == InventoryReservationStatuses.Active && r.RemainingQty > 0m)
                .ToList();

            var totalAvail = usable.Sum(r => r.RemainingQty);
            if (totalAvail < request.Qty)
            {
                var matId = request.MaterialId > 0 ? request.MaterialId : usable[0].MaterialId;
                var lot = !string.IsNullOrWhiteSpace(request.LotNo) ? request.LotNo : usable[0].LotNo;
                var matPrefix = await FormatMaterialPrefixAsync(matId, lot, ct);
                throw new BizException($"{matPrefix}预留余额不足：当前剩余 {FormatQty(totalAvail)}，请求消耗 {FormatQty(request.Qty)}", 422, 422);
            }

            var dims = usable
                .Select(r => new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo).Normalize())
                .Distinct()
                .OrderBy(k => k)
                .ToList();
            var balancesByDim = await LoadAndLockBalancesAsync(dims, ct);

            var remaining = request.Qty;
            var consumptions = new List<PostingReservationConsumption>();
            var modifiedBalances = new HashSet<InvBalance>();
            var modifiedReservations = new List<InvReservation>();

            foreach (var res in usable)
            {
                if (remaining <= 0m) break;
                var rem = res.RemainingQty;
                if (rem <= 0m) continue;

                var take = Math.Min(remaining, rem);
                var key = new InventoryDimensionKey(res.MaterialId, res.WarehouseId, res.LocationId, res.LotNo).Normalize();
                if (!balancesByDim.TryGetValue(key, out var bal) || bal.Reserved < take)
                {
                    throw new BizException("现存量预留字段不足，无法消耗预留", 422, 422);
                }

                bal.Reserved -= take;
                bal.Version += 1;
                bal.UpdatedBy = userId;
                bal.UpdatedAt = now;
                modifiedBalances.Add(bal);

                res.ConsumedQty += take;
                if (res.RemainingQty <= 0m)
                {
                    res.Status = InventoryReservationStatuses.Consumed;
                }
                res.UpdatedBy = userId;
                res.UpdatedAt = now;
                modifiedReservations.Add(res);

                consumptions.Add(new PostingReservationConsumption(res.Id, take));
                remaining -= take;
            }

            await PersistBalanceUpdatesAsync(modifiedBalances, ct);
            await PersistReservationUpdatesAsync(modifiedReservations, ct);

            return (IReadOnlyList<PostingReservationConsumption>)consumptions;
        }, ct);
    }

    public async Task<int> ReleaseBySourceAsync(
        string sourcePage,
        long sourceId,
        long? sourceLineId = null,
        string? remark = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePage) || sourceId <= 0)
        {
            return 0;
        }

        var normalizedPage = sourcePage.Trim();
        var (_, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var matchedIds = await db.Queryable<InvReservation>()
                .Where(r => r.SourcePage == normalizedPage
                         && r.SourceId == sourceId
                         && r.Status == InventoryReservationStatuses.Active)
                .WhereIF(sourceLineId is > 0, r => r.SourceLineId == sourceLineId!.Value)
                .OrderBy(r => r.Id)
                .Select(r => r.Id)
                .ToListAsync(ct);

            if (matchedIds.Count == 0)
            {
                return 0;
            }

            await dbLockManager.LockRowsAsync(db, "inv_reservation", matchedIds, ct);
            var reservations = await db.Queryable<InvReservation>()
                .Where(r => matchedIds.Contains(r.Id) && r.Status == InventoryReservationStatuses.Active)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            if (reservations.Count == 0)
            {
                return 0;
            }

            var dims = reservations
                .Select(r => new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo).Normalize())
                .Distinct()
                .OrderBy(k => k)
                .ToList();
            var balancesByDim = await LoadAndLockBalancesAsync(dims, ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var normalizedRemark = NormalizeText(remark);
            var modifiedBalances = new HashSet<InvBalance>();
            var modifiedReservations = new List<InvReservation>(reservations.Count);

            foreach (var res in reservations)
            {
                var rem = res.RemainingQty;
                if (rem > 0m)
                {
                    var key = new InventoryDimensionKey(res.MaterialId, res.WarehouseId, res.LocationId, res.LotNo).Normalize();
                    if (balancesByDim.TryGetValue(key, out var bal))
                    {
                        bal.Reserved = Math.Max(0m, bal.Reserved - rem);
                        bal.Version += 1;
                        bal.UpdatedBy = userId;
                        bal.UpdatedAt = now;
                        modifiedBalances.Add(bal);
                    }

                    res.ReleasedQty += rem;
                }

                res.Status = InventoryReservationStatuses.Released;
                res.ReleasedBy = userId;
                res.ReleasedAt = now;
                if (normalizedRemark is not null)
                {
                    res.Remark = string.IsNullOrWhiteSpace(res.Remark)
                        ? normalizedRemark
                        : $"{res.Remark}；释放：{normalizedRemark}";
                }
                res.UpdatedBy = userId;
                res.UpdatedAt = now;
                modifiedReservations.Add(res);
            }

            await PersistBalanceUpdatesAsync(modifiedBalances, ct);
            await PersistReservationUpdatesAsync(modifiedReservations, ct);

            return modifiedReservations.Count;
        }, ct);
    }

    public async Task<InvReservationDto> ReleaseByIdAsync(
        long reservationId,
        decimal? qty = null,
        string? remark = null,
        CancellationToken ct = default)
    {
        if (reservationId <= 0)
        {
            throw new BizException("预留记录 ID 无效", 422, 422);
        }

        if (qty.HasValue && qty.Value <= 0m)
        {
            throw new BizException("释放数量必须大于 0", 422, 422);
        }

        var (_, userId) = ResolveActor();

        var updated = await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "inv_reservation", [reservationId], ct);
            var res = await db.Queryable<InvReservation>()
                .Where(r => r.Id == reservationId)
                .FirstAsync(ct)
                ?? throw new BizException($"预留记录 {reservationId} 不存在", 404, 404);

            EnsureWarehouseAccess(res.WarehouseId);

            if (!string.Equals(res.Status, InventoryReservationStatuses.Active, StringComparison.OrdinalIgnoreCase)
                || res.RemainingQty <= 0m)
            {
                throw new BizException($"预留记录 {reservationId} 当前状态为 '{res.Status}'，无法释放", 422, 422);
            }

            var releaseQty = qty ?? res.RemainingQty;
            if (releaseQty > res.RemainingQty)
            {
                throw new BizException($"释放数量 {FormatQty(releaseQty)} 超出当前剩余预留量 {FormatQty(res.RemainingQty)}", 422, 422);
            }

            var dim = new InventoryDimensionKey(res.MaterialId, res.WarehouseId, res.LocationId, res.LotNo).Normalize();
            var balancesByDim = await LoadAndLockBalancesAsync([dim], ct);
            var now = _timeProvider.GetUtcNow().UtcDateTime;

            if (balancesByDim.TryGetValue(dim, out var bal))
            {
                bal.Reserved = Math.Max(0m, bal.Reserved - releaseQty);
                bal.Version += 1;
                bal.UpdatedBy = userId;
                bal.UpdatedAt = now;
                await PersistBalanceUpdatesAsync([bal], ct);
            }

            res.ReleasedQty += releaseQty;
            if (res.RemainingQty <= 0m)
            {
                res.Status = InventoryReservationStatuses.Released;
            }
            res.ReleasedBy = userId;
            res.ReleasedAt = now;
            var normalizedRemark = NormalizeText(remark);
            if (normalizedRemark is not null)
            {
                res.Remark = string.IsNullOrWhiteSpace(res.Remark)
                    ? normalizedRemark
                    : $"{res.Remark}；释放：{normalizedRemark}";
            }
            res.UpdatedBy = userId;
            res.UpdatedAt = now;

            await PersistReservationUpdatesAsync([res], ct);
            return res;
        }, ct);

        return (await MapReservationsAsync([updated], ct))[0];
    }

    public async Task<int> ExpireOverdueAsync(DateTime? asOfUtc = null, CancellationToken ct = default)
    {
        var cutoff = (asOfUtc ?? _timeProvider.GetUtcNow().UtcDateTime).ToUniversalTime();
        var (_, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var overdueIds = await db.Queryable<InvReservation>()
                .Where(r => r.Status == InventoryReservationStatuses.Active
                         && r.ExpiresAt != null
                         && r.ExpiresAt <= cutoff)
                .OrderBy(r => r.Id)
                .Select(r => r.Id)
                .ToListAsync(ct);

            if (overdueIds.Count == 0)
            {
                return 0;
            }

            await dbLockManager.LockRowsAsync(db, "inv_reservation", overdueIds, ct);
            var reservations = await db.Queryable<InvReservation>()
                .Where(r => overdueIds.Contains(r.Id) && r.Status == InventoryReservationStatuses.Active)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            if (reservations.Count == 0)
            {
                return 0;
            }

            var dims = reservations
                .Select(r => new InventoryDimensionKey(r.MaterialId, r.WarehouseId, r.LocationId, r.LotNo).Normalize())
                .Distinct()
                .OrderBy(k => k)
                .ToList();
            var balancesByDim = await LoadAndLockBalancesAsync(dims, ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var modifiedBalances = new HashSet<InvBalance>();

            foreach (var res in reservations)
            {
                var rem = res.RemainingQty;
                if (rem > 0m)
                {
                    var key = new InventoryDimensionKey(res.MaterialId, res.WarehouseId, res.LocationId, res.LotNo).Normalize();
                    if (balancesByDim.TryGetValue(key, out var bal))
                    {
                        bal.Reserved = Math.Max(0m, bal.Reserved - rem);
                        bal.Version += 1;
                        bal.UpdatedBy = userId;
                        bal.UpdatedAt = now;
                        modifiedBalances.Add(bal);
                    }
                }

                res.Status = InventoryReservationStatuses.Expired;
                res.ReleasedBy = userId;
                res.ReleasedAt = now;
                res.UpdatedBy = userId;
                res.UpdatedAt = now;
            }

            await PersistBalanceUpdatesAsync(modifiedBalances, ct);
            await PersistReservationUpdatesAsync(reservations, ct);

            return reservations.Count;
        }, ct);
    }

    public async Task<PagedResult<InvReservationDto>> GetPageAsync(
        InventoryReservationPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var lotNo = string.IsNullOrWhiteSpace(query.LotNo) ? null : query.LotNo.Trim();
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        var sourcePage = string.IsNullOrWhiteSpace(query.SourcePage) ? null : query.SourcePage.Trim();
        var sourceNo = string.IsNullOrWhiteSpace(query.SourceNo) ? null : query.SourceNo.Trim();
        var keyword = query.Keyword?.Trim();

        List<long>? keywordMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var hasWhScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var sugarQuery = db.Queryable<InvReservation>()
            .WhereIF(hasWhScope, r => allowedWhIds.Contains(r.WarehouseId))
            .WhereIF(query.MaterialId.HasValue, r => r.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.WarehouseId.HasValue, r => r.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue, r => r.LocationId == query.LocationId!.Value)
            .WhereIF(lotNo is not null, r => r.LotNo.Contains(lotNo!))
            .WhereIF(status is not null, r => r.Status == status!)
            .WhereIF(sourcePage is not null, r => r.SourcePage == sourcePage!)
            .WhereIF(sourceNo is not null, r => r.SourceNo != null && r.SourceNo.Contains(sourceNo!))
            .WhereIF(!string.IsNullOrEmpty(keyword), r =>
                r.LotNo.Contains(keyword!)
                || (r.SourceNo != null && r.SourceNo.Contains(keyword!))
                || (r.Remark != null && r.Remark.Contains(keyword!))
                || (keywordMatIds != null && keywordMatIds.Contains(r.MaterialId)))
            .OrderByDescending(r => r.ReservedAt)
            .OrderByDescending(r => r.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapReservationsAsync(items, ct);

        return new PagedResult<InvReservationDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<IReadOnlyList<InvReservationDto>> GetActiveBySourceAsync(
        string sourcePage,
        long sourceId,
        long? sourceLineId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePage) || sourceId <= 0)
        {
            return [];
        }

        var page = sourcePage.Trim();
        var rows = await db.Queryable<InvReservation>()
            .Where(r => r.SourcePage == page
                     && r.SourceId == sourceId
                     && r.Status == InventoryReservationStatuses.Active)
            .WhereIF(sourceLineId is > 0, r => r.SourceLineId == sourceLineId!.Value)
            .OrderBy(r => r.ReservedAt)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        return await MapReservationsAsync(rows, ct);
    }

    private async Task<Dictionary<InventoryDimensionKey, InvBalance>> LoadAndLockBalancesAsync(
        IReadOnlyList<InventoryDimensionKey> sortedDimensions,
        CancellationToken ct)
    {
        var result = new Dictionary<InventoryDimensionKey, InvBalance>();
        if (sortedDimensions.Count == 0)
        {
            return result;
        }

        var materialIds = sortedDimensions.Select(d => d.MaterialId).Distinct().ToList();
        var whIds = sortedDimensions.Select(d => d.WarehouseId).Distinct().ToList();
        var dimSet = sortedDimensions.ToHashSet();

        var candidateBalances = await db.Queryable<InvBalance>()
            .Where(b => materialIds.Contains(b.MaterialId) && whIds.Contains(b.WarehouseId))
            .ToListAsync(ct);

        var matched = candidateBalances
            .Where(b => dimSet.Contains(new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo)))
            .OrderBy(b => new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo))
            .ToList();

        if (matched.Count == 0)
        {
            return result;
        }

        var ids = matched.Select(b => b.Id).ToList();
        await dbLockManager.LockRowsAsync(db, "inv_balance", ids, ct);

        var reloaded = await db.Queryable<InvBalance>()
            .Where(b => ids.Contains(b.Id))
            .ToListAsync(ct);

        foreach (var b in reloaded)
        {
            result[new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo)] = b;
        }

        return result;
    }

    private async Task PersistBalanceUpdatesAsync(IEnumerable<InvBalance> balances, CancellationToken ct)
    {
        foreach (var bal in balances)
        {
            if (bal.Reserved < 0m || bal.Locked < 0m || bal.Locked + bal.Reserved > bal.OnHand)
            {
                throw new BizException("预留与锁定合计不能小于 0 或大于在库库存", 422, 422);
            }

            await db.Updateable(bal)
                .UpdateColumns(b => new { b.Reserved, b.Version, b.UpdatedBy, b.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task PersistReservationUpdatesAsync(IEnumerable<InvReservation> reservations, CancellationToken ct)
    {
        foreach (var res in reservations)
        {
            await db.Updateable(res)
                .UpdateColumns(r => new
                {
                    r.ConsumedQty,
                    r.ReleasedQty,
                    r.Status,
                    r.ReleasedBy,
                    r.ReleasedAt,
                    r.Remark,
                    r.UpdatedBy,
                    r.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task<IReadOnlyList<InvReservationDto>> MapReservationsAsync(
        IReadOnlyList<InvReservation> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var userIds = rows.Select(r => r.ReservedBy)
            .Concat(rows.Where(r => r.ReleasedBy.HasValue).Select(r => r.ReleasedBy!.Value))
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var materials = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);
        var warehouses = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
            .ToDictionary(w => w.Id);
        var locations = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
            .ToDictionary(l => l.Id);

        Dictionary<long, string> userNames = [];
        if (userIds.Count > 0 && db.DbMaintenance.IsAnyTable("sys_user", false))
        {
            using (db.WithoutDataScopeFilter())
            {
                var users = await db.Queryable<SysUser>()
                    .Where(u => userIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Name, u.Account })
                    .ToListAsync(ct);
                userNames = users.ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
            }
        }

        return rows.Select(r =>
        {
            materials.TryGetValue(r.MaterialId, out var mat);
            warehouses.TryGetValue(r.WarehouseId, out var wh);
            locations.TryGetValue(r.LocationId, out var loc);
            userNames.TryGetValue(r.ReservedBy, out var reservedByName);
            string? releasedByName = null;
            if (r.ReleasedBy.HasValue)
            {
                userNames.TryGetValue(r.ReleasedBy.Value, out releasedByName);
            }

            return new InvReservationDto
            {
                Id = r.Id,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                WarehouseId = r.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                LocationId = r.LocationId,
                LocationCode = loc?.Code ?? string.Empty,
                LotNo = r.LotNo,
                ReservedQty = r.ReservedQty,
                ConsumedQty = r.ConsumedQty,
                ReleasedQty = r.ReleasedQty,
                RemainingQty = r.RemainingQty,
                Status = r.Status,
                SourcePage = r.SourcePage,
                SourceId = r.SourceId,
                SourceLineId = r.SourceLineId,
                SourceNo = r.SourceNo,
                ExpiresAt = r.ExpiresAt,
                ReservedByName = reservedByName,
                ReservedAt = r.ReservedAt,
                ReleasedByName = releasedByName,
                ReleasedAt = r.ReleasedAt,
                Remark = r.Remark
            };
        }).ToList();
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
            throw new BizException("当前用户无权操作所选仓库的库存预留", 403, 403);
        }
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);

    private static void ValidateReserveRequest(ReserveStockRequest request)
    {
        if (request.MaterialId <= 0 || request.WarehouseId <= 0 || request.LocationId <= 0)
        {
            throw new BizException("物料、仓库和库位 ID 必须有效", 422, 422);
        }

        if (request.Qty <= 0m)
        {
            throw new BizException("预留数量必须大于 0", 422, 422);
        }

        if (string.IsNullOrWhiteSpace(request.SourcePage) || request.SourceId <= 0)
        {
            throw new BizException("预留来源单据页面和单据 ID 不能为空", 422, 422);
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
}
