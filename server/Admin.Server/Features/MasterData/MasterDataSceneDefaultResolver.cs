using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Queries;

namespace Admin.Server.Features.MasterData;

/// <summary>
/// 单据流转 <c>fill: sceneDefault</c> 场景默认仓位解析器（委托基础数据 <see cref="ISceneLocationQueryService"/> 实现）。
/// </summary>
public sealed class MasterDataSceneDefaultResolver(
    ISceneLocationQueryService sceneLocationQueryService) : ISceneDefaultResolver
{
    public Task<SceneDefaultLocation?> ResolveAsync(SceneDefaultResolveContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return sceneLocationQueryService.ResolveSceneLocationAsync(context, ct);
    }
}
