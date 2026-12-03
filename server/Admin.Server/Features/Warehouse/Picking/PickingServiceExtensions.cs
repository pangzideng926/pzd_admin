using Admin.Server.Features.Warehouse.Picking.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.Picking;

/// <summary>
/// 拣货与波次管理模块依赖注入扩展（S1 B1-03 / B1-04）。
/// </summary>
public static class PickingServiceExtensions
{
    public static IServiceCollection AddPickingServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IPickingService, PickingService>();
        services.TryAddScoped<IWaveService, WaveService>();

        return services;
    }
}
