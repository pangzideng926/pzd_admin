using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.SerialRules.Entities;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace Admin.Server.Features.System.SerialRules;

/// <summary>
/// 统一编号生成器接口，负责按规则与周期原子递增生成编号，支持事务回滚不占号、查重顺延与溢出拦截。
/// </summary>
public interface ISerialNumberGenerator
{
    Task<string> NextAsync(
        long tenantId,
        string ruleCode,
        Func<string, CancellationToken, Task<bool>>? existsCheckAsync = null,
        string? fallbackPattern = null,
        CancellationToken ct = default);
}

/// <summary>
/// 基于 <c>sys_serial_rule</c> 与 <c>sys_serial_counter</c> 的并发安全编号生成器实现。
/// </summary>
public sealed class SerialNumberGenerator(
    ISqlSugarClient db,
    TimeProvider? timeProvider = null) : ISerialNumberGenerator
{
    private const int MaxCollisionRetries = 5;
    private const int MaxSqliteBusyRetries = 15;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<string> NextAsync(
        long tenantId,
        string ruleCode,
        Func<string, CancellationToken, Task<bool>>? existsCheckAsync = null,
        string? fallbackPattern = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ruleCode))
        {
            throw new BizException("编号规则编码不能为空");
        }

        var normalizedCode = ruleCode.Trim();
        var hasOuterTran = db.Ado.Transaction is not null;

        if (hasOuterTran)
        {
            return await ExecuteInCurrentScopeAsync(tenantId, normalizedCode, existsCheckAsync, fallbackPattern, ct);
        }

        return await ExecuteWithOwnTransactionAsync(tenantId, normalizedCode, existsCheckAsync, fallbackPattern, ct);
    }

    private async Task<string> ExecuteWithOwnTransactionAsync(
        long tenantId,
        string ruleCode,
        Func<string, CancellationToken, Task<bool>>? existsCheckAsync,
        string? fallbackPattern,
        CancellationToken ct)
    {
        var isSqlite = db.CurrentConnectionConfig.DbType == DbType.Sqlite;

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using (db.Ado.OpenAlways())
                {
                    if (isSqlite)
                    {
                        await ApplySqliteBusyTimeoutAsync(ct);
                    }

                    await db.Ado.BeginTranAsync();
                    try
                    {
                        var result = await ExecuteInCurrentScopeAsync(tenantId, ruleCode, existsCheckAsync, fallbackPattern, ct);
                        await db.Ado.CommitTranAsync();
                        return result;
                    }
                    catch
                    {
                        try
                        {
                            await db.Ado.RollbackTranAsync();
                        }
                        catch
                        {
                            // Ignore rollback error
                        }
                        throw;
                    }
                }
            }
            catch (SqliteException ex) when (isSqlite && IsSqliteBusy(ex) && attempt < MaxSqliteBusyRetries)
            {
                var delayMs = Random.Shared.Next(15, 60) * Math.Min(attempt + 1, 5);
                await Task.Delay(delayMs, ct);
            }
        }
    }

    private async Task ApplySqliteBusyTimeoutAsync(CancellationToken ct)
    {
        using var cmd = db.Ado.Connection.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout = 10000;";
        if (cmd is global::System.Data.Common.DbCommand dbCmd)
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

    private async Task<string> ExecuteInCurrentScopeAsync(
        long tenantId,
        string ruleCode,
        Func<string, CancellationToken, Task<bool>>? existsCheckAsync,
        string? fallbackPattern,
        CancellationToken ct)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var rule = await ResolveOrCreateRuleAsync(tenantId, ruleCode, fallbackPattern, utcNow, ct);
            var periodKey = SerialRuleCodeHelper.ResolvePeriodKey(rule.ResetBy, utcNow);

            for (var retry = 0; retry <= MaxCollisionRetries; retry++)
            {
                var seq = await IncrementCounterAsync(tenantId, rule.Id, periodKey, utcNow, ct);
                var candidate = SerialRuleCodeHelper.FormatSerial(rule.Pattern, rule.Name, utcNow, seq);

                if (existsCheckAsync is null)
                {
                    return candidate;
                }

                var exists = await existsCheckAsync(candidate, ct);
                if (!exists)
                {
                    return candidate;
                }
            }

            throw new BizException(
                $"编号规则「{rule.Name}」连续 {MaxCollisionRetries} 次重号避让失败，请检查编号配置或存量数据",
                422,
                422);
        }
    }

    private async Task<SysSerialRule> ResolveOrCreateRuleAsync(
        long tenantId,
        string ruleCode,
        string? fallbackPattern,
        DateTime utcNow,
        CancellationToken ct)
    {
        var rule = await db.Queryable<SysSerialRule>()
            .Where(r => r.TenantId == tenantId && r.Code == ruleCode && !r.IsDeleted)
            .FirstAsync(ct);

        if (rule is not null)
        {
            return rule;
        }

        if (string.IsNullOrWhiteSpace(fallbackPattern))
        {
            throw new BizException($"编号规则 '{ruleCode}' 不存在", 404, 404);
        }

        var trimmedPattern = fallbackPattern.Trim();
        var resetBy = SerialRuleCodeHelper.InferResetByFromPattern(trimmedPattern);
        var newRule = new SysSerialRule
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Code = ruleCode,
            Name = ruleCode.Length > 100 ? ruleCode[..100] : ruleCode,
            Pattern = trimmedPattern.Length > 128 ? trimmedPattern[..128] : trimmedPattern,
            ResetBy = resetBy,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
            IsDeleted = false
        };

        await db.Insertable(newRule).ExecuteCommandAsync(ct);
        return newRule;
    }

    private async Task<long> IncrementCounterAsync(
        long tenantId,
        long ruleId,
        string periodKey,
        DateTime utcNow,
        CancellationToken ct)
    {
        const string updateSql =
            """
            UPDATE "sys_serial_counter"
            SET "current" = "current" + 1,
                "updated_at" = @updatedAt
            WHERE "tenant_id" = @tenantId
              AND "rule_id" = @ruleId
              AND "period" = @period
              AND "is_deleted" = 0
            """;

        var affected = await db.Ado.ExecuteCommandAsync(updateSql, new[]
        {
            new SugarParameter("@updatedAt", utcNow),
            new SugarParameter("@tenantId", tenantId),
            new SugarParameter("@ruleId", ruleId),
            new SugarParameter("@period", periodKey)
        });

        if (affected > 0)
        {
            const string selectSql =
                """
                SELECT "current"
                FROM "sys_serial_counter"
                WHERE "tenant_id" = @tenantId
                  AND "rule_id" = @ruleId
                  AND "period" = @period
                  AND "is_deleted" = 0
                """;

            return await db.Ado.GetLongAsync(selectSql, new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@ruleId", ruleId),
                new SugarParameter("@period", periodKey)
            });
        }

        var entity = new SysSerialCounter
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            RuleId = ruleId,
            Period = periodKey,
            Current = 1,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
            IsDeleted = false
        };

        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return 1;
    }
}
