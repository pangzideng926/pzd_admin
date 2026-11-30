namespace Admin.Server.Features.LowCode.Extensibility;

/// <summary>
/// 已注册页面生命周期处理器元信息。
/// </summary>
public sealed record PageHandlerDescriptor(string PageCode, string Description);

/// <summary>
/// 已注册自定义操作处理器元信息。
/// </summary>
public sealed record PageActionDescriptor(string Code, string Label, string PageCode, string Description);

/// <summary>
/// 低代码页面扩展点注册表接口（统一解析处理器与自定义操作）。
/// </summary>
public interface IPageExtensibilityRegistry
{
    /// <summary>获取匹配指定页面的全部生命周期处理器。</summary>
    IReadOnlyList<IPageHandler> GetHandlers(string pageCode);

    /// <summary>按页面编码与操作/处理器标识解析自定义操作（页面专属优先于全局 "*"）。</summary>
    IPageAction? ResolveAction(string pageCode, string actionOrHandlerCode);

    /// <summary>列出全部已注册的生命周期处理器。</summary>
    IReadOnlyList<PageHandlerDescriptor> ListHandlers();

    /// <summary>列出全部已注册的自定义操作。</summary>
    IReadOnlyList<PageActionDescriptor> ListActions();
}

/// <summary>
/// 基于 DI 容器集合注入的页面扩展点注册表实现。
/// </summary>
public sealed class PageExtensibilityRegistry(
    IEnumerable<IPageHandler> handlers,
    IEnumerable<IPageAction> actions) : IPageExtensibilityRegistry
{
    private readonly IReadOnlyList<IPageHandler> _handlers = handlers.ToList();
    private readonly IReadOnlyList<IPageAction> _actions = actions.ToList();

    public IReadOnlyList<IPageHandler> GetHandlers(string pageCode)
        => _handlers
            .Where(h => string.Equals(h.PageCode, pageCode, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(h.PageCode, "*", StringComparison.Ordinal))
            .ToList();

    public IPageAction? ResolveAction(string pageCode, string actionOrHandlerCode)
    {
        if (string.IsNullOrWhiteSpace(actionOrHandlerCode))
            return null;

        var key = actionOrHandlerCode.Trim();

        // 优先匹配指定页面的操作，再回退到全局 "*" 操作
        return _actions.FirstOrDefault(a =>
                   string.Equals(a.PageCode, pageCode, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(a.Code, key, StringComparison.OrdinalIgnoreCase))
               ?? _actions.FirstOrDefault(a =>
                   string.Equals(a.PageCode, "*", StringComparison.Ordinal)
                   && string.Equals(a.Code, key, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<PageHandlerDescriptor> ListHandlers()
        => _handlers
            .Select(h => new PageHandlerDescriptor(h.PageCode, h.Description))
            .OrderBy(h => h.PageCode, StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<PageActionDescriptor> ListActions()
        => _actions
            .Select(a => new PageActionDescriptor(a.Code, a.Label, a.PageCode, a.Description))
            .OrderBy(a => a.PageCode, StringComparer.Ordinal)
            .ThenBy(a => a.Code, StringComparer.Ordinal)
            .ToList();
}
