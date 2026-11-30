using System.Data;
using System.Data.Common;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace Admin.Framework.Persistence;

/// <summary>
/// 数据库事务与并发锁管理器契约。
/// SQLite 下使用 <c>BEGIN IMMEDIATE</c> 串行化写入；其他数据库使用事务配合升序行锁防止死锁。
/// </summary>
public interface IDbLockManager
{
    /// <summary>
    /// 在写事务锁保护下执行异步操作（SQLite 若尚未开启事务则使用 <c>BEGIN IMMEDIATE</c>）。
    /// </summary>
    Task ExecuteImmediateAsync(ISqlSugarClient db, Func<Task> action, CancellationToken ct = default);

    /// <summary>
    /// 在写事务锁保护下执行带返回值的异步操作（SQLite 若尚未开启事务则使用 <c>BEGIN IMMEDIATE</c>）。
    /// </summary>
    Task<T> ExecuteImmediateAsync<T>(ISqlSugarClient db, Func<Task<T>> action, CancellationToken ct = default);

    /// <summary>
    /// 在当前事务中按升序锁定指定表的目标主键行（SQLite 下由 <c>BEGIN IMMEDIATE</c> 保证串行，直接返回）。
    /// </summary>
    Task LockRowsAsync(ISqlSugarClient db, string tableName, IEnumerable<string> ids, CancellationToken ct = default);

    /// <summary>
    /// 在当前事务中按升序锁定指定表的目标数字主键行（SQLite 下由 <c>BEGIN IMMEDIATE</c> 保证串行，直接返回）。
    /// </summary>
    Task LockRowsAsync(ISqlSugarClient db, string tableName, IEnumerable<long> ids, CancellationToken ct = default);
}

