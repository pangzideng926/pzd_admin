using Admin.Server.Features.Mes.WorkOrders.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Mes.WorkOrders;

/// <summary>
/// MES 生产工单模块服务注册扩展。
/// </summary>
public static class MesWorkOrderServiceExtensions
{
    public static IServiceCollection AddMesWorkOrderServices(this IServiceCollection services)
    {
        services.AddScoped<IMesWorkOrderService, MesWorkOrderService>();
        return services;
    }
}
