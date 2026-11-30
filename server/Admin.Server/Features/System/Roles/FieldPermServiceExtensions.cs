using Admin.Server.Features.LowCode.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.System.Roles;

public static class FieldPermServiceExtensions
{
    public static IServiceCollection AddFieldPermServices(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.Replace(ServiceDescriptor.Scoped<IFieldPermissionProvider, ServerFieldPermissionProvider>());
        services.AddScoped<IFieldPermService, FieldPermService>();

        return services;
    }
}
