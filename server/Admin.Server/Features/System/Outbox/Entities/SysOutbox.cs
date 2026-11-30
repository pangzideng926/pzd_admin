using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Outbox.Entities;

public static class OutboxStatus
{
    public const string Pending = "Pending";
    public const string Processed = "Processed";
    public const string Failed = "Failed";
}

[SugarTable("sys_outbox")]
public class SysOutbox : EntityBase
{
    [SugarColumn(ColumnName = "type", Length = 128)]
    public string Type { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "payload_json", ColumnDataType = "text")]
    public string PayloadJson { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = OutboxStatus.Pending;

    [SugarColumn(ColumnName = "attempts")]
    public int Attempts { get; set; }

    [SugarColumn(ColumnName = "next_retry_at", IsNullable = true)]
    public DateTime? NextRetryAt { get; set; }

    [SugarColumn(ColumnName = "error", ColumnDataType = "text", IsNullable = true)]
    public string? Error { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 128, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "processed_at", IsNullable = true)]
    public DateTime? ProcessedAt { get; set; }

    [SugarColumn(ColumnName = "biz_key", Length = 128, IsNullable = true)]
    public string? BizKey { get; set; }
}
