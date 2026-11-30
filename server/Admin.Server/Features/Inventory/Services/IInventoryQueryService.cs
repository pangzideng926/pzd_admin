using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存中心查询、手动锁定与追溯导出服务契约（Spec §11.10）。
/// 严禁暴露直接修改 <c>inv_balance.on_hand</c> 的接口。
/// </summary>
public interface IInventoryQueryService
{
    Task<PagedResult<InvBalanceDto>> GetBalancesAsync(InventoryBalancePageQuery query, CancellationToken ct = default);
    Task<InvBalanceDrilldownDto> GetBalanceDrilldownAsync(long balanceId, CancellationToken ct = default);
    Task<PagedResult<InvLedgerDto>> GetLedgerAsync(InventoryLedgerPageQuery query, CancellationToken ct = default);
    Task<PagedResult<InvLockDto>> GetLocksAsync(InventoryLockPageQuery query, CancellationToken ct = default);
    Task<InvLockDto> CreateManualLockAsync(CreateInventoryLockRequest request, CancellationToken ct = default);
    Task<InvLockDto> UnlockAsync(long lockId, UnlockInventoryRequest request, CancellationToken ct = default);
    Task<PagedResult<InvFifoViolationDto>> GetFifoViolationsAsync(InventoryFifoViolationPageQuery query, CancellationToken ct = default);
    Task<(byte[] Content, string FileName)> ExportFifoViolationsAsync(InventoryFifoViolationPageQuery query, CancellationToken ct = default);
    Task<PagedResult<InvCheckResultDto>> GetCheckResultsAsync(InventoryCheckPageQuery query, CancellationToken ct = default);
    Task<InvTraceResultDto> TraceAsync(InventoryTraceQuery query, CancellationToken ct = default);
}
