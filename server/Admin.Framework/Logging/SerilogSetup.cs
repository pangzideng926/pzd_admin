using Microsoft.AspNetCore.Builder;
using Serilog;
using Serilog.Events;

namespace Admin.Framework.Logging;

public static class SerilogSetup
{
    public static WebApplicationBuilder AddAdminSerilog(this WebApplicationBuilder builder)
    {
        builder.Host.UseSerilog((context, services, configuration) =>
        {
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .WriteTo.Console()
                .WriteTo.File(
                    path: "logs/admin-.log",
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 31,
                    shared: true);
        });

        return builder;
    }
}
