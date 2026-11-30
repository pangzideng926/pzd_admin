using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Warehouse.Stocktake.Extensions;
using Admin.Server.Features.Warehouse.Stocktake.Gates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.Stocktake;

/// <summary>
/// 盘点管理业务模块依赖注入扩展（注册 3 种单据类型声明、3 个领域门禁与 3 个扩展点）。
/// </summary>
public static class StocktakeServiceExtensions
{
    public static IServiceCollection AddStocktakeServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocTypeDefinitionProvider, StocktakeDocTypeProvider>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, StocktakePlanValidateGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, StocktakeDiffAuditValidateGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, StocktakeAdjustValidateGate>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, StocktakePlanLifecycleExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, StocktakeDiffToAdjustExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, StocktakeAdjustPostingExtension>());

        return services;
    }
}
