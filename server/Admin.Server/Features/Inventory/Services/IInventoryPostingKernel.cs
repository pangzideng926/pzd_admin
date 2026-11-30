using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 统一库存过账内核契约（Spec §11.7）：所有业务单据与库存锁定最终均通过本内核原子变更库存、流水、锁定、在途与条码状态。
/// </summary>
public interface IInventoryPostingKernel
{
    Task<PostingBatchResult> PostAsync(PostingBatchRequest request, CancellationToken ct = default);
}
