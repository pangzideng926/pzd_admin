using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存预留服务契约（S1 B1-01）：提供参数开关判断、并发安全预留、消耗、来源/单条释放、过期清理及分页查询。
/// </summary>
public interface IInventoryReservationService
{
    Task<bool> IsReservationEnabledAsync(long tenantId, long? warehouseId = null, CancellationToken ct = default);
    Task<InvReservationDto> ReserveAsync(ReserveStockRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<InvReservationDto>> ReserveBatchAsync(IReadOnlyList<ReserveStockRequest> requests, CancellationToken ct = default);
    Task<IReadOnlyList<PostingReservationConsumption>> ConsumeAsync(ConsumeReservationRequest request, CancellationToken ct = default);
    Task<int> ReleaseBySourceAsync(string sourcePage, long sourceId, long? sourceLineId = null, string? remark = null, CancellationToken ct = default);
    Task<InvReservationDto> ReleaseByIdAsync(long reservationId, decimal? qty = null, string? remark = null, CancellationToken ct = default);
    Task<int> ExpireOverdueAsync(DateTime? asOfUtc = null, CancellationToken ct = default);
    Task<PagedResult<InvReservationDto>> GetPageAsync(InventoryReservationPageQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<InvReservationDto>> GetActiveBySourceAsync(string sourcePage, long sourceId, long? sourceLineId = null, CancellationToken ct = default);
}
