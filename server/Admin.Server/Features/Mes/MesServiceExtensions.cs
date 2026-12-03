using Admin.Server.Features.Mes.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Mes;

/// <summary>
/// MES 生产制造模块服务注册扩展。
/// </summary>
public static class MesServiceExtensions
{
    public static IServiceCollection AddMesServices(this IServiceCollection services)
    {
        services.AddScoped<IMesWorkCenterService, MesWorkCenterService>();
        return services;
    }
}
