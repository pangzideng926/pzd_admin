using System.Reflection;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.MasterData.Services;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.MasterData;

/// <summary>
/// 基础数据模块依赖注入扩展。
/// </summary>
public static class MasterDataServiceExtensions
{
    private const string SystemBindingNamespacePrefix = "Admin.Server.Features.MasterData.SystemBinding";

    /// <summary>
    /// 注册基础数据领域守卫、查询服务、场景默认仓位解析器、参数定义提供者，
    /// 并通过程序集扫描自动发现并注册 <c>Admin.Server.Features.MasterData.SystemBinding</c> 下的全部
    /// <see cref="ISystemPageSource"/> 与 <see cref="ISystemPageWriter"/> 实现。
    /// </summary>
    public static IServiceCollection AddMasterDataServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Guards
        services.TryAddScoped<IMaterialControlTypeChangeGuard, DefaultMaterialControlTypeChangeGuard>();
        services.TryAddScoped<ILocationFreezeChecker, DefaultLocationFreezeChecker>();
        services.TryAddScoped<IMasterDataReferenceGuard, MasterDataReferenceGuard>();

        // Queries & Services
        services.TryAddScoped<IUomConversionService, UomConversionService>();
        services.TryAddScoped<ISceneLocationQueryService, SceneLocationQueryService>();
        services.TryAddScoped<IBomQueryService, BomQueryService>();
        services.TryAddScoped<IBomService, BomService>();
        services.TryAddScoped<IRoutingService, RoutingService>();
        services.TryAddScoped<IMaterialQueries, MaterialQueries>();
        services.TryAddScoped<IPartnerQueries, PartnerQueries>();
        services.TryAddScoped<IWarehouseQueries, WarehouseQueries>();

        // 场景默认仓位解析器（覆盖低代码默认空实现）与首批业务参数定义
        services.Replace(ServiceDescriptor.Scoped<ISceneDefaultResolver, MasterDataSceneDefaultResolver>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, MasterDataParamDefinitionProvider>());

        // 自动扫描注册 MasterData.SystemBinding 命名空间下所有系统数据源与写入适配器
        RegisterSystemBindingTypesFromAssembly(services, typeof(MasterDataServiceExtensions).Assembly);

        return services;
    }

    internal static void RegisterSystemBindingTypesFromAssembly(IServiceCollection services, Assembly assembly)
    {
        foreach (var type in assembly.GetTypes())
        {
            if (type is not { IsClass: true, IsAbstract: false })
                continue;

            var ns = type.Namespace;
            if (string.IsNullOrEmpty(ns)
                || (!ns.Equals(SystemBindingNamespacePrefix, StringComparison.Ordinal)
                    && !ns.StartsWith(SystemBindingNamespacePrefix + ".", StringComparison.Ordinal)))
            {
                continue;
            }

            if (typeof(ISystemPageSource).IsAssignableFrom(type))
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(typeof(ISystemPageSource), type));
            }

            if (typeof(ISystemPageWriter).IsAssignableFrom(type))
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(typeof(ISystemPageWriter), type));
            }
        }
    }
}
