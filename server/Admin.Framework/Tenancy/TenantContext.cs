namespace Admin.Framework.Tenancy;

public interface ICurrentTenant
{
    long? TenantId { get; }
    bool IsFilterEnabled { get; }
    IDisposable Change(long? tenantId, bool enableFilter = true);
}

public sealed class TenantContext : ICurrentTenant
{
    private readonly AsyncLocal<TenantScopeState?> _state = new();

    public long? TenantId => _state.Value?.TenantId;
    public bool IsFilterEnabled => _state.Value?.IsFilterEnabled ?? true;

    public IDisposable Change(long? tenantId, bool enableFilter = true)
    {
        var previous = _state.Value;
        _state.Value = new TenantScopeState(tenantId, enableFilter);
        return new DisposeAction(() => _state.Value = previous);
    }

    private sealed record TenantScopeState(long? TenantId, bool IsFilterEnabled);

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
