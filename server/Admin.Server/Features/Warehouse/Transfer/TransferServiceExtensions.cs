using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Warehouse.Transfer.Extensions;
using Admin.Server.Features.Warehouse.Transfer.Gates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Warehouse.Transfer;

/// <summary>
/// 调拨移库业务模块依赖注入扩展（注册 2 种单据类型声明、3 个领域门禁与 1 个生命周期扩展点）。
/// </summary>
public static class TransferServiceExtensions
{
    public static IServiceCollection AddTransferServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDocTypeDefinitionProvider, TransferDocTypeProvider>());

        services.TryAddScoped<TransferActionExecutionBridge>();

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, MoveDiffLocationGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, TrfReceiverConfirmGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, TrfUnauditGuardGate>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentExtension, TransferLifecycleExtension>());

        return services;
    }
}
