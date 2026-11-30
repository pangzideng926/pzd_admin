namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 场景默认仓位/库区解析上下文。
/// </summary>
public sealed record SceneDefaultResolveContext(
    string TargetPage,
    string? TargetDetail,
    string? SceneCode,
    long? MaterialId = null,
    long? WarehouseId = null,
    long? OrgId = null,
    IReadOnlyDictionary<string, object?>? SourceHeader = null,
    IReadOnlyDictionary<string, object?>? SourceLine = null);

/// <summary>
/// 场景默认仓储定位结果（供 WP6 仓储模块接入）。
/// </summary>
public sealed record SceneDefaultLocation(
    long? WarehouseId,
    long? ZoneId = null,
    long? LocationId = null,
    string? WarehouseCode = null,
    string? LocationCode = null);

/// <summary>
/// 单据流转 <c>fill: sceneDefault</c> 场景默认仓位解析器接口。
/// </summary>
public interface ISceneDefaultResolver
{
    Task<SceneDefaultLocation?> ResolveAsync(SceneDefaultResolveContext context, CancellationToken ct = default);
}

/// <summary>
/// 默认空实现（WP6 接入具体仓储场景前返回 <c>null</c>）。
/// </summary>
public sealed class DefaultSceneDefaultResolver : ISceneDefaultResolver
{
    public Task<SceneDefaultLocation?> ResolveAsync(SceneDefaultResolveContext context, CancellationToken ct = default)
        => Task.FromResult<SceneDefaultLocation?>(null);
}
