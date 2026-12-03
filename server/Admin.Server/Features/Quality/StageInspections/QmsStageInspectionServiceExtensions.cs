using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.Quality.StageInspections.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Quality.StageInspections;

/// <summary>
/// S6 B6-03 / B6-04 阶段质量检验服务与报工触发 IPQC 钩子依赖注入扩展。
/// </summary>
public static class QmsStageInspectionServiceExtensions
{
    public static IServiceCollection AddQmsStageInspectionServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IQmStageInspectionService, QmStageInspectionService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMesReportHook, MesReportIpqcHook>());

        return services;
    }
}
