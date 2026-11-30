using Admin.Framework.Persistence;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.SerialRules;

/// <summary>
/// 存量 <c>lc_serial_seq</c> 计数记录向统一编号规则表（<c>sys_serial_rule</c> + <c>sys_serial_counter</c>）幂等迁移器。
/// </summary>
public static class SerialRuleMigrator
{
    public static async Task MigrateAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (!db.DbMaintenance.IsAnyTable("lc_serial_seq", false))
        {
            return;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            if (db.Ado.Transaction is null)
            {
                var tran = await db.Ado.UseTranAsync(async () => await MigrateCoreAsync(db, ct));
                if (!tran.IsSuccess)
                {
                    throw tran.ErrorException ?? new InvalidOperationException(tran.ErrorMessage ?? "编号序列迁移失败");
                }
            }
            else
            {
                await MigrateCoreAsync(db, ct);
            }
        }
    }

    private static async Task MigrateCoreAsync(ISqlSugarClient db, CancellationToken ct)
    {
        var legacyRows = await db.Queryable<LcSerialSeq>()
            .Where(x => !x.IsDeleted)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        if (legacyRows.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;

        var existingRules = await db.Queryable<SysSerialRule>()
            .Where(r => !r.IsDeleted)
            .ToListAsync(ct);
        var ruleMap = existingRules.ToDictionary(
            r => (r.TenantId, r.Code),
            r => r);

        var existingCounters = await db.Queryable<SysSerialCounter>()
            .Where(c => !c.IsDeleted)
            .ToListAsync(ct);
        var counterMap = existingCounters.ToDictionary(
            c => (c.TenantId, c.RuleId, c.Period),
            c => c);

        var grouped = legacyRows.GroupBy(x => (x.TenantId, x.PageCode, x.FieldCode));

        foreach (var group in grouped)
        {
            var (tenantId, pageCode, fieldCode) = group.Key;
            var ruleCode = SerialRuleCodeHelper.BuildLowCodeRuleCode(pageCode, fieldCode);

            if (!ruleMap.TryGetValue((tenantId, ruleCode), out var rule))
            {
                var samplePeriod = group
                    .Select(x => x.PeriodKey)
                    .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "ALL";
                var (resetBy, pattern) = SerialRuleCodeHelper.InferFromLegacyPeriodKey(pageCode, samplePeriod);

                var ruleName = $"低代码:{pageCode}.{fieldCode}";
                rule = new SysSerialRule
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = ruleCode,
                    Name = ruleName.Length > 100 ? ruleName[..100] : ruleName,
                    Pattern = pattern.Length > 128 ? pattern[..128] : pattern,
                    ResetBy = resetBy,
                    CreatedAt = now,
                    UpdatedAt = now,
                    IsDeleted = false
                };

                await db.Insertable(rule).ExecuteCommandAsync(ct);
                ruleMap[(tenantId, ruleCode)] = rule;
            }

            foreach (var seqRow in group)
            {
                var period = string.IsNullOrWhiteSpace(seqRow.PeriodKey) ? "ALL" : seqRow.PeriodKey.Trim();
                if (!counterMap.TryGetValue((tenantId, rule.Id, period), out var counter))
                {
                    counter = new SysSerialCounter
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RuleId = rule.Id,
                        Period = period,
                        Current = seqRow.CurrentValue,
                        CreatedAt = now,
                        UpdatedAt = now,
                        IsDeleted = false
                    };
                    await db.Insertable(counter).ExecuteCommandAsync(ct);
                    counterMap[(tenantId, rule.Id, period)] = counter;
                }
                else if (seqRow.CurrentValue > counter.Current)
                {
                    counter.Current = seqRow.CurrentValue;
                    counter.UpdatedAt = now;
                    await db.Updateable(counter)
                        .UpdateColumns(c => new { c.Current, c.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }
    }
}
