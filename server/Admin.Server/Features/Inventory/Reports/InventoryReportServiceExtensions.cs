using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Inventory.Reports;

/// <summary>
/// 库存统计报表模块依赖注入扩展（B2-04）。
/// </summary>
public static class InventoryReportServiceExtensions
{
    public static IServiceCollection AddInventoryReportServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IInventoryReportService, InventoryReportService>();
        return services;
    }
}
