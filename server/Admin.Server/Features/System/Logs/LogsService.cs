using System.Globalization;
using System.Text;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Logs.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Logs;

public interface ILogsService
{
    Task<PagedResult<LoginLogDto>> GetLoginPageAsync(LoginLogQuery query, CancellationToken ct = default);
    Task<LoginLogDto> GetLoginByIdAsync(long id, CancellationToken ct = default);

    Task<PagedResult<OpLogDto>> GetOpPageAsync(OpLogQuery query, CancellationToken ct = default);
    Task<OpLogDto> GetOpByIdAsync(long id, CancellationToken ct = default);

    Task<PagedResult<ExLogDto>> GetExPageAsync(ExLogQuery query, CancellationToken ct = default);
    Task<ExLogDto> GetExByIdAsync(long id, CancellationToken ct = default);

    Task<PagedResult<DiffLogDto>> GetDiffPageAsync(DiffLogQuery query, CancellationToken ct = default);
    Task<DiffLogDto> GetDiffByIdAsync(long id, CancellationToken ct = default);

    Task<(byte[] Content, string FileName)> ExportCsvAsync(string type, LogExportQuery query, CancellationToken ct = default);
    Task<CleanLogsResponse> CleanAsync(CleanLogsRequest request, CancellationToken ct = default);
}

public sealed class LogsService(ISqlSugarClient db) : ILogsService
{
    private const int MaxExportRows = 10_000;

    public Task<PagedResult<LoginLogDto>> GetLoginPageAsync(LoginLogQuery query, CancellationToken ct = default)
        => GetPagedAsync(BuildLoginQuery(query), query, MapLoginDto, ct);

    public Task<LoginLogDto> GetLoginByIdAsync(long id, CancellationToken ct = default)
        => GetByIdAsync<SysLoginLog, LoginLogDto>(id, "登录日志不存在", MapLoginDto, ct);

    public Task<PagedResult<OpLogDto>> GetOpPageAsync(OpLogQuery query, CancellationToken ct = default)
        => GetPagedAsync(BuildOpQuery(query), query, MapOpDto, ct);

    public Task<OpLogDto> GetOpByIdAsync(long id, CancellationToken ct = default)
        => GetByIdAsync<SysOpLog, OpLogDto>(id, "操作日志不存在", MapOpDto, ct);

    public Task<PagedResult<ExLogDto>> GetExPageAsync(ExLogQuery query, CancellationToken ct = default)
        => GetPagedAsync(BuildExQuery(query), query, MapExDto, ct);

    public Task<ExLogDto> GetExByIdAsync(long id, CancellationToken ct = default)
        => GetByIdAsync<SysExLog, ExLogDto>(id, "异常日志不存在", MapExDto, ct);

    public Task<PagedResult<DiffLogDto>> GetDiffPageAsync(DiffLogQuery query, CancellationToken ct = default)
        => GetPagedAsync(BuildDiffQuery(query), query, MapDiffDto, ct);

    public Task<DiffLogDto> GetDiffByIdAsync(long id, CancellationToken ct = default)
        => GetByIdAsync<SysDiffLog, DiffLogDto>(id, "数据变更日志不存在", MapDiffDto, ct);

