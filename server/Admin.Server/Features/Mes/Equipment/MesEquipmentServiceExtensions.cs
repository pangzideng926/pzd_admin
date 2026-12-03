using Admin.Server.Features.Mes.Equipment.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Mes.Equipment;

/// <summary>
/// S9 设备台账、点检保养、安灯呼叫与简版 OEE 模块依赖注入扩展。
/// </summary>
public static class MesEquipmentServiceExtensions
{
    public static IServiceCollection AddMesEquipmentServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IMesEquipmentService, MesEquipmentService>();
        services.TryAddScoped<IMesAndonService, MesAndonService>();
        services.TryAddScoped<IMesOeeService, MesOeeService>();
        return services;
    }
}
