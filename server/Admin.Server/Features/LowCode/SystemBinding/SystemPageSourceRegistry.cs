namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 基于 DI 容器集合注入的系统数据源与写入适配器注册表实现。
/// </summary>
public sealed class SystemPageSourceRegistry : ISystemPageSourceRegistry
{
    private readonly Dictionary<string, ISystemPageSource> _sources;
    private readonly Dictionary<string, ISystemPageWriter> _writers;

    public SystemPageSourceRegistry(
        IEnumerable<ISystemPageSource> sources,
        IEnumerable<ISystemPageWriter> writers)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(writers);

        _sources = new Dictionary<string, ISystemPageSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (!string.IsNullOrWhiteSpace(source.Code))
            {
                _sources[source.Code.Trim()] = source;
            }
        }

        _writers = new Dictionary<string, ISystemPageWriter>(StringComparer.OrdinalIgnoreCase);
        foreach (var writer in writers)
        {
            if (!string.IsNullOrWhiteSpace(writer.SourceCode))
            {
                _writers[writer.SourceCode.Trim()] = writer;
            }
        }
    }

    public ISystemPageSource? GetSource(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        return _sources.TryGetValue(code.Trim(), out var source) ? source : null;
    }

    public ISystemPageWriter? GetWriter(string sourceCode)
    {
        if (string.IsNullOrWhiteSpace(sourceCode))
        {
            return null;
        }

        return _writers.TryGetValue(sourceCode.Trim(), out var writer) ? writer : null;
    }

    public IReadOnlyList<SystemPageSourceDescriptor> ListSources()
        => _sources.Values
            .OrderBy(s => s.Code, StringComparer.Ordinal)
            .Select(s => s.ToDescriptor())
            .ToList();
}