    public async Task<(byte[] Content, string FileName)> ExportCsvAsync(
        string type,
        LogExportQuery query,
        CancellationToken ct = default)
    {
        var normalized = type.Trim().ToLowerInvariant();
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        switch (normalized)
        {
            case "login":
            {
                var rows = await BuildLoginQuery(new LoginLogQuery
                    {
                        Keyword = query.Keyword,
                        Account = query.Account,
                        Success = query.Success,
                        StartTime = query.StartTime,
                        EndTime = query.EndTime
                    })
                    .OrderByDescending(x => x.CreatedAt)
                    .OrderByDescending(x => x.Id)
                    .Take(MaxExportRows)
                    .ToListAsync(ct);

                var bytes = BuildCsvBytes(
                    ["Id", "TenantId", "TenantCode", "Account", "Client", "Success", "FailReason", "Ip", "UserAgent", "CreatedAt"],
                    rows,
                    x =>
                    [
                        x.Id.ToString(CultureInfo.InvariantCulture),
                        x.TenantId.ToString(CultureInfo.InvariantCulture),
                        x.TenantCode,
                        x.Account,
                        x.Client,
                        x.Success ? "true" : "false",
                        x.FailReason,
                        x.Ip,
                        x.UserAgent,
                        FormatLocalCsvTimestamp(x.CreatedAt)
                    ]);
                return (bytes, $"login-logs-{stamp}.csv");
            }

            case "op":
            {
                var rows = await BuildOpQuery(new OpLogQuery
                    {
                        Keyword = query.Keyword,
                        Module = query.Module,
                        Action = query.Action,
                        OperatorAccount = query.OperatorAccount,
                        ResultCode = query.ResultCode,
                        TraceId = query.TraceId,
                        StartTime = query.StartTime,
                        EndTime = query.EndTime
                    })
                    .OrderByDescending(x => x.CreatedAt)
                    .OrderByDescending(x => x.Id)
                    .Take(MaxExportRows)
                    .ToListAsync(ct);

                var bytes = BuildCsvBytes(
                    ["Id", "TenantId", "Module", "Action", "Method", "Url", "RequestParams", "ResultCode", "ElapsedMs", "OperatorId", "OperatorAccount", "Ip", "UserAgent", "TraceId", "CreatedAt"],
                    rows,
                    x =>
                    [
                        x.Id.ToString(CultureInfo.InvariantCulture),
                        x.TenantId.ToString(CultureInfo.InvariantCulture),
                        x.Module,
                        x.Action,
                        x.Method,
                        x.Url,
                        x.RequestParams,
                        x.ResultCode.ToString(CultureInfo.InvariantCulture),
                        x.ElapsedMs.ToString(CultureInfo.InvariantCulture),
                        x.OperatorId?.ToString(CultureInfo.InvariantCulture),
                        x.OperatorAccount,
                        x.Ip,
                        x.UserAgent,
                        x.TraceId,
                        FormatLocalCsvTimestamp(x.CreatedAt)
                    ]);
                return (bytes, $"op-logs-{stamp}.csv");
            }

            case "ex":
            {
                var rows = await BuildExQuery(new ExLogQuery
                    {
                        Keyword = query.Keyword,
                        ExceptionType = query.ExceptionType,
                        TraceId = query.TraceId,
                        StartTime = query.StartTime,
                        EndTime = query.EndTime
                    })
                    .OrderByDescending(x => x.CreatedAt)
                    .OrderByDescending(x => x.Id)
                    .Take(MaxExportRows)
                    .ToListAsync(ct);

                var bytes = BuildCsvBytes(
                    ["Id", "TenantId", "ExceptionType", "Message", "StackTrace", "Method", "Url", "RequestParams", "TraceId", "UserId", "Ip", "CreatedAt"],
                    rows,
                    x =>
                    [
                        x.Id.ToString(CultureInfo.InvariantCulture),
                        x.TenantId.ToString(CultureInfo.InvariantCulture),
                        x.ExceptionType,
                        x.Message,
                        x.StackTrace,
                        x.Method,
                        x.Url,
                        x.RequestParams,
                        x.TraceId,
                        x.UserId?.ToString(CultureInfo.InvariantCulture),
                        x.Ip,
                        FormatLocalCsvTimestamp(x.CreatedAt)
                    ]);
                return (bytes, $"ex-logs-{stamp}.csv");
            }

            case "diff":
            {
                var rows = await BuildDiffQuery(new DiffLogQuery
                    {
                        Keyword = query.Keyword,
                        TableName = query.TableName,
                        PrimaryKey = query.PrimaryKey,
                        DiffType = query.DiffType,
                        TraceId = query.TraceId,
                        StartTime = query.StartTime,
                        EndTime = query.EndTime
                    })
                    .OrderByDescending(x => x.CreatedAt)
                    .OrderByDescending(x => x.Id)
                    .Take(MaxExportRows)
                    .ToListAsync(ct);

                var bytes = BuildCsvBytes(
                    ["Id", "TenantId", "TableName", "PrimaryKey", "DiffType", "BeforeJson", "AfterJson", "OperatorId", "OperatorAccount", "TraceId", "CreatedAt"],
                    rows,
                    x =>
                    [
                        x.Id.ToString(CultureInfo.InvariantCulture),
                        x.TenantId.ToString(CultureInfo.InvariantCulture),
                        x.TableName,
                        x.PrimaryKey,
                        x.DiffType,
                        x.BeforeJson,
                        x.AfterJson,
                        x.OperatorId?.ToString(CultureInfo.InvariantCulture),
                        x.OperatorAccount,
                        x.TraceId,
                        FormatLocalCsvTimestamp(x.CreatedAt)
                    ]);
                return (bytes, $"diff-logs-{stamp}.csv");
            }

            default:
                throw new BizException("不支持的日志类型，仅支持 login、op、ex、diff");
        }
    }

