using Admin.Framework.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.System.Outbox;

public static class OutboxServiceExtensions
{
    public static IServiceCollection AddOutboxServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Scoped<ITenantExecutionProvider, SysTenantExecutionProvider>());
        services.AddScoped<IOutboxService, OutboxService>();
        services.AddScoped<OutboxDispatcherService>();
        services.AddSingleton<OutboxDispatchJob>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatchJob>());
        return services;
    }
}
