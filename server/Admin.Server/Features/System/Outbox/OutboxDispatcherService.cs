using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.System.Outbox.Entities;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Context;
using SqlSugar;

namespace Admin.Server.Features.System.Outbox;

public sealed class OutboxDispatcherService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider)
{
    public const int MaxAttempts = 5;

    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(10)
    ];

    private static readonly Serilog.ILogger Logger = Log.ForContext<OutboxDispatcherService>();

    public async Task<int> DispatchPendingAsync(int batchSize = 50, CancellationToken ct = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        List<long> candidateIds;

        IDisposable? tenantBypass = currentTenant.TenantId.HasValue ? null : db.WithoutTenantFilter();
        try
        {
            candidateIds = await db.Queryable<SysOutbox>()
                .Where(x => x.Status == OutboxStatus.Pending
                            && (x.NextRetryAt == null || x.NextRetryAt <= utcNow))
                .OrderBy(x => x.CreatedAt)
                .OrderBy(x => x.Id)
                .Take(Math.Max(1, batchSize))
                .Select(x => x.Id)
                .ToListAsync(ct);
        }
        finally
        {
            tenantBypass?.Dispose();
        }

        var processedCount = 0;
        foreach (var id in candidateIds)
        {
            ct.ThrowIfCancellationRequested();
            if (await DispatchMessageAsync(id, ct))
            {
                processedCount++;
            }
        }

        return processedCount;
    }

    public async Task<bool> DispatchMessageAsync(long outboxId, CancellationToken ct = default)
    {
        using var msgScope = scopeFactory.CreateScope();
        var msgDb = msgScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();

        SysOutbox? message;
        using (msgDb.WithoutTenantFilter())
        using (msgDb.WithoutDataScopeFilter())
        {
            message = await msgDb.Queryable<SysOutbox>()
                .Where(x => x.Id == outboxId)
                .FirstAsync(ct);
        }

        if (message is null || string.Equals(message.Status, OutboxStatus.Processed, StringComparison.Ordinal))
            return false;

        var msgTenant = msgScope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using var tenantScope = msgTenant.Change(message.TenantId > 0 ? message.TenantId : null);
        using var traceScope = TraceContext.BeginScope(message.TraceId);
        using var serilogTrace = string.IsNullOrWhiteSpace(message.TraceId)
            ? null
            : LogContext.PushProperty("TraceId", message.TraceId);

        var attemptNumber = message.Attempts + 1;

        try
        {
            var handlers = msgScope.ServiceProvider
                .GetServices<IOutboxHandler>()
                .Where(h => string.Equals(h.Type, message.Type, StringComparison.Ordinal))
                .ToList();

            if (handlers.Count == 0)
            {
                throw new InvalidOperationException($"未找到类型为 '{message.Type}' 的 Outbox 处理器");
            }

            foreach (var handler in handlers)
            {
                await handler.HandleAsync(message, ct);
            }

            var completedAt = timeProvider.GetUtcNow().UtcDateTime;
            using var statusScope = scopeFactory.CreateScope();
            var statusDb = statusScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (statusDb.WithoutTenantFilter())
            using (statusDb.WithoutDataScopeFilter())
            {
                var affected = await statusDb.Updateable<SysOutbox>()
                    .SetColumns(x => new SysOutbox
                    {
                        Status = OutboxStatus.Processed,
                        ProcessedAt = completedAt,
                        Error = null,
                        NextRetryAt = null,
                        Attempts = attemptNumber,
                        UpdatedAt = completedAt
                    })
                    .Where(x => x.Id == outboxId && x.Status != OutboxStatus.Processed && !x.IsDeleted)
                    .ExecuteCommandAsync(ct);

                return affected > 0;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failedAt = timeProvider.GetUtcNow().UtcDateTime;
            var isTerminalFailure = attemptNumber >= MaxAttempts;
            var nextStatus = isTerminalFailure ? OutboxStatus.Failed : OutboxStatus.Pending;
            DateTime? nextRetryAt = isTerminalFailure
                ? null
                : failedAt.Add(GetBackoffDelay(attemptNumber));
            var errorText = LogSanitizer.Truncate(ex.ToString(), 4000);

            Logger.Warning(
                ex,
                "Outbox message {OutboxId} ({Type}) attempt {Attempt}/{MaxAttempts} failed; next status: {Status}",
                outboxId,
                message.Type,
                attemptNumber,
                MaxAttempts,
                nextStatus);

            using var statusScope = scopeFactory.CreateScope();
            var statusDb = statusScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (statusDb.WithoutTenantFilter())
            using (statusDb.WithoutDataScopeFilter())
            {
                await statusDb.Updateable<SysOutbox>()
                    .SetColumns(x => new SysOutbox
                    {
                        Status = nextStatus,
                        Attempts = attemptNumber,
                        NextRetryAt = nextRetryAt,
                        Error = errorText,
                        UpdatedAt = failedAt
                    })
                    .Where(x => x.Id == outboxId && x.Status != OutboxStatus.Processed && !x.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }

            return false;
        }
    }

    private static TimeSpan GetBackoffDelay(int attemptNumber)
    {
        var index = Math.Clamp(attemptNumber - 1, 0, RetryDelays.Length - 1);
        return RetryDelays[index];
    }
}
