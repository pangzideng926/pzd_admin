using Admin.Server.Features.LowCode.Config;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Extensibility;

/// <summary>
/// 页面保存生命周期上下文（在单事务内触发）。
/// </summary>
public sealed class PageSaveContext
{
    public required string PageCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required bool IsUpdate { get; init; }
    public required long HeaderId { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IDictionary<string, object?> HeaderValues { get; init; }
    public required IDictionary<string, List<Dictionary<string, object?>>> DetailRows { get; init; }
}

/// <summary>
/// 页面删除生命周期上下文（在单事务内触发）。
/// </summary>
public sealed class PageDeleteContext
{
    public required string PageCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IReadOnlyList<long> Ids { get; init; }
    public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Records { get; init; }
}

/// <summary>
/// 页面审核状态流转生命周期上下文（在单事务内触发）。
/// </summary>
public sealed class PageStatusChangeContext
{
    public required string PageCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required int ToStatus { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IReadOnlyList<long> Ids { get; init; }
    public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Records { get; init; }
}

/// <summary>
/// 低代码页面生命周期处理器接口（支持按页面编码或全局 <c>"*"</c> 挂载）。
/// 处理器内抛出的任何异常将直接回滚当前数据库事务。
/// </summary>
public interface IPageHandler
{
    /// <summary>绑定的页面编码（<c>"*"</c> 表示全局生效）。</summary>
    string PageCode { get; }

    /// <summary>处理器中文描述。</summary>
    string Description { get; }

    /// <summary>主从数据写入数据库前执行（同事务内）。</summary>
    Task BeforeSaveAsync(PageSaveContext context, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>主从数据写入数据库后执行（同事务内）。</summary>
    Task AfterSaveAsync(PageSaveContext context, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>软删除主从数据前执行（同事务内）。</summary>
    Task BeforeDeleteAsync(PageDeleteContext context, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>审核状态更新前执行（同事务内）。</summary>
    Task OnStatusChangingAsync(PageStatusChangeContext context, CancellationToken ct = default) => Task.CompletedTask;
}
