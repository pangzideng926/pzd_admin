namespace Admin.Server.Features.MasterData.Guards;

/// <summary>库位/库区可用性及冻结状态检查结果。</summary>
public sealed record LocationFreezeCheckResult(
    bool IsAvailable,
    bool IsDisabled,
    bool IsFrozen,
    string? Reason = null);

/// <summary>
/// 库位冻结检查外部扩展点（供盘点冻结等库存模块接入）。
/// </summary>
public interface ILocationFreezeContributor
{
    Task<LocationFreezeCheckResult?> CheckLocationAsync(
        long locationId,
        long warehouseId,
        long? zoneId,
        CancellationToken ct = default);
}

/// <summary>
/// 库位/库区停用及冻结状态检查器（Spec §9.3 / §11.9）。
/// </summary>
public interface ILocationFreezeChecker
{
    Task<LocationFreezeCheckResult> CheckLocationAsync(long locationId, CancellationToken ct = default);

    Task<IReadOnlyDictionary<long, LocationFreezeCheckResult>> CheckLocationsAsync(
        IReadOnlyList<long> locationIds,
        CancellationToken ct = default);

    Task<LocationFreezeCheckResult> CheckZoneAsync(long zoneId, CancellationToken ct = default);
}
