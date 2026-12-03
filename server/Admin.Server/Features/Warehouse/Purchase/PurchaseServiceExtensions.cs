using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Warehouse.Purchase.Extensions;
using Admin.Server.Features.Warehouse.Purchase.Gates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.Purchase;

/// <summary>
/// 采购收发业务模块依赖注入扩展（注册 7 种单据类型声明、7 个领域门禁与 4 个扩展点）。
/// </summary>
public static class PurchaseServiceExtensions
{
    public static IServiceCollection AddPurchaseServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocTypeDefinitionProvider, PurchaseDocTypeProvider>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, OrderAuditedReadonlyGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, OrderSupplierNotSuspendedGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, OverReceiptCheckGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, InspectModePathGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, ReceiptLimitAndPoolGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, TempReceiptNoIqcGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, IqcQtyAndRecheckGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, ReturnLimitGate>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, ReceiveAutoIqcExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, IqcSyncReceiveExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, ReceiptChainWritebackExtension>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, ReturnWritebackExtension>());

        return services;
    }
}
