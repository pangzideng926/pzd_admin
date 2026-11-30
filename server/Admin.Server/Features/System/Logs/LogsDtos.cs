using Admin.Framework.Web;
using FluentValidation;

namespace Admin.Server.Features.System.Logs;

public class LogTimePageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
}

public sealed class LoginLogQuery : LogTimePageQuery
{
    public string? Account { get; set; }
    public bool? Success { get; set; }
}

public sealed class OpLogQuery : LogTimePageQuery
{
    public string? Module { get; set; }
    public string? Action { get; set; }
    public string? OperatorAccount { get; set; }
    public int? ResultCode { get; set; }
    public string? TraceId { get; set; }
}

public sealed class ExLogQuery : LogTimePageQuery
{
    public string? ExceptionType { get; set; }
    public string? TraceId { get; set; }
}

public sealed class DiffLogQuery : LogTimePageQuery
{
    public string? TableName { get; set; }
    public string? PrimaryKey { get; set; }
    public string? DiffType { get; set; }
    public string? TraceId { get; set; }
}

public sealed class LogExportQuery : LogTimePageQuery
{
    public string? Account { get; set; }
    public bool? Success { get; set; }
    public string? Module { get; set; }
    public string? Action { get; set; }
    public string? OperatorAccount { get; set; }
    public int? ResultCode { get; set; }
    public string? ExceptionType { get; set; }
    public string? TraceId { get; set; }
    public string? TableName { get; set; }
    public string? PrimaryKey { get; set; }
    public string? DiffType { get; set; }
}

public sealed record LoginLogDto(
    long Id,
    long TenantId,
    string TenantCode,
    string Account,
    string Client,
    bool Success,
    string? FailReason,
    string? Ip,
    string? UserAgent,
    DateTime CreatedAt);

public sealed record OpLogDto(
    long Id,
    long TenantId,
    string Module,
    string Action,
    string Method,
    string Url,
    string? RequestParams,
    int ResultCode,
    long ElapsedMs,
    long? OperatorId,
    string? OperatorAccount,
    string? Ip,
    string? UserAgent,
    DateTime CreatedAt,
    string? TraceId = null);

public sealed record ExLogDto(
    long Id,
    long TenantId,
    string ExceptionType,
    string Message,
    string? StackTrace,
    string Method,
    string Url,
    string? RequestParams,
    string? TraceId,
    long? UserId,
    string? Ip,
    DateTime CreatedAt);

public sealed record DiffLogDto(
    long Id,
    long TenantId,
    string TableName,
    string? PrimaryKey,
    string DiffType,
    string? BeforeJson,
    string? AfterJson,
    long? OperatorId,
    string? OperatorAccount,
    DateTime CreatedAt,
    string? TraceId = null);

public sealed record CleanLogsRequest(string LogType, int RetainDays);

public sealed record CleanLogsResponse(int DeletedCount);

public sealed class CleanLogsRequestValidator : AbstractValidator<CleanLogsRequest>
{
    private static readonly string[] AllowedTypes = ["login", "op", "ex", "diff", "all"];

    public CleanLogsRequestValidator()
    {
        RuleFor(x => x.LogType)
            .NotEmpty().WithMessage("日志类型不能为空")
            .Must(t => AllowedTypes.Contains(t.Trim().ToLowerInvariant()))
            .WithMessage("日志类型必须为 login、op、ex、diff 或 all");

        RuleFor(x => x.RetainDays)
            .GreaterThanOrEqualTo(0).WithMessage("保留天数不能小于 0");
    }
}
