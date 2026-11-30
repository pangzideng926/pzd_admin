using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Context;

namespace Admin.Framework.Jobs;

public sealed class PeriodicJobOptions
{
    public const string SectionName = "PeriodicJobs";

    public bool Enabled { get; set; } = true;
    public bool EnableInTesting { get; set; }
    public int OutboxPollSeconds { get; set; } = 5;
    public int TaskScanSeconds { get; set; } = 60;
}

public sealed record TenantExecutionInfo(long Id, string Code, string Name);

public interface ITenantExecutionProvider
{
    Task<IReadOnlyList<TenantExecutionInfo>> GetActiveTenantsAsync(CancellationToken ct = default);
}

public sealed class EmptyTenantExecutionProvider : ITenantExecutionProvider
{
    public Task<IReadOnlyList<TenantExecutionInfo>> GetActiveTenantsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<TenantExecutionInfo>>([]);
}

public abstract class TenantPeriodicJobService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<PeriodicJobOptions> _options;
    private readonly IHostEnvironment _hostEnvironment;
    private readonly ILogger _logger;

    protected TenantPeriodicJobService(
        IServiceScopeFactory scopeFactory,
        IOptions<PeriodicJobOptions> options,
        IHostEnvironment hostEnvironment,
        ILogger? logger = null)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _hostEnvironment = hostEnvironment;
        _logger = (logger ?? Log.Logger).ForContext(GetType());
    }

    protected PeriodicJobOptions Options => _options.Value;
    protected ILogger Logger => _logger;

    protected virtual TimeSpan GetInterval(PeriodicJobOptions options)
        => TimeSpan.FromSeconds(Math.Max(1, options.TaskScanSeconds));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = _options.Value;
        if (!opts.Enabled)
            return;

        if (_hostEnvironment.IsEnvironment("Testing") && !opts.EnableInTesting)
            return;

        var interval = GetInterval(opts);
        if (interval <= TimeSpan.Zero)
            interval = TimeSpan.FromSeconds(5);

        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ExecuteOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Periodic job {JobName} tick failed", GetType().Name);
            }
        }
    }

    public async Task ExecuteOnceAsync(CancellationToken ct = default)
    {
        if (!_options.Value.Enabled)
            return;

        IReadOnlyList<TenantExecutionInfo> tenants;
        using (var listScope = _scopeFactory.CreateScope())
        {
            var provider = listScope.ServiceProvider.GetRequiredService<ITenantExecutionProvider>();
            tenants = await provider.GetActiveTenantsAsync(ct);
        }

        if (tenants.Count == 0)
            return;

        var successCount = 0;
        var failureCount = 0;

        foreach (var tenant in tenants)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                using var tenantScope = _scopeFactory.CreateScope();
                var currentTenant = tenantScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
                using var tenantCtx = currentTenant.Change(tenant.Id);
                using var traceCtx = TraceContext.CurrentTraceId is null
                    ? TraceContext.BeginScope(Guid.NewGuid().ToString("N"))
                    : null;
                using var tenantLogProp = LogContext.PushProperty("TenantId", tenant.Id);
                using var codeLogProp = LogContext.PushProperty("TenantCode", tenant.Code);

                await ExecuteForTenantAsync(tenantScope.ServiceProvider, tenant, ct);
                successCount++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failureCount++;
                _logger.Error(
                    ex,
                    "Periodic job {JobName} failed for tenant {TenantId} ({TenantCode})",
                    GetType().Name,
                    tenant.Id,
                    tenant.Code);
            }
        }

        _logger.Information(
            "Periodic job {JobName} finished: {TotalCount} tenants, {SuccessCount} succeeded, {FailureCount} failed",
            GetType().Name,
            tenants.Count,
            successCount,
            failureCount);
    }

    protected abstract Task ExecuteForTenantAsync(
        IServiceProvider sp,
        TenantExecutionInfo tenant,
        CancellationToken ct);
}
