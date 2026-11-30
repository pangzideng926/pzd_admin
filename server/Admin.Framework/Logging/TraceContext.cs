namespace Admin.Framework.Logging;

public static class TraceContext
{
    private static readonly AsyncLocal<string?> Current = new();

    public static string? CurrentTraceId => Current.Value;

    public static IDisposable BeginScope(string? traceId)
    {
        var previous = Current.Value;
        Current.Value = string.IsNullOrWhiteSpace(traceId) ? null : traceId.Trim();
        return new DisposeAction(() => Current.Value = previous);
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