/// <summary>
/// 默认数据库事务与行锁管理器实现。
/// </summary>
public sealed partial class DbLockManager : IDbLockManager
{
    private const int MaxSqliteBusyRetries = 15;
    private const int SqliteBusyTimeoutMs = 15000;

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.Compiled)]
    private static partial Regex SafeIdentifierRegex();

    /// <summary>
    /// 对锁键集合按 <c>ObjectType</c> 再按 <c>Id</c> 执行 Ordinal 升序排序并去重，确保多资源加锁顺序一致。
    /// </summary>
    public static IReadOnlyList<(string ObjectType, string Id)> OrderLockKeys(
        IEnumerable<(string ObjectType, string Id)> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);

        return keys
            .Where(k => !string.IsNullOrWhiteSpace(k.ObjectType) && !string.IsNullOrWhiteSpace(k.Id))
            .Select(k => (ObjectType: k.ObjectType.Trim(), Id: k.Id.Trim()))
            .Distinct()
            .OrderBy(k => k.ObjectType, StringComparer.Ordinal)
            .ThenBy(k => k.Id, StringComparer.Ordinal)
            .ToList();
    }

    public Task ExecuteImmediateAsync(ISqlSugarClient db, Func<Task> action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(action);

        return ExecuteImmediateAsync<object?>(
            db,
            async () =>
            {
                await action();
                return null;
            },
            ct);
    }

    public async Task<T> ExecuteImmediateAsync<T>(
        ISqlSugarClient db,
        Func<Task<T>> action,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(action);
        ct.ThrowIfCancellationRequested();

        // 若调用方已开启外层事务，直接复用当前事务上下文
        if (db.Ado.Transaction is not null)
        {
            return await action();
        }

        if (db.CurrentConnectionConfig.DbType == SqlSugar.DbType.Sqlite)
        {
            return await ExecuteSqliteImmediateAsync(db, action, ct);
        }

        T resultValue = default!;
        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            resultValue = await action();
        });

        if (!tranResult.IsSuccess)
        {
            if (tranResult.ErrorException is not null)
            {
                ExceptionDispatchInfo.Capture(tranResult.ErrorException).Throw();
            }

            throw new InvalidOperationException(tranResult.ErrorMessage ?? "数据库事务执行失败");
        }

        return resultValue;
    }

    public async Task LockRowsAsync(
        ISqlSugarClient db,
        string tableName,
        IEnumerable<string> ids,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        ValidateIdentifier(tableName);

        var orderedIds = ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        if (orderedIds.Count == 0 || db.CurrentConnectionConfig.DbType == SqlSugar.DbType.Sqlite)
        {
            return;
        }

        await ExecuteRowLockQueryAsync(db, tableName.Trim(), orderedIds, ct);
    }

    public async Task LockRowsAsync(
        ISqlSugarClient db,
        string tableName,
        IEnumerable<long> ids,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        ValidateIdentifier(tableName);

        var orderedIds = ids
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        if (orderedIds.Count == 0 || db.CurrentConnectionConfig.DbType == SqlSugar.DbType.Sqlite)
        {
            return;
        }

        await ExecuteRowLockQueryAsync(db, tableName.Trim(), orderedIds, ct);
    }

    private static async Task<T> ExecuteSqliteImmediateAsync<T>(
        ISqlSugarClient db,
        Func<Task<T>> action,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using (db.Ado.OpenAlways())
                {
                    var conn = db.Ado.Connection;
                    if (conn.State != ConnectionState.Open)
                    {
                        if (conn is DbConnection dbConn)
                        {
                            await dbConn.OpenAsync(ct);
                        }
                        else
                        {
                            conn.Open();
                        }
                    }

                    await ApplySqliteBusyTimeoutAsync(conn, ct);

                    if (conn is SqliteConnection sqliteConn)
                    {
                        // deferred: false 在 Microsoft.Data.Sqlite 中直接发出 BEGIN IMMEDIATE
                        await using var tx = sqliteConn.BeginTransaction(deferred: false);
                        db.Ado.Transaction = tx;
                        try
                        {
                            var res = await action();
                            await tx.CommitAsync(ct);
                            return res;
                        }
                        catch
                        {
                            try
                            {
                                await tx.RollbackAsync(CancellationToken.None);
                            }
                            catch
                            {
                                // 忽略回滚次生异常，保留原始业务异常
                            }

                            throw;
                        }
                        finally
                        {
                            db.Ado.Transaction = null;
                        }
                    }

                    return await ExecuteRawImmediateFallbackAsync(db, conn, action, ct);
                }
            }
            catch (SqliteException ex) when (IsSqliteBusy(ex) && attempt < MaxSqliteBusyRetries)
            {
                var delayMs = Random.Shared.Next(15, 60) * Math.Min(attempt + 1, 5);
                await Task.Delay(delayMs, ct);
            }
        }
    }

    private static async Task<T> ExecuteRawImmediateFallbackAsync<T>(
        ISqlSugarClient db,
        IDbConnection conn,
        Func<Task<T>> action,
        CancellationToken ct)
    {
        await ExecuteNonQueryAsync(conn, "BEGIN IMMEDIATE;", ct);
        try
        {
            var res = await action();
            await ExecuteNonQueryAsync(conn, "COMMIT;", ct);
            return res;
        }
        catch
        {
            try
            {
                await ExecuteNonQueryAsync(conn, "ROLLBACK;", CancellationToken.None);
            }
            catch
            {
                // 忽略回滚次生异常
            }

            throw;
        }
        finally
        {
            if (db.Ado.Transaction is not null)
            {
                db.Ado.Transaction = null;
            }
        }
    }

    private static Task ApplySqliteBusyTimeoutAsync(IDbConnection conn, CancellationToken ct)
        => ExecuteNonQueryAsync(conn, $"PRAGMA busy_timeout = {SqliteBusyTimeoutMs};", ct);

    private static async Task ExecuteNonQueryAsync(IDbConnection conn, string sql, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (cmd is DbCommand dbCmd)
        {
            await dbCmd.ExecuteNonQueryAsync(ct);
        }
        else
        {
            cmd.ExecuteNonQuery();
        }
    }

    private static bool IsSqliteBusy(SqliteException ex)
        => ex.SqliteErrorCode is 5 or 6;

    private static async Task ExecuteRowLockQueryAsync<TId>(
        ISqlSugarClient db,
        string tableName,
        IReadOnlyList<TId> orderedIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var parameters = new List<SugarParameter>(orderedIds.Count);
        var placeholders = new StringBuilder();
        for (var i = 0; i < orderedIds.Count; i++)
        {
            if (i > 0)
            {
                placeholders.Append(", ");
            }

            var paramName = $"@lock_id_{i}";
            placeholders.Append(paramName);
            parameters.Add(new SugarParameter(paramName, orderedIds[i]));
        }

        var dbType = db.CurrentConnectionConfig.DbType;
        var sql = dbType switch
        {
            SqlSugar.DbType.SqlServer =>
                $"SELECT [id] FROM [{tableName}] WITH (UPDLOCK, ROWLOCK) WHERE [id] IN ({placeholders}) ORDER BY [id] ASC",
            SqlSugar.DbType.MySql =>
                $"SELECT `id` FROM `{tableName}` WHERE `id` IN ({placeholders}) ORDER BY `id` ASC FOR UPDATE",
            _ =>
                $"SELECT \"id\" FROM \"{tableName}\" WHERE \"id\" IN ({placeholders}) ORDER BY \"id\" ASC FOR UPDATE"
        };

        await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
    }

    private static void ValidateIdentifier(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName) || !SafeIdentifierRegex().IsMatch(tableName.Trim()))
        {
            throw new ArgumentException($"非法的数据库表名: '{tableName}'", nameof(tableName));
        }
    }
}
