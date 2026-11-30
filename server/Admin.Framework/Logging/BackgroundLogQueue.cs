using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Admin.Framework.Logging;

public interface IBackgroundLogQueue
{
    bool Enqueue(LogEntryBase entry);
    Task<bool> WaitForDrainAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
}

public interface IBackgroundLogWriter
{
    Task WriteBatchAsync(IReadOnlyList<LogEntryBase> entries, CancellationToken cancellationToken = default);
}

public sealed class NullBackgroundLogWriter : IBackgroundLogWriter
{
    public Task WriteBatchAsync(IReadOnlyList<LogEntryBase> entries, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}

public sealed class ChannelBackgroundLogQueue : IBackgroundLogQueue
{
    private readonly Channel<LogEntryBase> _channel;
    private readonly object _drainLock = new();
    private TaskCompletionSource<bool> _drainedTcs;
    private long _pendingCount;

    public ChannelBackgroundLogQueue(int capacity = 4096)
    {
        _channel = Channel.CreateBounded<LogEntryBase>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

        _drainedTcs = CreateCompletedTcs();
    }

    internal ChannelReader<LogEntryBase> Reader => _channel.Reader;

    public bool Enqueue(LogEntryBase entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_drainLock)
        {
            if (_pendingCount == 0 && _drainedTcs.Task.IsCompleted)
            {
                _drainedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            _pendingCount++;
        }

        if (_channel.Writer.TryWrite(entry))
            return true;

        MarkProcessed(1);
        Log.ForContext<ChannelBackgroundLogQueue>()
            .Warning("Background log queue is full; dropping {LogType}", entry.GetType().Name);
        return false;
    }

    public async Task<bool> WaitForDrainAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Task waitTask;
        lock (_drainLock)
        {
            if (_pendingCount <= 0)
                return true;

            waitTask = _drainedTcs.Task;
        }

        try
        {
            await waitTask.WaitAsync(timeout, cancellationToken);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    internal void MarkProcessed(int count)
    {
        if (count <= 0)
            return;

        TaskCompletionSource<bool>? toComplete = null;
        lock (_drainLock)
        {
            _pendingCount = Math.Max(0, _pendingCount - count);
            if (_pendingCount == 0 && !_drainedTcs.Task.IsCompleted)
            {
                toComplete = _drainedTcs;
            }
        }

        toComplete?.TrySetResult(true);
    }

    private static TaskCompletionSource<bool> CreateCompletedTcs()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult(true);
        return tcs;
    }
}

public sealed class LogQueueHostedService(
    ChannelBackgroundLogQueue queue,
    IServiceScopeFactory scopeFactory) : BackgroundService
{
    private const int MaxBatchSize = 64;
    private static readonly ILogger Logger = Log.ForContext<LogQueueHostedService>();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = queue.Reader;
        var batch = new List<LogEntryBase>(MaxBatchSize);

        try
        {
            while (await reader.WaitToReadAsync(stoppingToken))
            {
                DrainAvailable(reader, batch);
                if (batch.Count > 0)
                {
                    await FlushBatchAsync(batch, stoppingToken);
                    batch.Clear();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown
        }
        finally
        {
            // Flush any remaining items on shutdown
            DrainAvailable(reader, batch);
            while (batch.Count > 0)
            {
                await FlushBatchAsync(batch, CancellationToken.None);
                batch.Clear();
                DrainAvailable(reader, batch);
            }
        }
    }

    private static void DrainAvailable(ChannelReader<LogEntryBase> reader, List<LogEntryBase> batch)
    {
        while (batch.Count < MaxBatchSize && reader.TryRead(out var entry))
        {
            batch.Add(entry);
        }
    }

    private async Task FlushBatchAsync(List<LogEntryBase> batch, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var writer = scope.ServiceProvider.GetRequiredService<IBackgroundLogWriter>();
            await writer.WriteBatchAsync(batch, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to write {Count} background log entries", batch.Count);
        }
        finally
        {
            queue.MarkProcessed(batch.Count);
        }
    }
}
