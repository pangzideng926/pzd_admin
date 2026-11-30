using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Datasources;

/// <summary>
/// SQL 数据源只读安全执行器接口。
/// </summary>
public interface ISqlDatasourceExecutor
{
    /// <summary>
    /// 在只读事务与超时保护下执行 SQL 数据源分页查询。
    /// </summary>
    Task<SqlDatasourceTestResult> ExecuteAsync(
        LcDatasource datasource,
        IReadOnlyDictionary<string, object?> customParams,
        string? keyword,
        int page,
        int pageSize,
        IReadOnlyCollection<string>? valueFilters = null,
        CancellationToken ct = default);
}

/// <summary>
/// SQL 数据源只读安全执行器实现：
/// 1. 优先使用 <see cref="DatabaseOptions.ReadOnlyConnectionString"/>，否则打开独立连接；
/// 2. 开启事务并在 SQLite 上设置 <c>PRAGMA query_only = ON</c>，finally 中必然回滚并恢复；
/// 3. 双重超时控制（<c>CommandTimeout</c> + <c>CancellationTokenSource</c> 触发 <c>Cancel()</c>）；
/// 4. 异常或超时自动异步记录 <see cref="ExLogEntry"/> 并抛出中文 <see cref="BizException"/>。
/// </summary>
public sealed class SqlDatasourceExecutor(
    IOptions<DatabaseOptions> dbOptions,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IBackgroundLogQueue logQueue) : ISqlDatasourceExecutor
{
    public async Task<SqlDatasourceTestResult> ExecuteAsync(
        LcDatasource datasource,
        IReadOnlyDictionary<string, object?> customParams,
        string? keyword,
        int page,
        int pageSize,
        IReadOnlyCollection<string>? valueFilters = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(datasource);

        var declaredParams = ParseDeclaredParams(datasource.ParamsJson);
        SqlDatasourceValidator.ValidateSql(datasource.SqlText, declaredParams);

        if (!SqlDatasourceValidator.IsValidIdentifier(datasource.ValueField)
            || !SqlDatasourceValidator.IsValidIdentifier(datasource.LabelField))
        {
            throw new BizException("数据源的 valueField 或 labelField 配置无效");
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var userId = currentUser.UserId ?? 0;
        var orgId = currentUser.OrgId ?? 0;

        var effectiveMaxRows = Math.Clamp(datasource.MaxRows, 1, 200);
        var limit = Math.Min(Math.Clamp(pageSize, 1, 200), effectiveMaxRows);
        var offset = (Math.Max(page, 1) - 1) * limit;

        // 组装服务端强制注入的系统参数与全部已声明的自定义参数
        var paramDict = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tenant_id"] = tenantId,
            ["user_id"] = userId,
            ["org_id"] = orgId,
            ["keyword"] = keyword?.Trim() ?? string.Empty
        };

        foreach (var declared in declaredParams)
        {
            paramDict[declared] = customParams.TryGetValue(declared, out var v) ? v : null;
        }

        if (valueFilters is { Count: 0 })
        {
            return new SqlDatasourceTestResult { Items = [], Total = 0, Columns = [] };
        }

        var timeoutSec = Math.Max(1, dbOptions.Value.SqlDatasourceTimeoutSeconds);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        var options = dbOptions.Value;
        var connStr = string.IsNullOrWhiteSpace(options.ReadOnlyConnectionString)
            ? options.ConnectionString
            : options.ReadOnlyConnectionString;
        var dbType = options.DbType.Trim().ToLowerInvariant();

        try
        {
            if (dbType == "sqlite")
            {
                return await ExecuteSqliteAsync(
                    connStr,
                    datasource,
                    paramDict,
                    limit,
                    offset,
                    valueFilters,
                    timeoutSec,
                    timeoutCts.Token);
            }

            return await ExecuteGenericSqlSugarAsync(
                options.DbType,
                connStr,
                datasource,
                paramDict,
                limit,
                offset,
                valueFilters,
                timeoutSec,
                timeoutCts.Token);
        }
        catch (BizException)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            EnqueueExLog(datasource.Code, tenantId, userId, ex, "SQL 数据源执行超时");
            throw new BizException("SQL 数据源执行超时，请优化查询语句");
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 9 && timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // SQLite 被 sqlite3_interrupt 中断时返回 SQLITE_INTERRUPT (9)
            EnqueueExLog(datasource.Code, tenantId, userId, ex, "SQL 数据源执行超时");
            throw new BizException("SQL 数据源执行超时，请优化查询语句");
        }
        catch (Exception ex)
        {
            EnqueueExLog(datasource.Code, tenantId, userId, ex, ex.Message);
            throw new BizException($"SQL 数据源执行失败: {ex.Message}");
        }
    }

    private async Task<SqlDatasourceTestResult> ExecuteSqliteAsync(
        string connStr,
        LcDatasource datasource,
        Dictionary<string, object?> paramDict,
        int limit,
        int offset,
        IReadOnlyCollection<string>? valueFilters,
        int timeoutSec,
        CancellationToken timeoutToken)
    {
        var sqliteConnStr = new SqliteConnectionStringBuilder(connStr)
        {
            Pooling = false
        }.ConnectionString;

        await using var conn = new SqliteConnection(sqliteConnStr);
        await conn.OpenAsync(timeoutToken);

        // 开启连接级只读模式（纵深防御），并使用 DEFERRED 事务避免触发写锁
        await using (var pragmaOn = conn.CreateCommand())
        {
            pragmaOn.CommandText = "PRAGMA query_only = ON;";
            pragmaOn.CommandTimeout = timeoutSec;
            await pragmaOn.ExecuteNonQueryAsync(timeoutToken);
        }

        await using var tx = conn.BeginTransaction(deferred: true);
        SqliteCommand? activeCmd = null;
        using var cancelReg = timeoutToken.Register(() =>
        {
            try
            {
                Volatile.Read(ref activeCmd)?.Cancel();
            }
            catch
            {
                // 忽略取消过程中可能出现的并发释放异常
            }
        });

        try
        {
            var baseSql = datasource.SqlText.Trim();
            var valueFilterClause = BuildValueFilterClause(datasource.ValueField, valueFilters, paramDict);

            var countSql = string.IsNullOrEmpty(valueFilterClause)
                ? $"SELECT COUNT(1) FROM ({baseSql}) AS _lc_ds_cnt"
                : $"SELECT COUNT(1) FROM ({baseSql}) AS _lc_ds_cnt WHERE {valueFilterClause}";

            var total = await Task.Run(() =>
            {
                timeoutToken.ThrowIfCancellationRequested();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = countSql;
                cmd.CommandTimeout = timeoutSec;
                BindSqliteParameters(cmd, paramDict);
                Volatile.Write(ref activeCmd, cmd);
                try
                {
                    var scalar = cmd.ExecuteScalar();
                    return scalar is null or DBNull ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
                }
                finally
                {
                    Volatile.Write(ref activeCmd, null);
                }
            }, timeoutToken);

            var pageSql = BuildWrappedPagedSql(
                baseSql,
                valueFilterClause,
                "sqlite",
                limit,
                offset,
                paramDict);

            var (rows, columns) = await Task.Run(() =>
            {
                timeoutToken.ThrowIfCancellationRequested();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = pageSql;
                cmd.CommandTimeout = timeoutSec;
                BindSqliteParameters(cmd, paramDict);
                Volatile.Write(ref activeCmd, cmd);
                try
                {
                    using var reader = cmd.ExecuteReader();
                    return ReadDataReader(reader);
                }
                finally
                {
                    Volatile.Write(ref activeCmd, null);
                }
            }, timeoutToken);

            var items = MapRowsToOptions(rows, columns, datasource.ValueField, datasource.LabelField);
            return new SqlDatasourceTestResult
            {
                Items = items,
                Total = total,
                Columns = columns
            };
        }
        finally
        {
            try
            {
                await tx.RollbackAsync(CancellationToken.None);
            }
            catch
            {
                // 事务可能因中断已回滚
            }

            try
            {
                await using var pragmaOff = conn.CreateCommand();
                pragmaOff.CommandText = "PRAGMA query_only = OFF;";
                await pragmaOff.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 避免掩盖原始异常
            }
        }
    }

    private async Task<SqlDatasourceTestResult> ExecuteGenericSqlSugarAsync(
        string dbTypeName,
        string connStr,
        LcDatasource datasource,
        Dictionary<string, object?> paramDict,
        int limit,
        int offset,
        IReadOnlyCollection<string>? valueFilters,
        int timeoutSec,
        CancellationToken timeoutToken)
    {
        var dbType = dbTypeName.Trim().ToLowerInvariant() switch
        {
            "sqlserver" or "mssql" => SqlSugar.DbType.SqlServer,
            "mysql" => SqlSugar.DbType.MySql,
            "postgresql" or "postgres" or "pgsql" => SqlSugar.DbType.PostgreSQL,
            _ => SqlSugar.DbType.Sqlite
        };

        using var client = new SqlSugarClient(new ConnectionConfig
        {
            DbType = dbType,
            ConnectionString = connStr,
            IsAutoCloseConnection = false
        });
        client.Ado.CommandTimeOut = timeoutSec;

        await client.Ado.BeginTranAsync();
        try
        {
            var baseSql = datasource.SqlText.Trim();
            var valueFilterClause = BuildValueFilterClause(datasource.ValueField, valueFilters, paramDict);

            var countSql = string.IsNullOrEmpty(valueFilterClause)
                ? $"SELECT COUNT(1) FROM ({baseSql}) AS _lc_ds_cnt"
                : $"SELECT COUNT(1) FROM ({baseSql}) AS _lc_ds_cnt WHERE {valueFilterClause}";

            var countPars = paramDict.Select(kvp => new SugarParameter($"@{kvp.Key}", kvp.Value ?? DBNull.Value)).ToArray();
            var total = await client.Ado.GetIntAsync(countSql, countPars).WaitAsync(timeoutToken);

            var pageSql = BuildWrappedPagedSql(
                baseSql,
                valueFilterClause,
                dbTypeName.Trim().ToLowerInvariant(),
                limit,
                offset,
                paramDict);

            var pagePars = paramDict.Select(kvp => new SugarParameter($"@{kvp.Key}", kvp.Value ?? DBNull.Value)).ToArray();
            var dt = await client.Ado.GetDataTableAsync(pageSql, pagePars).WaitAsync(timeoutToken);

            var columns = dt.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList();
            var rows = new List<Dictionary<string, object?>>(dt.Rows.Count);
            foreach (DataRow row in dt.Rows)
            {
                var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var col in columns)
                {
                    var val = row[col];
                    dict[col] = val is DBNull ? null : val;
                }
                rows.Add(dict);
            }

            var items = MapRowsToOptions(rows, columns, datasource.ValueField, datasource.LabelField);
            return new SqlDatasourceTestResult
            {
                Items = items,
                Total = total,
                Columns = columns
            };
        }
        finally
        {
            try
            {
                await client.Ado.RollbackTranAsync();
            }
            catch
            {
                // 忽略回滚清理异常
            }
        }
    }

    private static string BuildValueFilterClause(
        string valueField,
        IReadOnlyCollection<string>? valueFilters,
        Dictionary<string, object?> paramDict)
    {
        if (valueFilters is not { Count: > 0 })
            return string.Empty;

        var pNames = new List<string>(valueFilters.Count);
        var idx = 0;
        foreach (var v in valueFilters)
        {
            var pKey = $"__ds_val_{idx++}";
            pNames.Add($"@{pKey}");
            paramDict[pKey] = v;
        }

        return $"CAST({QuoteIdent(valueField)} AS TEXT) IN ({string.Join(", ", pNames)})";
    }

    private static string BuildWrappedPagedSql(
        string baseSql,
        string valueFilterClause,
        string dbType,
        int limit,
        int offset,
        Dictionary<string, object?> paramDict)
    {
        paramDict["__ds_limit"] = limit;
        paramDict["__ds_offset"] = offset;

        var wherePart = string.IsNullOrEmpty(valueFilterClause) ? string.Empty : $" WHERE {valueFilterClause}";
        if (dbType is "sqlserver" or "mssql")
        {
            return $"SELECT * FROM ({baseSql}) AS _lc_ds_sub{wherePart} ORDER BY (SELECT NULL) OFFSET @__ds_offset ROWS FETCH NEXT @__ds_limit ROWS ONLY";
        }

        return $"SELECT * FROM ({baseSql}) AS _lc_ds_sub{wherePart} LIMIT @__ds_limit OFFSET @__ds_offset";
    }

    private static void BindSqliteParameters(SqliteCommand cmd, IReadOnlyDictionary<string, object?> paramDict)
    {
        foreach (var (key, val) in paramDict)
        {
            cmd.Parameters.AddWithValue($"@{key}", val ?? DBNull.Value);
        }
    }

    private static (List<Dictionary<string, object?>> Rows, List<string> Columns) ReadDataReader(DbDataReader reader)
    {
        var columns = new List<string>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(reader.GetName(i));
        }

        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                dict[columns[i]] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }
            rows.Add(dict);
        }

        return (rows, columns);
    }

    private static List<RuntimeOptionItem> MapRowsToOptions(
        List<Dictionary<string, object?>> rows,
        List<string> columns,
        string valueField,
        string labelField)
    {
        if (columns.Count > 0)
        {
            var colSet = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
            if (!colSet.Contains(valueField))
                throw new BizException($"查询结果中缺少值字段 '{valueField}'");

            if (!colSet.Contains(labelField))
                throw new BizException($"查询结果中缺少显示字段 '{labelField}'");
        }

        var items = new List<RuntimeOptionItem>(rows.Count);
        foreach (var row in rows)
        {
            row.TryGetValue(valueField, out var rawValue);
            row.TryGetValue(labelField, out var rawLabel);

            var normalizedRaw = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (k, v) in row)
            {
                normalizedRaw[k] = NormalizeOutputScalar(v);
            }

            items.Add(new RuntimeOptionItem
            {
                Value = NormalizeOutputScalar(rawValue),
                Label = Convert.ToString(rawLabel, CultureInfo.InvariantCulture) ?? string.Empty,
                Raw = normalizedRaw
            });
        }

        return items;
    }

    private static object? NormalizeOutputScalar(object? value) => value switch
    {
        null or DBNull => null,
        long l => l.ToString(CultureInfo.InvariantCulture),
        DateTime dt => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
        _ => value
    };

    private void EnqueueExLog(string dsCode, long tenantId, long userId, Exception ex, string message)
    {
        logQueue.Enqueue(new ExLogEntry
        {
            TenantId = tenantId,
            ExceptionType = ex.GetType().FullName ?? ex.GetType().Name,
            Message = message,
            StackTrace = ex.StackTrace,
            Method = "SQL_DATASOURCE",
            Url = $"/api/v1/lc/datasources/{dsCode}",
            UserId = userId > 0 ? userId : null
        });
    }

    internal static IReadOnlyList<string> ParseDeclaredParams(string? paramsJson)
    {
        if (string.IsNullOrWhiteSpace(paramsJson))
            return [];

        try
        {
            return JsonSerializer.Deserialize<List<string>>(paramsJson, AdminJsonOptions.Default) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static object? ExtractScalarParamValue(string paramName, JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDecimal(),
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        _ => throw new BizException($"参数 '{paramName}' 的值必须是标量类型")
    };

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
