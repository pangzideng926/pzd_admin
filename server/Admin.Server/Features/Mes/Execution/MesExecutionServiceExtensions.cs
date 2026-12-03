using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Mes.Execution;

/// <summary>
/// S5 MES 现场执行（派工排程、报工冲回、PDA 工位与生产看板）模块依赖注入扩展。
/// </summary>
public static class MesExecutionServiceExtensions
{
    public static IServiceCollection AddMesExecutionServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IMesDispatchService, MesDispatchService>();
        services.TryAddScoped<IMesReportService, MesReportService>();
        services.TryAddScoped<IMesBoardService, MesBoardService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, MesExecutionParamDefinitionProvider>());
        return services;
    }
}