    public async Task<CleanLogsResponse> CleanAsync(CleanLogsRequest request, CancellationToken ct = default)
    {
        if (request.RetainDays < 0)
            throw new BizException("保留天数不能小于 0");

        var logType = request.LogType.Trim().ToLowerInvariant();
        var cutoff = DateTime.UtcNow.AddDays(-request.RetainDays);
        var deleted = 0;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            switch (logType)
            {
                case "login":
                    deleted = await DeleteBeforeAsync<SysLoginLog>(cutoff, ct);
                    break;
                case "op":
                    deleted = await DeleteBeforeAsync<SysOpLog>(cutoff, ct);
                    break;
                case "ex":
                    deleted = await DeleteBeforeAsync<SysExLog>(cutoff, ct);
                    break;
                case "diff":
                    deleted = await DeleteBeforeAsync<SysDiffLog>(cutoff, ct);
                    break;
                case "all":
                    deleted += await DeleteBeforeAsync<SysLoginLog>(cutoff, ct);
                    deleted += await DeleteBeforeAsync<SysOpLog>(cutoff, ct);
                    deleted += await DeleteBeforeAsync<SysExLog>(cutoff, ct);
                    deleted += await DeleteBeforeAsync<SysDiffLog>(cutoff, ct);
                    break;
                default:
                    throw new BizException("日志类型必须为 login、op、ex、diff 或 all");
            }
        }

