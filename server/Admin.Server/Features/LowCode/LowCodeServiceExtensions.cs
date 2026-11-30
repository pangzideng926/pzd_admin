using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Publish;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.System.Outbox;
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
        services.AddScoped<ISystemPageSource, DemoOrderSystemPageSource>();
        services.AddScoped<ISystemPageWriter, DemoOrderSystemPageWriter>();
        services.TryAddScoped<ISystemPageSourceRegistry, SystemPageSourceRegistry>();

        return services;
    }

    /// <summary>注册低代码运行时服务（字段权限提供者、流水号生成器、规则引擎、扩展点注册表、数据源选项与通用运行时引擎）。</summary>
    public static IServiceCollection AddLowCodeRuntimeServices(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.TryAddScoped<IFieldPermissionProvider, ServerFieldPermissionProvider>();
        services.TryAddScoped<ILowCodeSerialGenerator, LowCodeSerialGenerator>();
        services.TryAddSingleton<ILowCodeRuleEngine, LowCodeRuleEngine>();
        services.TryAddScoped<IRuleReferenceLoader, RuleReferenceLoader>();
        services.TryAddScoped<IPageExtensibilityRegistry, PageExtensibilityRegistry>();
        services.AddScoped<IPageHandler, PurchaseOrderPageHandler>();
        services.AddScoped<IPageAction, RecalculatePageAction>();
        services.AddScoped<IPageAction, MarkUrgentPageAction>();
        services.TryAddScoped<ILowCodeOptionsService, LowCodeOptionsService>();
        services.TryAddScoped<LowCodeChangeLogService>();
        services.TryAddScoped<ILowCodeChangeLogRecorder>(sp => sp.GetRequiredService<LowCodeChangeLogService>());
        services.TryAddScoped<ILowCodeChangeLogService>(sp => sp.GetRequiredService<LowCodeChangeLogService>());
        services.TryAddScoped<LowCodeCommandPipeline>();
        services.TryAddScoped<ILowCodeRuntimeService, LowCodeRuntimeService>();

        services.TryAddScoped<ITransitionConfigService, TransitionConfigService>();
        services.TryAddScoped<ITransitionQuantityEngine, TransitionQuantityEngine>();
        services.TryAddScoped<ISceneDefaultResolver, DefaultSceneDefaultResolver>();
        services.TryAddScoped<ITransitionExecutionService, TransitionExecutionService>();
        services.AddScoped<ICommandSideEffectHandler, TransitionSideEffectHandler>();
        services.TryAddScoped<TransitionAutoPushOutboxHandler>();
        services.AddScoped<IOutboxHandler>(sp => sp.GetRequiredService<TransitionAutoPushOutboxHandler>());
        services.TryAddScoped<ITransitionPushRetryHandler>(sp => sp.GetRequiredService<TransitionAutoPushOutboxHandler>());
        services.TryAddScoped<TransitionScheduleScanService>();
        services.TryAddScoped<ITransitionScheduleTrigger>(sp => sp.GetRequiredService<TransitionScheduleScanService>());
        services.AddSingleton<TransitionScheduleScanJob>();
        services.AddHostedService(sp => sp.GetRequiredService<TransitionScheduleScanJob>());

        return services;
    }
}
