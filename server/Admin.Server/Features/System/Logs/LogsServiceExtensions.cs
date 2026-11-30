using Admin.Framework.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.System.Logs;

public static class LogsServiceExtensions
{
    public static IServiceCollection AddLogsServices(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Scoped<IBackgroundLogWriter, DatabaseLogWriter>());
        services.AddScoped<ILogsService, LogsService>();
        return services;
    }
}
