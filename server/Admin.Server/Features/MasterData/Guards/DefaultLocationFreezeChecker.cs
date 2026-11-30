using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Guards;

/// <summary>
/// 库位/库区停用及冻结状态检查器默认实现（支持库位自身、所属库区、所属仓库及盘点冻结扩展点）。
/// </summary>
public sealed class DefaultLocationFreezeChecker(
    ISqlSugarClient db,
    IEnumerable<ILocationFreezeContributor>? contributors = null) : ILocationFreezeChecker
{
    public async Task<LocationFreezeCheckResult> CheckLocationAsync(long locationId, CancellationToken ct = default)
    {
        var map = await CheckLocationsAsync([locationId], ct);
        return map.TryGetValue(locationId, out var res)
            ? res
            : new LocationFreezeCheckResult(false, true, false, "库位不存在");
    }

    public async Task<IReadOnlyDictionary<long, LocationFreezeCheckResult>> CheckLocationsAsync(
        IReadOnlyList<long> locationIds,
        CancellationToken ct = default)
    {
        var distinctIds = locationIds.Where(id => id > 0).Distinct().ToList();
        var results = new Dictionary<long, LocationFreezeCheckResult>(distinctIds.Count);
        if (distinctIds.Count == 0)
        {
            return results;
        }

        var locations = await db.Queryable<MdLocation>()
            .Where(l => distinctIds.Contains(l.Id))
            .ToListAsync(ct);
        var locById = locations.ToDictionary(l => l.Id);

        var warehouseIds = locations.Select(l => l.WarehouseId).Distinct().ToList();
        var whById = warehouseIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await db.Queryable<MdWarehouse>().Where(w => warehouseIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var zoneIds = locations.Where(l => l.ZoneId.HasValue).Select(l => l.ZoneId!.Value).Distinct().ToList();
        var zoneById = zoneIds.Count == 0
            ? new Dictionary<long, MdZone>()
            : (await db.Queryable<MdZone>().Where(z => zoneIds.Contains(z.Id)).ToListAsync(ct))
                .ToDictionary(z => z.Id);

        var activeFreezeTable = db.DbMaintenance.IsAnyTable("inv_freeze", false);
        var contributorList = contributors?.ToList() ?? [];

        foreach (var id in distinctIds)
        {
            if (!locById.TryGetValue(id, out var loc))
            {
                results[id] = new LocationFreezeCheckResult(false, true, false, "库位不存在");
                continue;
            }

            if (!whById.TryGetValue(loc.WarehouseId, out var wh) || wh.Status != MasterDataStatus.Enabled)
            {
                results[id] = new LocationFreezeCheckResult(false, true, false, "所属仓库不存在或已停用");
                continue;
            }

            if (loc.Status != MasterDataStatus.Enabled)
            {
                results[id] = new LocationFreezeCheckResult(false, true, false, $"库位 '{loc.Code}' 已停用");
                continue;
            }

            if (loc.IsFrozen)
            {
                results[id] = new LocationFreezeCheckResult(false, false, true, $"库位 '{loc.Code}' 已冻结");
                continue;
            }

            if (loc.ZoneId.HasValue)
            {
                if (!zoneById.TryGetValue(loc.ZoneId.Value, out var zone) || zone.Status != MasterDataStatus.Enabled)
                {
                    results[id] = new LocationFreezeCheckResult(false, true, false, "所属库区不存在或已停用");
                    continue;
                }

                if (zone.IsFrozen)
                {
                    results[id] = new LocationFreezeCheckResult(false, false, true, $"库区 '{zone.Code}' 已冻结");
                    continue;
                }
            }

            LocationFreezeCheckResult? blocked = null;
            foreach (var contributor in contributorList)
            {
                var contributed = await contributor.CheckLocationAsync(loc.Id, loc.WarehouseId, loc.ZoneId, ct);
                if (contributed is { IsAvailable: false })
                {
                    blocked = contributed;
                    break;
                }
            }

            if (blocked is not null)
            {
                results[id] = blocked;
                continue;
            }

            if (activeFreezeTable && await IsFrozenInInventoryTableAsync(loc.TenantId, loc.WarehouseId, loc.Id))
            {
                results[id] = new LocationFreezeCheckResult(false, false, true, $"库位 '{loc.Code}' 盘点冻结中");
                continue;
            }

            results[id] = new LocationFreezeCheckResult(true, false, false, null);
        }

        return results;
    }

    public async Task<LocationFreezeCheckResult> CheckZoneAsync(long zoneId, CancellationToken ct = default)
    {
        var zone = await db.Queryable<MdZone>()
            .Where(z => z.Id == zoneId)
            .FirstAsync(ct);

        if (zone is null)
        {
            return new LocationFreezeCheckResult(false, true, false, "库区不存在");
        }

        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == zone.WarehouseId)
            .FirstAsync(ct);

        if (wh is null || wh.Status != MasterDataStatus.Enabled)
        {
            return new LocationFreezeCheckResult(false, true, false, "所属仓库不存在或已停用");
        }

        if (zone.Status != MasterDataStatus.Enabled)
        {
            return new LocationFreezeCheckResult(false, true, false, $"库区 '{zone.Code}' 已停用");
        }

        if (zone.IsFrozen)
        {
            return new LocationFreezeCheckResult(false, false, true, $"库区 '{zone.Code}' 已冻结");
        }

        return new LocationFreezeCheckResult(true, false, false, null);
    }

    private async Task<bool> IsFrozenInInventoryTableAsync(long tenantId, long warehouseId, long locationId)
    {
        var count = await db.Ado.GetIntAsync(
            "SELECT COUNT(1) FROM \"inv_freeze\" WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"status\" = 1 AND (\"location_id\" = @locationId OR (\"warehouse_id\" = @warehouseId AND \"location_id\" IS NULL))",
            new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@warehouseId", warehouseId),
                new SugarParameter("@locationId", locationId)
            });

        return count > 0;
    }
}
