using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存四层一致性核对服务契约（Spec §11.3：C-01 ～ C-04）。
/// </summary>
public interface IInventoryConsistencyService
{
    Task<InvCheckRunSummaryDto> RunCheckAsync(CancellationToken ct = default);
}
