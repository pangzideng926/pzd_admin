using System.Globalization;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// 场景默认仓位解析服务（Spec §9.3）：
/// 1. 物料场景默认仓位按优先级 1~5 逐个尝试，自动跳过停用或冻结的库位/库区，支持库区默认；
/// 2. 回落物料预设仓位（DefaultLocationId / DefaultWarehouseId）；
/// 3. 回落单据上的仓库的默认库位；
/// 4. 均不可用时返回 null，由用户手工选择。
/// </summary>
public sealed class SceneLocationQueryService(
    ISqlSugarClient db,
    ILocationFreezeChecker freezeChecker) : ISceneLocationQueryService
{
    public Task<SceneDefaultLocation?> ResolveSceneLocationAsync(
        SceneDefaultResolveContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var sceneCode = ExtractSceneCode(context);
        return ResolveSceneLocationAsync(
            context.MaterialId,
            sceneCode,
            context.WarehouseId,
            context.OrgId,
            ct);
    }

    public async Task<SceneDefaultLocation?> ResolveSceneLocationAsync(
        long? materialId,
        string? sceneCode,
        long? warehouseId = null,
        long? orgId = null,
        CancellationToken ct = default)
    {
        var normalizedScene = MaterialLocationScenes.Normalize(sceneCode);

        // 1. 物料场景默认仓位（按优先级升序尝试，跳过停用或冻结）
        if (materialId.HasValue && materialId.Value > 0 && !string.IsNullOrWhiteSpace(normalizedScene))
        {
            var sceneRules = await db.Queryable<MdMaterialLocation>()
                .Where(ml => ml.HeaderId == materialId.Value && ml.SceneCode == normalizedScene)
                .OrderBy(ml => ml.Priority, OrderByType.Asc)
                .OrderBy(ml => ml.Sort, OrderByType.Asc)
                .OrderBy(ml => ml.Id, OrderByType.Asc)
                .ToListAsync(ct);

            foreach (var rule in sceneRules)
            {
                var resolved = await TryResolveRuleAsync(rule, ct);
                if (resolved is not null)
                {
                    return resolved;
                }
            }
        }

        // 2. 物料预设仓位（DefaultLocationId / DefaultWarehouseId）
        if (materialId.HasValue && materialId.Value > 0)
        {
            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == materialId.Value && m.Status == MasterDataStatus.Enabled)
                .FirstAsync(ct);

            if (material is not null)
            {
                if (material.DefaultLocationId.HasValue)
                {
                    var byPresetLoc = await TryResolveSpecificLocationAsync(material.DefaultLocationId.Value, ct);
                    if (byPresetLoc is not null)
                    {
                        return byPresetLoc;
                    }
                }

                if (material.DefaultWarehouseId.HasValue)
                {
                    var byPresetWh = await TryResolveWarehouseDefaultAsync(material.DefaultWarehouseId.Value, ct);
                    if (byPresetWh is not null)
                    {
                        return byPresetWh;
                    }
                }
            }
        }

        // 3. 单据上的仓库的默认库位
        if (warehouseId.HasValue && warehouseId.Value > 0)
        {
            var byDocWh = await TryResolveWarehouseDefaultAsync(warehouseId.Value, ct);
            if (byDocWh is not null)
            {
                return byDocWh;
            }
        }

        return null;
    }

    private async Task<SceneDefaultLocation?> TryResolveRuleAsync(MdMaterialLocation rule, CancellationToken ct)
    {
        if (rule.LocationId.HasValue && rule.LocationId.Value > 0)
        {
            return await TryResolveSpecificLocationAsync(rule.LocationId.Value, ct);
        }

        if (rule.ZoneId.HasValue && rule.ZoneId.Value > 0)
        {
            return await TryResolveZoneDefaultAsync(rule.ZoneId.Value, ct);
        }

        if (rule.WarehouseId > 0)
        {
            return await TryResolveWarehouseDefaultAsync(rule.WarehouseId, ct);
        }

        return null;
    }

    private async Task<SceneDefaultLocation?> TryResolveSpecificLocationAsync(long locationId, CancellationToken ct)
    {
        var check = await freezeChecker.CheckLocationAsync(locationId, ct);
        if (!check.IsAvailable)
        {
            return null;
        }

        var loc = await db.Queryable<MdLocation>().Where(l => l.Id == locationId).FirstAsync(ct);
        if (loc is null)
        {
            return null;
        }

        var wh = await db.Queryable<MdWarehouse>().Where(w => w.Id == loc.WarehouseId).FirstAsync(ct);
        if (wh is null)
        {
            return null;
        }

        return new SceneDefaultLocation(
            WarehouseId: wh.Id,
            ZoneId: loc.ZoneId,
            LocationId: loc.Id,
            WarehouseCode: wh.Code,
            LocationCode: loc.Code);
    }

    private async Task<SceneDefaultLocation?> TryResolveZoneDefaultAsync(long zoneId, CancellationToken ct)
    {
        var zoneCheck = await freezeChecker.CheckZoneAsync(zoneId, ct);
        if (!zoneCheck.IsAvailable)
        {
            return null;
        }

        var zone = await db.Queryable<MdZone>().Where(z => z.Id == zoneId).FirstAsync(ct);
        if (zone is null)
        {
            return null;
        }

        var wh = await db.Queryable<MdWarehouse>().Where(w => w.Id == zone.WarehouseId).FirstAsync(ct);
        if (wh is null || wh.Status != MasterDataStatus.Enabled)
        {
            return null;
        }

        var zoneLocations = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == wh.Id && l.ZoneId == zone.Id)
            .OrderBy(l => l.IsDefault, OrderByType.Desc)
            .OrderBy(l => l.Id, OrderByType.Asc)
            .ToListAsync(ct);

        if (zoneLocations.Count == 0)
        {
            return new SceneDefaultLocation(
                WarehouseId: wh.Id,
                ZoneId: zone.Id,
                LocationId: null,
                WarehouseCode: wh.Code,
                LocationCode: null);
        }

        var checks = await freezeChecker.CheckLocationsAsync(zoneLocations.Select(l => l.Id).ToList(), ct);
        foreach (var loc in zoneLocations)
        {
            if (checks.TryGetValue(loc.Id, out var res) && res.IsAvailable)
            {
                return new SceneDefaultLocation(
                    WarehouseId: wh.Id,
                    ZoneId: zone.Id,
                    LocationId: loc.Id,
                    WarehouseCode: wh.Code,
                    LocationCode: loc.Code);
            }
        }

        return null;
    }

    private async Task<SceneDefaultLocation?> TryResolveWarehouseDefaultAsync(long warehouseId, CancellationToken ct)
    {
        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == warehouseId && w.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct);

        if (wh is null)
        {
            return null;
        }

        var defaultLoc = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == wh.Id && l.IsDefault)
            .OrderBy(l => l.Id, OrderByType.Asc)
            .FirstAsync(ct);

        if (defaultLoc is not null)
        {
            var check = await freezeChecker.CheckLocationAsync(defaultLoc.Id, ct);
            return check.IsAvailable
                ? new SceneDefaultLocation(wh.Id, defaultLoc.ZoneId, defaultLoc.Id, wh.Code, defaultLoc.Code)
                : null;
        }

        if (!wh.LocationRequired)
        {
            return new SceneDefaultLocation(wh.Id, null, null, wh.Code, null);
        }

        return null;
    }

    private static string? ExtractSceneCode(SceneDefaultResolveContext context)
    {
        var fromLine = ReadDictString(context.SourceLine, "scene_code") ?? ReadDictString(context.SourceLine, "sceneCode");
        if (!string.IsNullOrWhiteSpace(fromLine))
        {
            return fromLine;
        }

        var fromHeader = ReadDictString(context.SourceHeader, "scene_code") ?? ReadDictString(context.SourceHeader, "sceneCode");
        return !string.IsNullOrWhiteSpace(fromHeader) ? fromHeader : context.SceneCode;
    }

    private static string? ReadDictString(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !dict.TryGetValue(key, out var val) || val is null)
        {
            return null;
        }

        return Convert.ToString(val, CultureInfo.InvariantCulture);
    }
}
