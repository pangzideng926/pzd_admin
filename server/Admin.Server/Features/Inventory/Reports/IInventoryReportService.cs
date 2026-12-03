namespace Admin.Server.Features.Inventory.Reports;

/// <summary>
/// 库存统计报表服务契约（B2-04：库龄分析、呆滞库存、收发存汇总数量口径与 Excel 导出）。
/// </summary>
public interface IInventoryReportService
{
    Task<InventoryAgingReportDto> GetAgingReportAsync(InventoryAgingReportQuery query, CancellationToken ct = default);
    Task<(byte[] Content, string FileName)> ExportAgingReportAsync(InventoryAgingReportQuery query, CancellationToken ct = default);

    Task<InventorySluggishReportDto> GetSluggishReportAsync(InventorySluggishReportQuery query, CancellationToken ct = default);
    Task<(byte[] Content, string FileName)> ExportSluggishReportAsync(InventorySluggishReportQuery query, CancellationToken ct = default);

    Task<InventoryInOutBalanceReportDto> GetInOutBalanceReportAsync(InventoryInOutBalanceQuery query, CancellationToken ct = default);
    Task<(byte[] Content, string FileName)> ExportInOutBalanceReportAsync(InventoryInOutBalanceQuery query, CancellationToken ct = default);
}
