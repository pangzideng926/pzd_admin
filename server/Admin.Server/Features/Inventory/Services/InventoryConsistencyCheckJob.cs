using Admin.Framework.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Admin.Server.Features.Inventory.Services;

/// <summary>
/// 库存四层一致性每日后台核对周期任务（Spec §11.3：默认每 24 小时遍历活跃租户执行 C-01～C-04）。
/// </summary>
public sealed class InventoryConsistencyCheckJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PeriodicJobOptions> options,
    IHostEnvironment hostEnvironment)
    : TenantPeriodicJobService(scopeFactory, options, hostEnvironment)
{
    protected override TimeSpan GetInterval(PeriodicJobOptions opts)
        => TimeSpan.FromHours(24);

    protected override async Task ExecuteForTenantAsync(
        IServiceProvider sp,
        TenantExecutionInfo tenant,
        CancellationToken ct)
    {
        var consistencyService = sp.GetRequiredService<IInventoryConsistencyService>();
        await consistencyService.RunCheckAsync(ct);
    }
}
