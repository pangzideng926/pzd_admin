using Admin.Server.Features.Warehouse.PutawayReplenish.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.PutawayReplenish;

/// <summary>
/// 上架策略与补货管理模块依赖注入扩展（S2 B2-01 / B2-02）。
/// </summary>
public static class PutawayReplenishServiceExtensions
{
    public static IServiceCollection AddPutawayReplenishServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IPutawayStrategyService, PutawayStrategyService>();
        services.TryAddScoped<IReplenishmentService, ReplenishmentService>();

        return services;
    }
}
