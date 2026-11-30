namespace Admin.Server.Features.System.Tasks;

/// <summary>任务首次超时提醒通知载荷。</summary>
public sealed record TaskTimeoutReminderNotification(
    long TenantId,
    long TaskId,
    string TaskType,
    string Title,
    DateTime DueAt,
    IReadOnlyList<long> RecipientUserIds,
    IReadOnlyList<long> CcUserIds);

/// <summary>任务超时升级通知载荷。</summary>
public sealed record TaskEscalatedNotification(
    long TenantId,
    long TaskId,
    string TaskType,
    string Title,
    int FromLevel,
    int ToLevel,
    long ToGroupId,
    IReadOnlyList<long> RecipientUserIds,
    IReadOnlyList<long> CcUserIds);

/// <summary>
/// 任务通知发布抽象（默认空实现；合并 Outbox 后可替换为写往 <c>sys_outbox</c> 的发布器）。
/// </summary>
public interface ITaskNotificationPublisher
{
    Task PublishTimeoutReminderAsync(TaskTimeoutReminderNotification notification, CancellationToken ct = default);
    Task PublishEscalatedAsync(TaskEscalatedNotification notification, CancellationToken ct = default);
}

/// <summary>默认空通知发布器。</summary>
public sealed class NullTaskNotificationPublisher : ITaskNotificationPublisher
{
    public Task PublishTimeoutReminderAsync(TaskTimeoutReminderNotification notification, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task PublishEscalatedAsync(TaskEscalatedNotification notification, CancellationToken ct = default)
        => Task.CompletedTask;
}
