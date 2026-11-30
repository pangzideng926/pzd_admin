using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.System;

public static class ParamTaskServiceExtensions
{
    public static IServiceCollection AddParamAndTaskServices(this IServiceCollection services)
    {
        services.AddMemoryCache();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, BuiltinParamDefinitionProvider>());
        services.AddScoped<IParamDefinitionSynchronizer, ParamDefinitionSynchronizer>();
        services.AddScoped<IParamResolver, ParamResolver>();
        services.AddScoped<IParamService, ParamService>();

        services.TryAddScoped<ITaskNotificationPublisher, NullTaskNotificationPublisher>();
        services.AddScoped<ITaskService, TaskService>();
        services.AddScoped<TaskTimeoutScanService>();

        return services;
    }
}
