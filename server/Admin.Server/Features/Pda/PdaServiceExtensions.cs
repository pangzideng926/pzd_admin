using Admin.Server.Features.Pda.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Pda;

/// <summary>
/// WP12 PDA 薄层模块依赖注入扩展（注册幂等服务、业务去重服务与 PDA 应用服务）。
/// </summary>
public static class PdaServiceExtensions
{
    public static IServiceCollection AddPdaServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<PdaIdempotencyService>();
        services.TryAddScoped<PdaBizDedupService>();
        services.TryAddScoped<PdaAppService>();

        return services;
    }
}
