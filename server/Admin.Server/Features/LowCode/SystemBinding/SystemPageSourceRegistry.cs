namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 动态系统数据源与写入适配器提供者接口（供通用单据内核等模块向注册表批量提供投影绑定）。
/// </summary>
public interface ISystemPageBindingProvider
{
    IEnumerable<ISystemPageSource> GetSources();
    IEnumerable<ISystemPageWriter> GetWriters();
}

/// <summary>
/// 基于 DI 容器集合注入的系统数据源与写入适配器注册表实现。
/// </summary>
public sealed class SystemPageSourceRegistry : ISystemPageSourceRegistry
{
    private readonly Dictionary<string, ISystemPageSource> _sources;
    private readonly Dictionary<string, ISystemPageWriter> _writers;

    public SystemPageSourceRegistry(
        IEnumerable<ISystemPageSource> sources,
        IEnumerable<ISystemPageWriter> writers,
        IEnumerable<ISystemPageBindingProvider>? bindingProviders = null)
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

        if (bindingProviders is not null)
        {
            foreach (var provider in bindingProviders)
            {
                if (provider is null)
                {
                    continue;
                }

                foreach (var source in provider.GetSources())
                {
                    if (!string.IsNullOrWhiteSpace(source.Code))
                    {
                        _sources.TryAdd(source.Code.Trim(), source);
                    }
                }

                foreach (var writer in provider.GetWriters())
                {
                    if (!string.IsNullOrWhiteSpace(writer.SourceCode))
                    {
                        _writers.TryAdd(writer.SourceCode.Trim(), writer);
                    }
                }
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
