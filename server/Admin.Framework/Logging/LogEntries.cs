namespace Admin.Framework.Logging;

public abstract record LogEntryBase
{
    public long? TenantId { get; init; }
    public string? TraceId { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

public sealed record LoginLogEntry : LogEntryBase
{
    public string TenantCode { get; init; } = string.Empty;
    public string Account { get; init; } = string.Empty;
    public string Client { get; init; } = "web";
    public bool Success { get; init; }
    public string? FailReason { get; init; }
    public string? Ip { get; init; }
    public string? UserAgent { get; init; }
}

public sealed record OpLogEntry : LogEntryBase
{
    public string Module { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public string Method { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? RequestParams { get; init; }
    public int ResultCode { get; init; }
    public long ElapsedMs { get; init; }
    public long? OperatorId { get; init; }
    public string? OperatorAccount { get; init; }
    public string? Ip { get; init; }
    public string? UserAgent { get; init; }
}

public sealed record ExLogEntry : LogEntryBase
{
    public string ExceptionType { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string? StackTrace { get; init; }
    public string Method { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? RequestParams { get; init; }
    public long? UserId { get; init; }
    public string? Ip { get; init; }
}

public sealed record DiffLogEntry : LogEntryBase
{
    public string TableName { get; init; } = string.Empty;
    public string? PrimaryKey { get; init; }
    public string DiffType { get; init; } = string.Empty;
    public string? BeforeJson { get; init; }
    public string? AfterJson { get; init; }
    public long? OperatorId { get; init; }
    public string? OperatorAccount { get; init; }
}
