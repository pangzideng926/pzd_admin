using Admin.Server.Features.System.Outbox.Entities;

namespace Admin.Server.Features.System.Outbox;

public interface IOutboxHandler
{
    string Type { get; }
    Task HandleAsync(SysOutbox message, CancellationToken ct = default);
}
