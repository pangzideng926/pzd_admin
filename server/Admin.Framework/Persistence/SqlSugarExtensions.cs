using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using SqlSugar;

namespace Admin.Framework.Persistence;

internal sealed class FilterOverrideState
{
    private int _tenantBypassCount;
    private int _dataScopeBypassCount;

    public bool IsTenantFilterBypassed => _tenantBypassCount > 0;
    public bool IsDataScopeFilterBypassed => _dataScopeBypassCount > 0;

    public IDisposable BypassTenantFilter()
    {
        _tenantBypassCount++;
        return new DisposeAction(() => _tenantBypassCount = Math.Max(0, _tenantBypassCount - 1));
    }

    public IDisposable BypassDataScopeFilter()
    {
        _dataScopeBypassCount++;
        return new DisposeAction(() => _dataScopeBypassCount = Math.Max(0, _dataScopeBypassCount - 1));
    }

    private sealed class DisposeAction(Action onDispose) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            onDispose();
        }
    }
}

internal static class FilterOverrideRegistry
{
    private static readonly ConditionalWeakTable<ISqlSugarClient, FilterOverrideState> States = new();

    public static FilterOverrideState GetOrCreate(ISqlSugarClient db)
        => States.GetOrCreateValue(db);
}

public static class SqlSugarExtensions
{
    public static IDisposable WithoutTenantFilter(this ISqlSugarClient db)
        => FilterOverrideRegistry.GetOrCreate(db).BypassTenantFilter();

    public static IDisposable WithoutDataScopeFilter(this ISqlSugarClient db)
        => FilterOverrideRegistry.GetOrCreate(db).BypassDataScopeFilter();

    public static Task<int> SoftDeleteAsync<T>(
        this ISqlSugarClient db,
        Expression<Func<T, bool>> predicate,
        long? updatedBy = null)
        where T : class, ISoftDelete, new()
    {
        var now = DateTime.UtcNow;

        if (typeof(PlatformEntityBase).IsAssignableFrom(typeof(T)))
        {
            var updateable = db.Updateable<T>()
                .SetColumns("is_deleted", true)
                .SetColumns("updated_at", now);

            if (updatedBy.HasValue)
                updateable = updateable.SetColumns("updated_by", updatedBy.Value);

            return updateable.Where(predicate).EnableDiffLogEvent().ExecuteCommandAsync();
        }

        return db.Updateable<T>()
            .SetColumns(x => x.IsDeleted == true)
            .Where(predicate)
            .EnableDiffLogEvent()
            .ExecuteCommandAsync();
    }

    public static Task<int> SoftDeleteByIdAsync<T>(
        this ISqlSugarClient db,
        long id,
        long? updatedBy = null)
        where T : PlatformEntityBase, new()
        => db.SoftDeleteAsync<T>(x => x.Id == id, updatedBy);
}