        return new CleanLogsResponse(deleted);
    }

    private Task<int> DeleteBeforeAsync<T>(DateTime cutoff, CancellationToken ct)
        where T : EntityBase, new()
        => db.Deleteable<T>()
            .Where(x => x.CreatedAt < cutoff)
            .ExecuteCommandAsync(ct);

    private ISugarQueryable<SysLoginLog> BuildLoginQuery(LoginLogQuery query)
    {
        var kw = query.Keyword?.Trim();
        var account = query.Account?.Trim();
        var start = NormalizeUtc(query.StartTime);
        var end = NormalizeUtc(query.EndTime);

        return db.Queryable<SysLoginLog>()
            .WhereIF(!string.IsNullOrEmpty(kw), x =>
                x.Account.Contains(kw!)
                || x.TenantCode.Contains(kw!)
                || (x.FailReason != null && x.FailReason.Contains(kw!))
                || (x.Ip != null && x.Ip.Contains(kw!)))
            .WhereIF(!string.IsNullOrEmpty(account), x => x.Account.Contains(account!))
            .WhereIF(query.Success.HasValue, x => x.Success == query.Success!.Value)
            .WhereIF(start.HasValue, x => x.CreatedAt >= start!.Value)
            .WhereIF(end.HasValue, x => x.CreatedAt <= end!.Value);
    }

    private ISugarQueryable<SysOpLog> BuildOpQuery(OpLogQuery query)
    {
        var kw = query.Keyword?.Trim();
        var module = query.Module?.Trim();
        var action = query.Action?.Trim();
        var operatorAccount = query.OperatorAccount?.Trim();
        var traceId = query.TraceId?.Trim();
        var start = NormalizeUtc(query.StartTime);
        var end = NormalizeUtc(query.EndTime);

        return db.Queryable<SysOpLog>()
            .WhereIF(!string.IsNullOrEmpty(kw), x =>
                x.Module.Contains(kw!)
                || x.Action.Contains(kw!)
                || x.Url.Contains(kw!)
                || (x.OperatorAccount != null && x.OperatorAccount.Contains(kw!))
                || (x.RequestParams != null && x.RequestParams.Contains(kw!))
                || (x.TraceId != null && x.TraceId.Contains(kw!)))
            .WhereIF(!string.IsNullOrEmpty(module), x => x.Module.Contains(module!))
            .WhereIF(!string.IsNullOrEmpty(action), x => x.Action.Contains(action!))
            .WhereIF(!string.IsNullOrEmpty(operatorAccount), x => x.OperatorAccount != null && x.OperatorAccount.Contains(operatorAccount!))
            .WhereIF(query.ResultCode.HasValue, x => x.ResultCode == query.ResultCode!.Value)
            .WhereIF(!string.IsNullOrEmpty(traceId), x => x.TraceId != null && x.TraceId.Contains(traceId!))
            .WhereIF(start.HasValue, x => x.CreatedAt >= start!.Value)
            .WhereIF(end.HasValue, x => x.CreatedAt <= end!.Value);
    }

    private ISugarQueryable<SysExLog> BuildExQuery(ExLogQuery query)
    {
        var kw = query.Keyword?.Trim();
        var exceptionType = query.ExceptionType?.Trim();
        var traceId = query.TraceId?.Trim();
        var start = NormalizeUtc(query.StartTime);
        var end = NormalizeUtc(query.EndTime);

        return db.Queryable<SysExLog>()
            .WhereIF(!string.IsNullOrEmpty(kw), x =>
                x.ExceptionType.Contains(kw!)
                || x.Message.Contains(kw!)
                || x.Url.Contains(kw!)
                || (x.TraceId != null && x.TraceId.Contains(kw!)))
            .WhereIF(!string.IsNullOrEmpty(exceptionType), x => x.ExceptionType.Contains(exceptionType!))
            .WhereIF(!string.IsNullOrEmpty(traceId), x => x.TraceId != null && x.TraceId.Contains(traceId!))
            .WhereIF(start.HasValue, x => x.CreatedAt >= start!.Value)
            .WhereIF(end.HasValue, x => x.CreatedAt <= end!.Value);
    }

    private ISugarQueryable<SysDiffLog> BuildDiffQuery(DiffLogQuery query)
    {
        var kw = query.Keyword?.Trim();
        var tableName = query.TableName?.Trim();
        var primaryKey = query.PrimaryKey?.Trim();
        var diffType = query.DiffType?.Trim();
        var traceId = query.TraceId?.Trim();
        var start = NormalizeUtc(query.StartTime);
        var end = NormalizeUtc(query.EndTime);

        return db.Queryable<SysDiffLog>()
            .WhereIF(!string.IsNullOrEmpty(kw), x =>
                x.TableName.Contains(kw!)
                || (x.PrimaryKey != null && x.PrimaryKey.Contains(kw!))
                || (x.BeforeJson != null && x.BeforeJson.Contains(kw!))
                || (x.AfterJson != null && x.AfterJson.Contains(kw!))
                || (x.OperatorAccount != null && x.OperatorAccount.Contains(kw!))
                || (x.TraceId != null && x.TraceId.Contains(kw!)))
            .WhereIF(!string.IsNullOrEmpty(tableName), x => x.TableName.Contains(tableName!))
            .WhereIF(!string.IsNullOrEmpty(primaryKey), x => x.PrimaryKey == primaryKey)
            .WhereIF(!string.IsNullOrEmpty(diffType), x => x.DiffType == diffType)
            .WhereIF(!string.IsNullOrEmpty(traceId), x => x.TraceId != null && x.TraceId.Contains(traceId!))
            .WhereIF(start.HasValue, x => x.CreatedAt >= start!.Value)
            .WhereIF(end.HasValue, x => x.CreatedAt <= end!.Value);
    }

    private static async Task<PagedResult<TDto>> GetPagedAsync<TEntity, TDto>(
        ISugarQueryable<TEntity> query,
        PageQuery pageQuery,
        Func<TEntity, TDto> mapper,
        CancellationToken ct)
        where TEntity : EntityBase, new()
    {
        RefAsync<int> total = 0;
        var rows = await query
            .OrderByDescending(x => x.CreatedAt)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(pageQuery.Page, pageQuery.PageSize, total, ct);

        return new PagedResult<TDto>
        {
            Items = rows.Select(mapper).ToArray(),
            Total = total.Value,
            Page = pageQuery.Page,
            PageSize = pageQuery.PageSize
        };
    }

    private async Task<TDto> GetByIdAsync<TEntity, TDto>(
        long id,
        string notFoundMessage,
        Func<TEntity, TDto> mapper,
        CancellationToken ct)
        where TEntity : EntityBase, new()
    {
        var entity = await db.Queryable<TEntity>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException(notFoundMessage, StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return mapper(entity);
    }

    private static DateTime? NormalizeUtc(DateTime? dt)
    {
        if (!dt.HasValue)
            return null;

        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => dt.Value,
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc)
        };
    }

    private static byte[] BuildCsvBytes<T>(
        IReadOnlyList<string> headers,
        IEnumerable<T> rows,
        Func<T, IEnumerable<string?>> rowSelector)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', headers.Select(EscapeCsvField)));

        foreach (var row in rows)
        {
            sb.AppendLine(string.Join(',', rowSelector(row).Select(EscapeCsvField)));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    private static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.Contains(',', StringComparison.Ordinal)
                          || value.Contains('"', StringComparison.Ordinal)
                          || value.Contains('\r', StringComparison.Ordinal)
                          || value.Contains('\n', StringComparison.Ordinal);

        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    private static string FormatLocalCsvTimestamp(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return new DateTimeOffset(utc).ToOffset(BeijingOffset).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    }

    private static LoginLogDto MapLoginDto(SysLoginLog x)
        => new(x.Id, x.TenantId, x.TenantCode, x.Account, x.Client, x.Success, x.FailReason, x.Ip, x.UserAgent, x.CreatedAt);

    private static OpLogDto MapOpDto(SysOpLog x)
        => new(x.Id, x.TenantId, x.Module, x.Action, x.Method, x.Url, x.RequestParams, x.ResultCode, x.ElapsedMs, x.OperatorId, x.OperatorAccount, x.Ip, x.UserAgent, x.CreatedAt, x.TraceId);

    private static ExLogDto MapExDto(SysExLog x)
        => new(x.Id, x.TenantId, x.ExceptionType, x.Message, x.StackTrace, x.Method, x.Url, x.RequestParams, x.TraceId, x.UserId, x.Ip, x.CreatedAt);

    private static DiffLogDto MapDiffDto(SysDiffLog x)
        => new(x.Id, x.TenantId, x.TableName, x.PrimaryKey, x.DiffType, x.BeforeJson, x.AfterJson, x.OperatorId, x.OperatorAccount, x.CreatedAt, x.TraceId);
}
