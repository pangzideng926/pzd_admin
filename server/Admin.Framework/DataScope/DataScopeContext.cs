namespace Admin.Framework.DataScope;

public interface IDataScopeContext
{
    EffectiveDataScope Current { get; }
    bool IsFilterEnabled { get; }
    IDisposable Change(EffectiveDataScope scope, bool enableFilter = true);
}

public sealed class DataScopeContext : IDataScopeContext
{
    private readonly AsyncLocal<DataScopeState?> _state = new();

    public EffectiveDataScope Current => _state.Value?.Scope ?? EffectiveDataScope.All();
    public bool IsFilterEnabled => _state.Value?.IsFilterEnabled ?? false;

    public IDisposable Change(EffectiveDataScope scope, bool enableFilter = true)
    {
        var previous = _state.Value;
        _state.Value = new DataScopeState(scope, enableFilter);
        return new DisposeAction(() => _state.Value = previous);
    }

    private sealed record DataScopeState(EffectiveDataScope Scope, bool IsFilterEnabled);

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
