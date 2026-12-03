namespace Admin.Server.Features.MasterData.Services;

/// <summary>
/// 工艺路线版本审核、多版本有效期匹配与工序拓扑校验服务（S3 B3-02）。
/// 供控制器及后续 S3-B 工单模块快照直接调用。
/// </summary>
public interface IRoutingService
{
    Task<RoutingDetailDto> GetByIdAsync(long id, CancellationToken ct = default);

    Task<RoutingDetailDto?> GetEffectiveRoutingAsync(
        long materialId,
        DateTime? asOfDate = null,
        CancellationToken ct = default);

    Task<RoutingDetailDto> AuditAsync(long id, CancellationToken ct = default);

    Task<RoutingDetailDto> UnauditAsync(long id, CancellationToken ct = default);

    Task<RoutingDetailDto> DisableAsync(long id, CancellationToken ct = default);

    Task<RoutingDetailDto> CreateNewVersionAsync(
        long id,
        CreateRoutingNewVersionRequest? request = null,
        CancellationToken ct = default);

    void ValidateStepsSequenceAndGraph(IReadOnlyList<RoutingStepGraphInput> steps);
}
