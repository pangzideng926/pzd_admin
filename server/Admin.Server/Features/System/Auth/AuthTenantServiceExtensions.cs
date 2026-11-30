using Admin.Framework.Auth;
using Admin.Server.Features.System.Config;
using Admin.Server.Features.System.Menus;
using Admin.Server.Features.System.Tenants;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.System.Auth;

public static class AuthTenantServiceExtensions
{
    public static IServiceCollection AddAuthTenantServices(this IServiceCollection services)
    {
        services.AddMemoryCache();

        services.Replace(ServiceDescriptor.Scoped<IPermissionProvider, ServerPermissionProvider>());
        services.Replace(ServiceDescriptor.Scoped<ITokenValidator, ServerTokenValidator>());

        services.AddScoped<ISysConfigService, SysConfigService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ITenantService, TenantService>();
        services.AddScoped<IMenuService, MenuService>();

        return services;
    }
}
