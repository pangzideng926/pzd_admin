using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.MasterData.Guards;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Admin.Server.Features.Barcode;

/// <summary>
/// 条码与容器中心模块依赖注入扩展。
/// </summary>
public static class BarcodeServiceExtensions
{
    public static IServiceCollection AddBarcodeServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IBarcodeGenerationService, BarcodeGenerationService>();
        services.TryAddScoped<IBarcodeOperationService, BarcodeOperationService>();
        services.TryAddScoped<IBarcodePostingApplier, BarcodePostingApplier>();
        services.TryAddScoped<IContainerService, ContainerService>();
        services.TryAddScoped<IScanResolverService, ScanResolverService>();

        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMaterialControlTypeUsageProvider, BarcodeControlTypeUsageProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMasterDataExternalReferenceChecker, BarcodeMasterDataReferenceChecker>());

        return services;
    }
}
