using Admin.Server.Features.Quality.ClosedLoop.Services;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Quality.ClosedLoop;

/// <summary>
/// S8 质量闭环（NC、CAPA/8D、供应商质量绩效与质量报表）服务注册扩展。
/// </summary>
public static class QmsClosedLoopServiceExtensions
{
    public static IServiceCollection AddQmsClosedLoopServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IQmNcService, QmNcService>();
        services.TryAddScoped<IQmCapaService, QmCapaService>();
        services.TryAddScoped<ISupplierQualityService, SupplierQualityService>();
        services.TryAddScoped<IQualityReportService, QualityReportService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, QmsClosedLoopParamDefinitionProvider>());

        return services;
    }
}
