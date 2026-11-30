using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Print;

public static class PrintServiceExtensions
{
    public static IServiceCollection AddPrintServices(this IServiceCollection services)
    {
        services.AddScoped<IPrintService, PrintService>();
        services.AddScoped<IPrintRequestService, PrintRequestService>();
        return services;
    }
}
