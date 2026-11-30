using Admin.Server.Features.MasterData.Entities;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// 仓库、库区与库位基础查询与校验服务（Spec §9.3）。
/// </summary>
public interface IWarehouseQueries
{
    Task<MdWarehouse?> GetWarehouseByIdAsync(long id, CancellationToken ct = default);

    Task<MdWarehouse?> GetWarehouseByCodeAsync(string code, CancellationToken ct = default);

    Task<MdZone?> GetZoneByIdAsync(long id, CancellationToken ct = default);

    Task<MdLocation?> GetLocationByIdAsync(long id, CancellationToken ct = default);

    Task<MdLocation?> GetDefaultLocationAsync(long warehouseId, CancellationToken ct = default);

    Task<IReadOnlyList<MdLocation>> GetLocationsByWarehouseAsync(
        long warehouseId,
        bool enabledOnly = true,
        CancellationToken ct = default);

    Task<(MdWarehouse Warehouse, MdLocation Location)> EnsureLocationBelongsToWarehouseAsync(
        long locationId,
        long warehouseId,
        CancellationToken ct = default);
}
