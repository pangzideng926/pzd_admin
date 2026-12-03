using Admin.Server.Features.Mes.Completion.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Mes.Completion;

/// <summary>
/// MES 完工入库、生产谱系追溯与召回模块服务注册扩展（S7）。
/// </summary>
public static class MesCompletionServiceExtensions
{
    public static IServiceCollection AddMesCompletionServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<IMesGenealogyService, MesGenealogyService>();
        services.AddScoped<IMesCompletionService, MesCompletionService>();

        return services;
    }
}
