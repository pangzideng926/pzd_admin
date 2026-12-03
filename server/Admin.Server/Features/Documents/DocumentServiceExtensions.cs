using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Core;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Documents;

/// <summary>
/// 通用单据内核依赖注入扩展。
/// </summary>
public static class DocumentServiceExtensions
{
    /// <summary>
    /// 注册通用单据内核（单据类型注册表、泛化仓储、统一命令服务、全部内置门禁以及低代码系统绑定提供者）。
    /// </summary>
    public static IServiceCollection AddDocumentKernelServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IDocTypeRegistry, DocTypeRegistry>();
        services.TryAddScoped<DocumentRepository>();
        services.TryAddScoped<IDocumentCommands, DocumentCommandService>();
        services.TryAddScoped<ILegacyUnpostedDocumentService, LegacyUnpostedDocumentService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IParamDefinitionProvider, DocumentParamDefinitionProvider>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, LinesNotEmptyGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, MaterialEnabledGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, LotRequiredGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, LocationBelongsToWarehouseGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, SameWarehouseOnlyGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, DiffWarehouseRequiredGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, BarcodeMatchesLineGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, StockAvailableWarnOnAuditGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, UomPrecisionGate>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentGate, NoSourcePermissionGate>());

        services.TryAddEnumerable(ServiceDescriptor.Scoped<ISystemPageBindingProvider, DocumentSystemPageBindingProvider>());

        return services;
    }
}
