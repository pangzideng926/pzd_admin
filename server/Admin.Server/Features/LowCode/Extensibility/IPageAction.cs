using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Server.Features.LowCode.Config;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Extensibility;

/// <summary>
/// 自定义业务操作执行上下文（在单事务内运行）。
/// </summary>
public sealed class PageActionContext
{
    public required string PageCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required string? OperatorAccount { get; init; }
    public required PageConfig Config { get; init; }
    public required CustomActionConfig ActionConfig { get; init; }
    public PageActionConfig? CanonicalActionConfig { get; init; }
    public required IReadOnlyList<long> Ids { get; init; }
    public required IReadOnlyList<Dictionary<string, object?>> Records { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Payload { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required Action<DiffLogEntry> AddDiffLog { get; init; }
}

/// <summary>
/// 低代码自定义业务操作处理器接口（支持按页面编码或全局 <c>"*"</c> 注册）。
/// </summary>
public interface IPageAction
{
    /// <summary>操作编码（对应自定义按钮的 handler 或 code）。</summary>
    string Code { get; }

    /// <summary>操作默认中文名称。</summary>
    string Label { get; }

    /// <summary>适用页面编码（<c>"*"</c> 表示所有页面可用）。</summary>
    string PageCode { get; }

    /// <summary>操作功能描述。</summary>
    string Description { get; }

    /// <summary>在单事务内执行业务逻辑，可返回给前端的结果对象。</summary>
    Task<object?> ExecuteAsync(PageActionContext context, CancellationToken ct = default);
}
