using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Warehouse.OtherScrap.Extensions;
using Admin.Server.Features.Warehouse.OtherScrap.Gates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.OtherScrap;

/// <summary>
/// 其他出入库与报废业务模块依赖注入扩展（注册 5 种单据类型声明、2 个领域门禁与 2 个扩展点）。
/// </summary>
public static class OtherScrapServiceExtensions
{
    public static IServiceCollection AddOtherScrapServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocTypeDefinitionProvider, OtherScrapDocTypeProvider>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, OthApplyLimitGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, ScrapValidateGate>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, OthApplyWritebackExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, ScrapLifecycleExtension>());

        return services;
    }
}
