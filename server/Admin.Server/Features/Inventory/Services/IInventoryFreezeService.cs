using Admin.Server.Features.Inventory.Entities;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 盘点冻结服务契约（Spec §11.9）。
/// </summary>
public interface IInventoryFreezeService
{
    Task<InvFreeze> FreezeWarehouseAsync(
        long stocktakeId,
        string stocktakeNo,
        long warehouseId,
        string? remark = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<InvFreeze>> FreezeLocationsAsync(
        long stocktakeId,
        string stocktakeNo,
        long warehouseId,
        IReadOnlyCollection<long> locationIds,
        string? remark = null,
        CancellationToken ct = default);

    Task<int> UnfreezeByStocktakeAsync(
        long stocktakeId,
        string? remark = null,
        CancellationToken ct = default);

    Task EnsureNotFrozenAsync(
        long warehouseId,
        long? locationId,
        long? allowedStocktakeId = null,
        CancellationToken ct = default);
}
