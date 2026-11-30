using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Logs.Entities;

[SugarTable("sys_log_login")]
public class SysLoginLog : EntityBase
{
    [SugarColumn(ColumnName = "tenant_code", Length = 64)]
    public string TenantCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "account", Length = 64)]
    public string Account { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "client", Length = 32)]
    public string Client { get; set; } = "web";

    [SugarColumn(ColumnName = "success")]
    public bool Success { get; set; }

    [SugarColumn(ColumnName = "fail_reason", Length = 500, IsNullable = true)]
    public string? FailReason { get; set; }

    [SugarColumn(ColumnName = "ip", Length = 64, IsNullable = true)]
    public string? Ip { get; set; }

    [SugarColumn(ColumnName = "user_agent", Length = 500, IsNullable = true)]
    public string? UserAgent { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 128, IsNullable = true)]
    public string? TraceId { get; set; }
}

[SugarTable("sys_log_op")]
public class SysOpLog : EntityBase
{
    [SugarColumn(ColumnName = "module", Length = 100)]
    public string Module { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "action", Length = 100)]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "method", Length = 16)]
    public string Method { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "url", Length = 500)]
    public string Url { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "request_params", ColumnDataType = "text", IsNullable = true)]
    public string? RequestParams { get; set; }

    [SugarColumn(ColumnName = "result_code")]
    public int ResultCode { get; set; }

    [SugarColumn(ColumnName = "elapsed_ms")]
    public long ElapsedMs { get; set; }

    [SugarColumn(ColumnName = "operator_id", IsNullable = true)]
    public long? OperatorId { get; set; }

    [SugarColumn(ColumnName = "operator_account", Length = 64, IsNullable = true)]
    public string? OperatorAccount { get; set; }

    [SugarColumn(ColumnName = "ip", Length = 64, IsNullable = true)]
    public string? Ip { get; set; }

    [SugarColumn(ColumnName = "user_agent", Length = 500, IsNullable = true)]
    public string? UserAgent { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 128, IsNullable = true)]
    public string? TraceId { get; set; }
}

[SugarTable("sys_log_ex")]
public class SysExLog : EntityBase
{
    [SugarColumn(ColumnName = "exception_type", Length = 256)]
    public string ExceptionType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "message", Length = 2000)]
    public string Message { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "stack_trace", ColumnDataType = "text", IsNullable = true)]
    public string? StackTrace { get; set; }

    [SugarColumn(ColumnName = "method", Length = 16)]
    public string Method { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "url", Length = 500)]
    public string Url { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "request_params", ColumnDataType = "text", IsNullable = true)]
    public string? RequestParams { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 128, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "user_id", IsNullable = true)]
    public long? UserId { get; set; }

    [SugarColumn(ColumnName = "ip", Length = 64, IsNullable = true)]
    public string? Ip { get; set; }
}

[SugarTable("sys_log_diff")]
public class SysDiffLog : EntityBase
{
    [SugarColumn(ColumnName = "table_name", Length = 128)]
    public string TableName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "primary_key", Length = 128, IsNullable = true)]
    public string? PrimaryKey { get; set; }

    [SugarColumn(ColumnName = "diff_type", Length = 32)]
    public string DiffType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "before_json", ColumnDataType = "text", IsNullable = true)]
    public string? BeforeJson { get; set; }

    [SugarColumn(ColumnName = "after_json", ColumnDataType = "text", IsNullable = true)]
    public string? AfterJson { get; set; }

    [SugarColumn(ColumnName = "operator_id", IsNullable = true)]
    public long? OperatorId { get; set; }

    [SugarColumn(ColumnName = "operator_account", Length = 64, IsNullable = true)]
    public string? OperatorAccount { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 128, IsNullable = true)]
    public string? TraceId { get; set; }
}
