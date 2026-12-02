namespace Admin.Framework.DataScope;

public sealed class EffectiveDataScope
{
    public bool IsAll { get; init; }
    public bool IncludeSelf { get; init; }
    public IReadOnlyList<long> AllowedOrgIds { get; init; } = [];

    /// <summary>是否拥有全仓库权限（超管与租户管理员为 true；其余非管理员按分配仓库控制，未分配默认空集合即 0 个仓库）。</summary>
    public bool IsAllWarehouses { get; init; }

    /// <summary>当前用户获准访问的仓库 ID 集合（仅当 <see cref="IsAllWarehouses"/> 为 false 时生效）。</summary>
    public IReadOnlyList<long> AllowedWarehouseIds { get; init; } = [];

    public bool HasWarehouseAccess(long warehouseId)
        => IsAllWarehouses || AllowedWarehouseIds.Contains(warehouseId);

    public static EffectiveDataScope All() => new() { IsAll = true, IsAllWarehouses = true };

    public static EffectiveDataScope None() => new() { IsAll = false, IncludeSelf = false, AllowedOrgIds = [], IsAllWarehouses = false, AllowedWarehouseIds = [] };

    public static EffectiveDataScope Self() => new() { IsAll = false, IncludeSelf = true, AllowedOrgIds = [], IsAllWarehouses = false, AllowedWarehouseIds = [] };

    public static EffectiveDataScope From(
        bool isAll,
        bool includeSelf,
        IEnumerable<long> allowedOrgIds,
        bool isAllWarehouses = false,
        IEnumerable<long>? allowedWarehouseIds = null)
        => new()
        {
            IsAll = isAll,
            IncludeSelf = includeSelf,
            AllowedOrgIds = isAll ? [] : allowedOrgIds.Distinct().ToArray(),
            IsAllWarehouses = isAllWarehouses,
            AllowedWarehouseIds = isAllWarehouses || allowedWarehouseIds is null
                ? []
                : allowedWarehouseIds.Where(id => id > 0).Distinct().ToArray()
        };
}
