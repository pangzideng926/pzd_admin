using Admin.Framework.Jobs;
using Admin.Framework.Persistence;
using Admin.Server.Features.System.Tenants.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace Admin.Server.Features.System.Outbox;

public sealed class SysTenantExecutionProvider(
    ISqlSugarClient db,
    TimeProvider timeProvider) : ITenantExecutionProvider
{
    public async Task<IReadOnlyList<TenantExecutionInfo>> GetActiveTenantsAsync(CancellationToken ct = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenants = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted && t.Status == 1)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            return tenants
                .Where(t => !t.ExpireAt.HasValue || t.ExpireAt.Value > now)
                .Select(t => new TenantExecutionInfo(t.Id, t.Code, t.Name))
                .ToArray();
        }
    }
}

public sealed class OutboxDispatchJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PeriodicJobOptions> options,
    IHostEnvironment hostEnvironment)
    : TenantPeriodicJobService(scopeFactory, options, hostEnvironment)
{
    protected override TimeSpan GetInterval(PeriodicJobOptions opts)
        => TimeSpan.FromSeconds(Math.Max(1, opts.OutboxPollSeconds));

    protected override async Task ExecuteForTenantAsync(
        IServiceProvider sp,
        TenantExecutionInfo tenant,
        CancellationToken ct)
    {
        var dispatcher = sp.GetRequiredService<OutboxDispatcherService>();
        await dispatcher.DispatchPendingAsync(ct: ct);
    }
}
