using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Sales.Extensions;
using Admin.Server.Features.Warehouse.Sales.Gates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.Sales;

/// <summary>
/// 销售仓储业务模块依赖注入扩展（注册 1 个参数提供者、3 种单据类型声明、3 个领域门禁与 2 个扩展点）。
/// </summary>
public static class SalesServiceExtensions
{
    public static IServiceCollection AddSalesServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, SalesParamDefinitionProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocTypeDefinitionProvider, SalesDocTypeProvider>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, DeliveryShippableLimitGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, ReturnLimitAndSourceGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, ReturnInspectGate>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, SalesOrderReservationExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, SalesDeliveryWritebackExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, SalesReturnPostingExtension>());

        return services;
    }
}
