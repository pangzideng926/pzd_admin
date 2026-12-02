using Admin.Server.Features.Documents.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.Warehouse.Opening;

public static class OpeningServiceExtensions
{
    public static IServiceCollection AddOpeningServices(this IServiceCollection services)
    {
        services.AddSingleton<IDocTypeDefinitionProvider, OpeningDocTypeProvider>();
        return services;
    }
}
