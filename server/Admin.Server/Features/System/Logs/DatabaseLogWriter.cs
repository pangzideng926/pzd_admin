using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Server.Features.System.Logs.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Logs;

public sealed class DatabaseLogWriter(ISqlSugarClient db) : IBackgroundLogWriter
{
    public async Task WriteBatchAsync(IReadOnlyList<LogEntryBase> entries, CancellationToken cancellationToken = default)
    {
        if (entries.Count == 0)
            return;

        var loginLogs = new List<SysLoginLog>();
        var opLogs = new List<SysOpLog>();
        var exLogs = new List<SysExLog>();
        var diffLogs = new List<SysDiffLog>();

        foreach (var entry in entries)
        {
            switch (entry)
            {
                case LoginLogEntry login:
                    loginLogs.Add(new SysLoginLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = login.TenantId ?? 0,
                        TenantCode = login.TenantCode,
                        Account = login.Account,
                        Client = login.Client,
                        Success = login.Success,
                        FailReason = login.FailReason,
                        Ip = login.Ip,
                        UserAgent = login.UserAgent,
                        CreatedAt = login.CreatedAt,
                        UpdatedAt = login.CreatedAt
                    });
                    break;

                case OpLogEntry op:
                    opLogs.Add(new SysOpLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = op.TenantId ?? 0,
                        Module = op.Module,
                        Action = op.Action,
                        Method = op.Method,
                        Url = op.Url,
                        RequestParams = op.RequestParams,
                        ResultCode = op.ResultCode,
                        ElapsedMs = op.ElapsedMs,
                        OperatorId = op.OperatorId,
                        OperatorAccount = op.OperatorAccount,
                        Ip = op.Ip,
                        UserAgent = op.UserAgent,
                        TraceId = op.TraceId,
                        CreatedBy = op.OperatorId ?? 0,
                        UpdatedBy = op.OperatorId ?? 0,
                        CreatedAt = op.CreatedAt,
                        UpdatedAt = op.CreatedAt
                    });
                    break;

                case ExLogEntry ex:
                    exLogs.Add(new SysExLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = ex.TenantId ?? 0,
                        ExceptionType = ex.ExceptionType,
                        Message = ex.Message,
                        StackTrace = ex.StackTrace,
                        Method = ex.Method,
                        Url = ex.Url,
                        RequestParams = ex.RequestParams,
                        TraceId = ex.TraceId,
                        UserId = ex.UserId,
                        Ip = ex.Ip,
                        CreatedBy = ex.UserId ?? 0,
                        UpdatedBy = ex.UserId ?? 0,
                        CreatedAt = ex.CreatedAt,
                        UpdatedAt = ex.CreatedAt
                    });
                    break;

                case DiffLogEntry diff:
                    diffLogs.Add(new SysDiffLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = diff.TenantId ?? 0,
                        TableName = diff.TableName,
                        PrimaryKey = diff.PrimaryKey,
                        DiffType = diff.DiffType,
                        BeforeJson = diff.BeforeJson,
                        AfterJson = diff.AfterJson,
                        OperatorId = diff.OperatorId,
                        OperatorAccount = diff.OperatorAccount,
                        TraceId = diff.TraceId,
                        CreatedBy = diff.OperatorId ?? 0,
                        UpdatedBy = diff.OperatorId ?? 0,
                        CreatedAt = diff.CreatedAt,
                        UpdatedAt = diff.CreatedAt
                    });
                    break;
            }
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            if (loginLogs.Count > 0)
                await db.Insertable(loginLogs).ExecuteCommandAsync(cancellationToken);

            if (opLogs.Count > 0)
                await db.Insertable(opLogs).ExecuteCommandAsync(cancellationToken);

            if (exLogs.Count > 0)
                await db.Insertable(exLogs).ExecuteCommandAsync(cancellationToken);

            if (diffLogs.Count > 0)
                await db.Insertable(diffLogs).ExecuteCommandAsync(cancellationToken);
        }
    }
}
