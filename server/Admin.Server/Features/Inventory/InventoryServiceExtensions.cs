using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Admin.Server.Features.Inventory;

/// <summary>
/// 库存中心与过账内核模块依赖注入扩展。
/// </summary>
public static class InventoryServiceExtensions
{
    public static IServiceCollection AddInventoryServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<IInventoryFreezeService, InventoryFreezeService>();
        services.TryAddScoped<IInventoryPostingKernel, InventoryPostingKernel>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IBarcodeReplaceStockHook, InventoryBarcodeReplaceStockHook>());
        services.TryAddScoped<IFifoService, FifoService>();
        services.TryAddScoped<IStockExecution, StockExecutionService>();
        services.TryAddScoped<IInventoryConsistencyService, InventoryConsistencyService>();
        services.TryAddScoped<IInventoryQueryService, InventoryQueryService>();

        services.TryAddSingleton<InventoryConsistencyCheckJob>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, InventoryConsistencyCheckJob>(
            sp => sp.GetRequiredService<InventoryConsistencyCheckJob>()));

        return services;
    }
}
