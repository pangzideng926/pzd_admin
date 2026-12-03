using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Mes.Materials.Services;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Mes.Materials;

/// <summary>
/// MES 生产领退料、倒扣料与 WIP 在制模块服务注册扩展（S4）。
/// </summary>
public static class MesMaterialServiceExtensions
{
    public static IServiceCollection AddMesMaterialServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, MesMaterialParamDefinitionProvider>());
        services.AddScoped<IMesWipService, MesWipService>();
        services.AddScoped<IMesMaterialService, MesMaterialService>();
        services.AddScoped<IMesBackflushService, MesBackflushService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMesReportHook, MesReportBackflushHook>());

        return services;
    }
}
