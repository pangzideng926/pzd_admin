using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点模块依赖注入扩展（B2-03）。
/// </summary>
public static class CycleCountServiceExtensions
{
    public static IServiceCollection AddCycleCountServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<ICycleCountService, CycleCountService>();
        return services;
    }
}
