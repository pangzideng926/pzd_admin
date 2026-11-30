using Admin.Framework.Jobs;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Outbox.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Serilog;

namespace Admin.Server.Features.System.Tasks;

/// <summary>
/// 将任务超时提醒与升级事件同事务写入 Outbox。
/// </summary>
public sealed class OutboxTaskNotificationPublisher(IOutboxService outboxService) : ITaskNotificationPublisher
{
    public const string TimeoutReminderType = "task.timeout_reminder";
    public const string EscalatedType = "task.escalated";

    public Task PublishTimeoutReminderAsync(TaskTimeoutReminderNotification notification, CancellationToken ct = default)
        => outboxService.EnqueueAsync(
            TimeoutReminderType,
            notification,
            bizKey: $"task-remind-{notification.TaskId}",
            ct: ct);

    public Task PublishEscalatedAsync(TaskEscalatedNotification notification, CancellationToken ct = default)
        => outboxService.EnqueueAsync(
            EscalatedType,
            notification,
            bizKey: $"task-escalate-{notification.TaskId}-L{notification.ToLevel}",
            ct: ct);
}

/// <summary>
/// Outbox 任务通知处理器：按源租户与源 TraceId 记录投递审计日志。
/// </summary>
public sealed class TaskReminderOutboxHandler : IOutboxHandler
{
    public string Type => OutboxTaskNotificationPublisher.TimeoutReminderType;

    public Task HandleAsync(SysOutbox message, CancellationToken ct = default)
    {
        Log.ForContext<TaskReminderOutboxHandler>()
            .Information("Dispatched task timeout reminder message {OutboxId} biz={BizKey}", message.Id, message.BizKey);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Outbox 任务升级通知处理器。
/// </summary>
public sealed class TaskEscalatedOutboxHandler : IOutboxHandler
{
    public string Type => OutboxTaskNotificationPublisher.EscalatedType;

    public Task HandleAsync(SysOutbox message, CancellationToken ct = default)
    {
        Log.ForContext<TaskEscalatedOutboxHandler>()
            .Information("Dispatched task escalation message {OutboxId} biz={BizKey}", message.Id, message.BizKey);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 任务超时扫描后台周期作业。
/// </summary>
public sealed class TaskTimeoutScanJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PeriodicJobOptions> options,
    IHostEnvironment hostEnvironment,
    TimeProvider timeProvider)
    : TenantPeriodicJobService(scopeFactory, options, hostEnvironment)
{
    protected override TimeSpan GetInterval(PeriodicJobOptions opts)
        => TimeSpan.FromSeconds(Math.Max(1, opts.TaskScanSeconds));

    protected override async Task ExecuteForTenantAsync(
        IServiceProvider sp,
        TenantExecutionInfo tenant,
        CancellationToken ct)
    {
        var scanService = sp.GetRequiredService<TaskTimeoutScanService>();
        await scanService.ScanCurrentTenantAsync(timeProvider.GetUtcNow().UtcDateTime, ct);
    }
}

/// <summary>
/// 任务与 Outbox 集成及后台作业注册扩展。
/// </summary>
public static class TaskOutboxBridgeExtensions
{
    public static IServiceCollection AddTaskOutboxIntegration(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Scoped<ITaskNotificationPublisher, OutboxTaskNotificationPublisher>());
        services.AddScoped<IOutboxHandler, TaskReminderOutboxHandler>();
        services.AddScoped<IOutboxHandler, TaskEscalatedOutboxHandler>();
        services.AddSingleton<TaskTimeoutScanJob>();
        services.AddHostedService(sp => sp.GetRequiredService<TaskTimeoutScanJob>());
        return services;
    }
}
