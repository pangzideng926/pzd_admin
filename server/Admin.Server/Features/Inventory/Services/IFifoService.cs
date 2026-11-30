using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 先进先出（FIFO）推荐与越序校验服务契约（Spec §11.8）。
/// </summary>
public interface IFifoService
{
    Task<FifoRecommendResultDto> RecommendAsync(
        FifoRecommendQuery query,
        CancellationToken ct = default);

    Task<FifoValidationResultDto> ValidateAndRecordViolationAsync(
        FifoValidationRequest request,
        CancellationToken ct = default);
}
