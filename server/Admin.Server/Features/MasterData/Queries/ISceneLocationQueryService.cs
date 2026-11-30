using Admin.Server.Features.LowCode.Transitions;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// 场景默认仓位查询与解析服务（Spec §9.3）。
/// </summary>
public interface ISceneLocationQueryService
{
    Task<SceneDefaultLocation?> ResolveSceneLocationAsync(
        SceneDefaultResolveContext context,
        CancellationToken ct = default);

    Task<SceneDefaultLocation?> ResolveSceneLocationAsync(
        long? materialId,
        string? sceneCode,
        long? warehouseId = null,
        long? orgId = null,
        CancellationToken ct = default);
}
