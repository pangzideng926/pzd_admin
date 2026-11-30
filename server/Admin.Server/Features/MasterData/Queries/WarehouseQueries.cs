using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>仓库、库区与库位基础查询与校验服务实现。</summary>
public sealed class WarehouseQueries(ISqlSugarClient db) : IWarehouseQueries
{
    public Task<MdWarehouse?> GetWarehouseByIdAsync(long id, CancellationToken ct = default)
        => db.Queryable<MdWarehouse>().Where(w => w.Id == id).FirstAsync(ct)!;

    public async Task<MdWarehouse?> GetWarehouseByCodeAsync(string code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var normalized = code.Trim();
        return await db.Queryable<MdWarehouse>().Where(w => w.Code == normalized).FirstAsync(ct);
    }

    public Task<MdZone?> GetZoneByIdAsync(long id, CancellationToken ct = default)
        => db.Queryable<MdZone>().Where(z => z.Id == id).FirstAsync(ct)!;

    public Task<MdLocation?> GetLocationByIdAsync(long id, CancellationToken ct = default)
        => db.Queryable<MdLocation>().Where(l => l.Id == id).FirstAsync(ct)!;

    public async Task<MdLocation?> GetDefaultLocationAsync(long warehouseId, CancellationToken ct = default)
        => await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouseId && l.IsDefault && l.Status == MasterDataStatus.Enabled)
            .OrderBy(l => l.Id, OrderByType.Asc)
            .FirstAsync(ct);

    public async Task<IReadOnlyList<MdLocation>> GetLocationsByWarehouseAsync(
        long warehouseId,
        bool enabledOnly = true,
        CancellationToken ct = default)
    {
        var query = db.Queryable<MdLocation>().Where(l => l.WarehouseId == warehouseId);
        if (enabledOnly)
        {
            query = query.Where(l => l.Status == MasterDataStatus.Enabled);
        }

        return await query.OrderBy(l => l.IsDefault, OrderByType.Desc).OrderBy(l => l.Code, OrderByType.Asc).ToListAsync(ct);
    }

    public async Task<(MdWarehouse Warehouse, MdLocation Location)> EnsureLocationBelongsToWarehouseAsync(
        long locationId,
        long warehouseId,
        CancellationToken ct = default)
    {
        var wh = await GetWarehouseByIdAsync(warehouseId, ct)
            ?? throw new BizException("仓库不存在", 404, 404);
        if (wh.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"仓库 '{wh.Code}' 已停用", 422, 422);
        }

        var loc = await GetLocationByIdAsync(locationId, ct)
            ?? throw new BizException("库位不存在", 404, 404);
        if (loc.WarehouseId != warehouseId)
        {
            throw new BizException($"库位 '{loc.Code}' 不属于仓库 '{wh.Code}'", 422, 422);
        }

        if (loc.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"库位 '{loc.Code}' 已停用", 422, 422);
        }

        return (wh, loc);
    }
}
