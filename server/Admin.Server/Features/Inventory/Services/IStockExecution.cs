using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 通用入库 / 出库 / 移库执行服务契约（Spec §11.5）。
/// </summary>
public interface IStockExecution
{
    Task<StockExecutionResult> InboundAsync(StockInboundRequest request, CancellationToken ct = default);
    Task<StockExecutionResult> OutboundAsync(StockOutboundRequest request, CancellationToken ct = default);
    Task<StockExecutionResult> MoveAsync(StockMoveRequest request, CancellationToken ct = default);
}
