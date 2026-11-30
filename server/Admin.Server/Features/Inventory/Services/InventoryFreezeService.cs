using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 盘点冻结服务实现（Spec §11.9）：
/// 1. 维护 <c>inv_freeze</c> 冻结与解冻记录（兼容 <c>DefaultLocationFreezeChecker</c>）；
/// 2. 过账前校验盘点冻结（支持指定 <c>allowedStocktakeId</c> 豁免）及物理仓库/库区/库位停用与常规冻结标记。
/// </summary>
public sealed class InventoryFreezeService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IInventoryFreezeService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<InvFreeze> FreezeWarehouseAsync(
        long stocktakeId,
        string stocktakeNo,
        long warehouseId,
        string? remark = null,
        CancellationToken ct = default)
    {
        ValidateStocktakeArgs(stocktakeId, stocktakeNo, warehouseId);
        var (tenantId, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await EnsurePhysicalWarehouseUsableAsync(warehouseId, ct);

            var activeFreezes = await db.Queryable<InvFreeze>()
                .Where(f => f.WarehouseId == warehouseId && f.Status == InventoryFreezeStatuses.Frozen)
                .ToListAsync(ct);

            var sameWarehouseFreeze = activeFreezes
                .FirstOrDefault(f => f.StocktakeId == stocktakeId && !f.LocationId.HasValue);
            if (sameWarehouseFreeze is not null)
            {
                return sameWarehouseFreeze;
            }

            if (activeFreezes.Any(f => f.StocktakeId != stocktakeId))
            {
                throw new BizException("目标仓库或下属库位已被其他盘点单冻结", 422, 422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var freeze = new InvFreeze
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                StocktakeId = stocktakeId,
                StocktakeNo = stocktakeNo.Trim(),
                WarehouseId = warehouseId,
                LocationId = null,
                Status = InventoryFreezeStatuses.Frozen,
                FrozenBy = userId,
                FrozenAt = now,
                Remark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim()
            };

            await db.Insertable(freeze).ExecuteCommandAsync(ct);
            return freeze;
        }, ct);
    }

    public async Task<IReadOnlyList<InvFreeze>> FreezeLocationsAsync(
        long stocktakeId,
        string stocktakeNo,
        long warehouseId,
        IReadOnlyCollection<long> locationIds,
        string? remark = null,
        CancellationToken ct = default)
    {
        ValidateStocktakeArgs(stocktakeId, stocktakeNo, warehouseId);
        ArgumentNullException.ThrowIfNull(locationIds);

        var distinctLocationIds = locationIds.Where(id => id > 0).Distinct().OrderBy(id => id).ToList();
        if (distinctLocationIds.Count == 0)
        {
            throw new BizException("请指定至少一个待冻结库位", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await EnsurePhysicalWarehouseUsableAsync(warehouseId, ct);

            if (db.DbMaintenance.IsAnyTable("md_location", false))
            {
                var locations = (await db.Queryable<MdLocation>()
                        .Where(l => distinctLocationIds.Contains(l.Id))
                        .ToListAsync(ct))
                    .ToDictionary(l => l.Id);

                foreach (var locId in distinctLocationIds)
                {
                    if (!locations.TryGetValue(locId, out var loc))
                    {
                        throw new BizException($"库位 {locId} 不存在", 422, 422);
                    }

                    if (loc.WarehouseId != warehouseId)
                    {
                        throw new BizException($"库位「{loc.Code}」不属于指定仓库", 422, 422);
                    }
                }
            }

            var activeFreezes = await db.Queryable<InvFreeze>()
                .Where(f => f.WarehouseId == warehouseId && f.Status == InventoryFreezeStatuses.Frozen)
                .ToListAsync(ct);

            var result = new List<InvFreeze>(distinctLocationIds.Count);
            var toInsert = new List<InvFreeze>();
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var normalizedNo = stocktakeNo.Trim();
            var normalizedRemark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();

            foreach (var locId in distinctLocationIds)
            {
                var conflict = activeFreezes.FirstOrDefault(f =>
                    f.StocktakeId != stocktakeId && (!f.LocationId.HasValue || f.LocationId == locId));
                if (conflict is not null)
                {
                    throw new BizException("目标库位已被其他盘点单冻结", 422, 422);
                }

                var existing = activeFreezes.FirstOrDefault(f =>
                    f.StocktakeId == stocktakeId && (!f.LocationId.HasValue || f.LocationId == locId));
                if (existing is not null)
                {
                    result.Add(existing);
                    continue;
                }

                var freeze = new InvFreeze
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    StocktakeId = stocktakeId,
                    StocktakeNo = normalizedNo,
                    WarehouseId = warehouseId,
                    LocationId = locId,
                    Status = InventoryFreezeStatuses.Frozen,
                    FrozenBy = userId,
                    FrozenAt = now,
                    Remark = normalizedRemark
                };

                toInsert.Add(freeze);
                result.Add(freeze);
            }

            if (toInsert.Count > 0)
            {
                foreach (var chunk in toInsert.Chunk(50))
                {
                    await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
                }
            }

            return (IReadOnlyList<InvFreeze>)result;
        }, ct);
    }

    public async Task<int> UnfreezeByStocktakeAsync(
        long stocktakeId,
        string? remark = null,
        CancellationToken ct = default)
    {
        if (stocktakeId <= 0)
        {
            throw new BizException("盘点单 ID 无效", 422, 422);
        }

        var (_, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var active = await db.Queryable<InvFreeze>()
                .Where(f => f.StocktakeId == stocktakeId && f.Status == InventoryFreezeStatuses.Frozen)
                .OrderBy(f => f.Id)
                .ToListAsync(ct);

            if (active.Count == 0)
            {
                return 0;
            }

            await dbLockManager.LockRowsAsync(db, "inv_freeze", active.Select(f => f.Id), ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var normalizedRemark = string.IsNullOrWhiteSpace(remark) ? null : remark.Trim();

            foreach (var item in active)
            {
                item.Status = InventoryFreezeStatuses.Unfrozen;
                item.UnfrozenBy = userId;
                item.UnfrozenAt = now;
                if (normalizedRemark is not null)
                {
                    item.Remark = normalizedRemark;
                }

                item.UpdatedBy = userId;
                item.UpdatedAt = now;

                await db.Updateable(item)
                    .UpdateColumns(f => new
                    {
                        f.Status,
                        f.UnfrozenBy,
                        f.UnfrozenAt,
                        f.Remark,
                        f.UpdatedBy,
                        f.UpdatedAt
                    })
                    .ExecuteCommandAsync(ct);
            }

            return active.Count;
        }, ct);
    }

    public async Task EnsureNotFrozenAsync(
        long warehouseId,
        long? locationId,
        long? allowedStocktakeId = null,
        CancellationToken ct = default)
    {
        if (warehouseId <= 0)
        {
            throw new BizException("仓库 ID 无效", 422, 422);
        }

        // 1. 盘点冻结校验（Spec §11.9）
        var activeFreezes = await db.Queryable<InvFreeze>()
            .Where(f => f.WarehouseId == warehouseId && f.Status == InventoryFreezeStatuses.Frozen)
            .WhereIF(locationId.HasValue, f => f.LocationId == null || f.LocationId == locationId!.Value)
            .WhereIF(!locationId.HasValue, f => f.LocationId == null)
            .ToListAsync(ct);

        if (activeFreezes.Any(f => !allowedStocktakeId.HasValue || f.StocktakeId != allowedStocktakeId.Value))
        {
            throw new BizException("库位盘点中，不允许执行普通过账", 422, 422);
        }

        // 2. 物理仓库 / 库区 / 库位停用与常规冻结标记校验
        await EnsurePhysicalWarehouseUsableAsync(warehouseId, ct);

        if (locationId.HasValue && db.DbMaintenance.IsAnyTable("md_location", false))
        {
            var loc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == locationId.Value)
                .FirstAsync(ct)
                ?? throw new BizException("库位不存在", 422, 422);

            if (loc.WarehouseId != warehouseId)
            {
                throw new BizException($"库位「{loc.Code}」不属于指定仓库", 422, 422);
            }

            if (loc.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"库位「{loc.Code}」已停用", 422, 422);
            }

            if (loc.IsFrozen)
            {
                throw new BizException($"库位「{loc.Code}」已冻结", 422, 422);
            }

            if (loc.ZoneId.HasValue && db.DbMaintenance.IsAnyTable("md_zone", false))
            {
                var zone = await db.Queryable<MdZone>()
                    .Where(z => z.Id == loc.ZoneId.Value)
                    .FirstAsync(ct);

                if (zone is null || zone.Status != MasterDataStatus.Enabled)
                {
                    throw new BizException("所属库区不存在或已停用", 422, 422);
                }

                if (zone.IsFrozen)
                {
                    throw new BizException($"库区「{zone.Code}」已冻结", 422, 422);
                }
            }
        }
    }

    private async Task EnsurePhysicalWarehouseUsableAsync(long warehouseId, CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("md_warehouse", false))
        {
            return;
        }

        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == warehouseId)
            .FirstAsync(ct)
            ?? throw new BizException("所属仓库不存在或已停用", 422, 422);

        if (wh.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"仓库「{wh.Code}」已停用", 422, 422);
        }
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);

    private static void ValidateStocktakeArgs(long stocktakeId, string stocktakeNo, long warehouseId)
    {
        if (stocktakeId <= 0)
        {
            throw new BizException("盘点单 ID 无效", 422, 422);
        }

        if (string.IsNullOrWhiteSpace(stocktakeNo))
        {
            throw new BizException("盘点单号不能为空", 422, 422);
        }

        if (warehouseId <= 0)
        {
            throw new BizException("仓库 ID 无效", 422, 422);
        }
    }
}
