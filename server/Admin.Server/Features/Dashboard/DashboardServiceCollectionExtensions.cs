using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Dashboard;

public static class DashboardServiceCollectionExtensions
{
    public static IServiceCollection AddDashboardServices(this IServiceCollection services)
    {
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddSingleton<IParamDefinitionProvider, DashboardParamDefinitionProvider>();
        return services;
    }
}
