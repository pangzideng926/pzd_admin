using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Publish;
using Admin.Server.Features.LowCode.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;

namespace Admin.Server.Features.LowCode;

/// <summary>
/// 低代码模块依赖注入扩展。
/// </summary>
public static class LowCodeServiceExtensions
{
    /// <summary>注册低代码页面配置、DDL 执行器与发布服务。</summary>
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

        services.AddScoped<IPageConfigService, PageConfigService>();
        services.AddScoped<IPagePublishService, PagePublishService>();

        return services;
    }

    /// <summary>注册低代码运行时相关基础设施（如字段权限提供者）。</summary>
    public static IServiceCollection AddLowCodeRuntimeServices(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.TryAddScoped<IFieldPermissionProvider, ServerFieldPermissionProvider>();

        return services;
    }
}
