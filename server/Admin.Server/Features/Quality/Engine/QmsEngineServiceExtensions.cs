using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Quality.Engine;

/// <summary>
/// 检验方案、GB/T 2828.1 抽样引擎与统一质量门禁服务注册扩展（S6 B6-01/B6-02/B6-05）。
/// </summary>
public static class QmsEngineServiceExtensions
{
    public static IServiceCollection AddQmsEngineServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IInspectPlanService, InspectPlanService>();
        services.TryAddScoped<ISamplingEngine, Gb2828SamplingEngine>();
        services.TryAddScoped<IQualityGate, QualityGateService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, QmsEngineParamDefinitionProvider>());

        return services;
    }
}
