using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Designs;
using Admin.Server.Features.LowCode.Publish;
using Admin.Server.Features.LowCode.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;

namespace Admin.Server.Features.LowCode;

public static class LowCodeServiceExtensions
{
    public static IServiceCollection AddLowCodeMetaServices(this IServiceCollection services)
    {
        services.AddScoped<SqliteLowCodeDdlExecutor>();
        services.AddScoped<GenericLowCodeDdlExecutor>();
        services.AddScoped<ILowCodeDdlExecutor>(sp =>
        {
            var db = sp.GetRequiredService<ISqlSugarClient>();
            return db.CurrentConnectionConfig.DbType == DbType.Sqlite
                ? sp.GetRequiredService<SqliteLowCodeDdlExecutor>()
                : sp.GetRequiredService<GenericLowCodeDdlExecutor>();
        });

        services.AddScoped<ILowCodeDesignService, LowCodeDesignService>();
        services.AddScoped<ILowCodePublishService, LowCodePublishService>();

        return services;
    }

    public static IServiceCollection AddLowCodeRuntimeServices(this IServiceCollection services)
    {
        services.TryAddScoped<IFieldPermissionProvider, DefaultFieldPermissionProvider>();
        services.AddScoped<ILowCodeRuntimeService, LowCodeRuntimeService>();

        return services;
    }
}
