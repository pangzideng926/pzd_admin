using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.SerialRules.Entities;
using SqlSugar;

namespace Admin.Server.Features.Documents.SystemBinding;

/// <summary>
/// 单据编号双计数器命名空间幂等迁移器。
/// 扫描已发布低代码页面中绑定通用单据内核且仍使用 doc_no 流水控件的页面，
/// 将历史 <c>lc_{page}_doc_no</c> 规则各周期计数按最大值合并到单据类型声明的共享 NumberRule 计数器。
/// 旧规则与旧计数记录保留只读历史，不删除、不回退；重复执行不会产生重复行或降低计数。
/// </summary>
public static class DocumentSerialNumberNamespaceMigrator
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record PageNumberingMapping(
        long TenantId,
        string PageCode,
        string LegacyRuleCode,
        string CanonicalRuleCode,
        string CanonicalRuleName,
        string CanonicalFallbackPattern);

    public static async Task MigrateAsync(
        ISqlSugarClient db,
        IDocTypeRegistry docTypeRegistry,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(docTypeRegistry);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            if (db.Ado.Transaction is null)
            {
                var tran = await db.Ado.UseTranAsync(async () => await MigrateCoreAsync(db, docTypeRegistry, ct));
                if (!tran.IsSuccess)
                {
                    throw tran.ErrorException ?? new InvalidOperationException(tran.ErrorMessage ?? "单据编号命名空间迁移失败");
                }
            }
            else
            {
                await MigrateCoreAsync(db, docTypeRegistry, ct);
            }
        }
    }

    private static async Task MigrateCoreAsync(
        ISqlSugarClient db,
        IDocTypeRegistry docTypeRegistry,
        CancellationToken ct)
    {
        var mappings = await LoadPageNumberingMappingsAsync(db, docTypeRegistry, ct);
        if (mappings.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var mapping in mappings)
        {
            ct.ThrowIfCancellationRequested();

            if (string.Equals(mapping.LegacyRuleCode, mapping.CanonicalRuleCode, StringComparison.Ordinal))
            {
                continue;
            }

            var legacyRule = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == mapping.TenantId && r.Code == mapping.LegacyRuleCode && !r.IsDeleted)
                .FirstAsync(ct);
            if (legacyRule is null)
            {
                continue;
            }

            var canonicalRule = await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == mapping.TenantId && r.Code == mapping.CanonicalRuleCode && !r.IsDeleted)
                .FirstAsync(ct);
            if (canonicalRule is null)
            {
                var pattern = mapping.CanonicalFallbackPattern;
                canonicalRule = new SysSerialRule
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = mapping.TenantId,
                    Code = mapping.CanonicalRuleCode,
                    Name = mapping.CanonicalRuleName.Length > 100 ? mapping.CanonicalRuleName[..100] : mapping.CanonicalRuleName,
                    Pattern = pattern.Length > 128 ? pattern[..128] : pattern,
                    ResetBy = SerialRuleCodeHelper.InferResetByFromPattern(pattern),
                    CreatedAt = now,
                    UpdatedAt = now,
                    IsDeleted = false
                };
                await db.Insertable(canonicalRule).ExecuteCommandAsync(ct);
            }

            var ruleIds = new[] { legacyRule.Id, canonicalRule.Id };
            var counters = await db.Queryable<SysSerialCounter>()
                .Where(c => c.TenantId == mapping.TenantId && ruleIds.Contains(c.RuleId) && !c.IsDeleted)
                .ToListAsync(ct);

            foreach (var legacyCounter in counters.Where(c => c.RuleId == legacyRule.Id))
            {
                var period = string.IsNullOrWhiteSpace(legacyCounter.Period) ? "ALL" : legacyCounter.Period.Trim();
                var target = counters.FirstOrDefault(c =>
                    c.RuleId == canonicalRule.Id
                    && string.Equals(c.Period, period, StringComparison.Ordinal));

                if (target is null)
                {
                    target = new SysSerialCounter
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = mapping.TenantId,
                        RuleId = canonicalRule.Id,
                        Period = period,
                        Current = legacyCounter.Current,
                        CreatedAt = now,
                        UpdatedAt = now,
                        IsDeleted = false
                    };
                    await db.Insertable(target).ExecuteCommandAsync(ct);
                    counters.Add(target);
                    continue;
                }

                if (legacyCounter.Current <= target.Current)
                {
                    continue;
                }

                target.Current = legacyCounter.Current;
                target.UpdatedAt = now;
                await db.Updateable(target)
                    .UpdateColumns(c => new { c.Current, c.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    private static async Task<List<PageNumberingMapping>> LoadPageNumberingMappingsAsync(
        ISqlSugarClient db,
        IDocTypeRegistry docTypeRegistry,
        CancellationToken ct)
    {
        var pages = await db.Queryable<LcPage>()
            .Where(p => !p.IsDeleted && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .ToListAsync(ct);
        if (pages.Count == 0)
        {
            return [];
        }

        var pageIds = pages.Select(p => p.Id).ToList();
        var versions = await db.Queryable<LcPageVersion>()
            .Where(v => pageIds.Contains(v.PageId) && !v.IsDeleted)
            .ToListAsync(ct);
        var versionsByKey = versions
            .GroupBy(v => (v.PageId, v.Version))
            .ToDictionary(g => g.Key, g => g.First());

        var mappings = new List<PageNumberingMapping>();
        var seen = new HashSet<(long TenantId, string PageCode, string CanonicalRuleCode)>();

        foreach (var page in pages)
        {
            if (!versionsByKey.TryGetValue((page.Id, page.PublishedVersion), out var version)
                || string.IsNullOrWhiteSpace(version.ConfigJson))
            {
                continue;
            }

            PageConfig? config;
            try
            {
                config = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions);
            }
            catch (JsonException)
            {
                continue;
            }

            if (config?.Basic is null
                || !string.Equals(config.Basic.Storage, "system", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(config.Basic.SystemSource)
                || !docTypeRegistry.TryGet(config.Basic.SystemSource, out var definition))
            {
                continue;
            }

            var hasDocNoSerialField = config.Header?.Fields?.Any(f =>
                string.Equals(f.Code, "doc_no", StringComparison.OrdinalIgnoreCase)
                && string.Equals(f.Control, "serial", StringComparison.OrdinalIgnoreCase)) == true;
            if (!hasDocNoSerialField)
            {
                continue;
            }

            var canonicalRuleCode = string.IsNullOrWhiteSpace(definition.NumberRule)
                ? $"doc_{definition.Code}"
                : definition.NumberRule.Trim();
            var fallbackPattern = string.IsNullOrWhiteSpace(definition.DefaultNumberPattern)
                ? $"{definition.Code.ToUpperInvariant()}-{{yyyyMMdd}}-{{seq:4}}"
                : definition.DefaultNumberPattern.Trim();
            var legacyRuleCode = SerialRuleCodeHelper.BuildLowCodeRuleCode(page.Code, "doc_no");
            var ruleName = $"{definition.Name}编号";

            if (seen.Add((page.TenantId, page.Code, canonicalRuleCode)))
            {
                mappings.Add(new PageNumberingMapping(
                    page.TenantId,
                    page.Code,
                    legacyRuleCode,
                    canonicalRuleCode,
                    ruleName,
                    fallbackPattern));
            }
        }

        return mappings;
    }
}
