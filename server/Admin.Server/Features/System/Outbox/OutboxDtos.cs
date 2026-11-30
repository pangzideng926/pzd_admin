using Admin.Framework.Web;

namespace Admin.Server.Features.System.Outbox;

public sealed class OutboxQuery : PageQuery
{
    public string? Status { get; set; }
    public string? Type { get; set; }
    public string? TraceId { get; set; }
    public string? BizKey { get; set; }
    public string? Keyword { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
}

public sealed record OutboxDto(
    long Id,
    long TenantId,
    string Type,
    string PayloadJson,
    string Status,
    int Attempts,
    DateTime? NextRetryAt,
    string? Error,
    string? TraceId,
    DateTime? ProcessedAt,
    string? BizKey,
    DateTime CreatedAt,
    DateTime UpdatedAt);
