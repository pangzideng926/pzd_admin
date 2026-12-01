using System.Globalization;
using System.Text.RegularExpressions;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.SerialRules;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码自动流水号生成器接口。
/// </summary>
public interface ILowCodeSerialGenerator
{
    /// <summary>
    /// 在当前数据库事务内按租户 + 页面 + 字段 + 周期键原子递增生成流水号。
    /// 若外部事务回滚，则流水号计数一并回滚不占号。
    /// 通用单据页面可通过 <paramref name="ruleCodeOverride"/> 改用内核 NumberRule 共享计数器；
    /// 未提供覆盖时仍使用 <c>lc_{page}_{field}</c> 低代码独立命名空间。
    /// </summary>
    Task<string> NextAsync(
        long tenantId,
        string pageCode,
        string fieldCode,
        string? template,
        long operatorId,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task<bool>>? existsCheckAsync = null,
        string? ruleCodeOverride = null,
        string? fallbackPatternOverride = null);
}

/// <summary>
/// 低代码流水号生成器实现。
/// 注册 <see cref="ISerialNumberGenerator"/> 后统一委托给 <c>sys_serial_rule</c> / <c>sys_serial_counter</c>；
/// 仅在未注册统一编号服务时回退到旧版 <c>lc_serial_seq</c> 表。
/// 默认模板为 <c>{PAGE_CODE_UPPER}-{yyyyMMdd}-{seq:4}</c>，支持在 <c>default.value</c> 中自定义模板。
/// </summary>
public sealed partial class LowCodeSerialGenerator(
    ISqlSugarClient db,
    ISerialNumberGenerator? serialNumberGenerator = null,
    TimeProvider? timeProvider = null) : ILowCodeSerialGenerator
{
    public const string DefaultTemplate = "{PAGE_CODE_UPPER}-{yyyyMMdd}-{seq:4}";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    [GeneratedRegex(@"\{seq(?::(\d+))?\}", RegexOptions.Compiled)]
    private static partial Regex SeqTokenRegex();

    public async Task<string> NextAsync(
        long tenantId,
        string pageCode,
        string fieldCode,
        string? template,
        long operatorId,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task<bool>>? existsCheckAsync = null,
        string? ruleCodeOverride = null,
        string? fallbackPatternOverride = null)
    {
        var effectiveTemplate = string.IsNullOrWhiteSpace(template)
            ? DefaultTemplate
            : template.Trim();

        if (serialNumberGenerator is not null)
        {
            var ruleCode = string.IsNullOrWhiteSpace(ruleCodeOverride)
                ? SerialRuleCodeHelper.BuildLowCodeRuleCode(pageCode, fieldCode)
                : ruleCodeOverride.Trim();
            var effectiveFallbackTemplate = string.IsNullOrWhiteSpace(fallbackPatternOverride)
                ? effectiveTemplate
                : fallbackPatternOverride.Trim();
            var fallbackPattern = effectiveFallbackTemplate
                .Replace("{PAGE_CODE_UPPER}", pageCode.ToUpperInvariant(), StringComparison.Ordinal)
                .Replace("{PAGE_CODE}", pageCode, StringComparison.Ordinal);

            var generated = await serialNumberGenerator.NextAsync(
                tenantId,
                ruleCode,
                existsCheckAsync: existsCheckAsync,
                fallbackPattern: fallbackPattern,
                ct: ct);

            return generated
                .Replace("{PAGE_CODE_UPPER}", pageCode.ToUpperInvariant(), StringComparison.Ordinal)
                .Replace("{PAGE_CODE}", pageCode, StringComparison.Ordinal);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var periodKey = ResolvePeriodKey(effectiveTemplate, now);

        var nextSeq = await IncrementSequenceAsync(tenantId, pageCode, fieldCode, periodKey, operatorId, now, ct);
        return FormatSerial(effectiveTemplate, pageCode, now, nextSeq);
    }

    private async Task<long> IncrementSequenceAsync(
        long tenantId,
        string pageCode,
        string fieldCode,
        string periodKey,
        long operatorId,
        DateTime now,
        CancellationToken ct)
    {
        // 先执行原子更新，避免 SQLite 在事务内先 SELECT 后 UPDATE 导致的锁升级冲突
        const string updateSql =
            """
            UPDATE "lc_serial_seq"
            SET "current_value" = "current_value" + 1,
                "updated_at" = @updatedAt,
                "updated_by" = @updatedBy
            WHERE "tenant_id" = @tenantId
              AND "page_code" = @pageCode
              AND "field_code" = @fieldCode
              AND "period_key" = @periodKey
              AND "is_deleted" = 0
            """;

        var parameters = new[]
        {
            new SugarParameter("@updatedAt", now),
            new SugarParameter("@updatedBy", operatorId),
            new SugarParameter("@tenantId", tenantId),
            new SugarParameter("@pageCode", pageCode),
            new SugarParameter("@fieldCode", fieldCode),
            new SugarParameter("@periodKey", periodKey)
        };

        var affected = await db.Ado.ExecuteCommandAsync(updateSql, parameters);
        if (affected > 0)
        {
            const string selectSql =
                """
                SELECT "current_value"
                FROM "lc_serial_seq"
                WHERE "tenant_id" = @tenantId
                  AND "page_code" = @pageCode
                  AND "field_code" = @fieldCode
                  AND "period_key" = @periodKey
                  AND "is_deleted" = 0
                """;

            var current = await db.Ado.GetLongAsync(selectSql, new[]
            {
                new SugarParameter("@tenantId", tenantId),
                new SugarParameter("@pageCode", pageCode),
                new SugarParameter("@fieldCode", fieldCode),
                new SugarParameter("@periodKey", periodKey)
            });

            return current;
        }

        // 当前周期尚无记录，插入起始值 1（受同一事务保护，失败自动回滚）
        var entity = new LcSerialSeq
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageCode = pageCode,
            FieldCode = fieldCode,
            PeriodKey = periodKey,
            CurrentValue = 1,
            CreatedBy = operatorId,
            UpdatedBy = operatorId,
            CreatedAt = now,
            UpdatedAt = now,
            IsDeleted = false
        };

        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return 1;
    }

    internal static string ResolvePeriodKey(string template, DateTime utcNow)
    {
        if (template.Contains("{yyyyMMdd}", StringComparison.Ordinal))
            return utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        if (template.Contains("{yyMMdd}", StringComparison.Ordinal))
            return utcNow.ToString("yyMMdd", CultureInfo.InvariantCulture);

        if (template.Contains("{yyyyMM}", StringComparison.Ordinal))
            return utcNow.ToString("yyyyMM", CultureInfo.InvariantCulture);

        if (template.Contains("{yyMM}", StringComparison.Ordinal))
            return utcNow.ToString("yyMM", CultureInfo.InvariantCulture);

        if (template.Contains("{yyyy}", StringComparison.Ordinal))
            return utcNow.ToString("yyyy", CultureInfo.InvariantCulture);

        return "ALL";
    }

    internal static string FormatSerial(string template, string pageCode, DateTime utcNow, long seq)
    {
        var result = template
            .Replace("{PAGE_CODE_UPPER}", pageCode.ToUpperInvariant(), StringComparison.Ordinal)
            .Replace("{PAGE_CODE}", pageCode, StringComparison.Ordinal)
            .Replace("{yyyyMMdd}", utcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyMMdd}", utcNow.ToString("yyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyyyMM}", utcNow.ToString("yyyyMM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyMM}", utcNow.ToString("yyMM", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{yyyy}", utcNow.ToString("yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal);

        result = SeqTokenRegex().Replace(result, match =>
        {
            var width = 4;
            if (match.Groups[1].Success
                && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                && parsed is >= 1 and <= 12)
            {
                width = parsed;
            }

            return seq.ToString($"D{width}", CultureInfo.InvariantCulture);
        });

        return result;
    }
}
