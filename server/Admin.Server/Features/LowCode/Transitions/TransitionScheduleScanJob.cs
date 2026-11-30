using System.Data;
using System.Globalization;
using Admin.Framework.DataScope;
using Admin.Framework.Jobs;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Outbox;
using Admin.Server.Features.System.Params;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 定时触发流转规则扫描服务（Spec §7.12）：
/// 扫描启用中的 <c>schedule</c> 规则（<c>dateField + afterDays &lt;= today</c>），将待触发任务入队 Outbox。
/// </summary>
public sealed class TransitionScheduleScanService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ITransitionQuantityEngine quantityEngine,
    ILowCodeRuleEngine ruleEngine,
    IRuleReferenceLoader referenceLoader,
    IParamResolver paramResolver,
    IOutboxService outboxService,
    TimeProvider timeProvider,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ITransitionScheduleTrigger
{
    public Task<object?> ScanAndTriggerAsync(CancellationToken ct = default)
        => ScanCurrentTenantAsync(ct);

    public async Task<object?> ScanCurrentTenantAsync(CancellationToken ct = default)
    {
        var tenantId = currentTenant.TenantId ?? 0;
        if (tenantId <= 0)
            return new { triggered = 0, rulesScanned = 0 };

        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);
        var scheduleRules = rules
            .Where(r => string.Equals(r.Trigger?.Mode?.Trim(), "schedule", StringComparison.OrdinalIgnoreCase))
            .Where(r => !string.IsNullOrWhiteSpace(r.Trigger?.DateField) && r.Trigger?.AfterDays is >= 0)
            .ToList();

        if (scheduleRules.Count == 0)
            return new { triggered = 0, rulesScanned = 0 };

        var today = timeProvider.GetUtcNow().UtcDateTime.Date;
        var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);
        var triggeredCount = 0;

        foreach (var rule in scheduleRules)
        {
            var dateFieldCode = rule.Trigger!.DateField!.Trim();
            var afterDays = rule.Trigger.AfterDays!.Value;

            foreach (var src in rule.Sources ?? [])
            {
                var srcPage = src.Page?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(srcPage))
                    continue;

                var srcLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, srcPage, ct);
                if (srcLoaded is null)
                    continue;

                var srcConfig = srcLoaded.Value.Config;
                var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(srcConfig.Basic.Code, srcConfig, systemSourceRegistry);
                var hasDocStatus = LowCodeTableSchemaHelper.HasDocStatusColumn(srcConfig, hdrSchema.SystemSource);
                var isHeaderSrc = string.Equals(src.Detail, "header", StringComparison.OrdinalIgnoreCase);
                var srcDetailCode = isHeaderSrc ? "header" : src.Detail.Trim();
                var srcFields = TransitionMetadataHelper.GetEndpointFields(srcConfig, srcDetailCode);

                var statusFilter = string.Empty;
                if (hasDocStatus)
                {
                    statusFilter = string.Equals(rule.RequireSourceStatus, "audited", StringComparison.OrdinalIgnoreCase)
                        ? " AND \"doc_status\" = 2"
                        : " AND \"doc_status\" IN (1, 2)";
                }

                var hdrTable = await db.Ado.GetDataTableAsync(
                    $"SELECT * FROM {LowCodeTableSchemaHelper.QuoteIdent(hdrSchema.PhysicalTable)} " +
                    $"WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0{statusFilter} ORDER BY \"id\" ASC",
                    new[] { new SugarParameter("@tenantId", tenantId) });

                foreach (DataRow hRow in hdrTable.Rows)
                {
                    var rawHeader = TransitionMetadataHelper.DataRowToDictionary(hRow);
                    var srcId = Convert.ToInt64(rawHeader["id"], CultureInfo.InvariantCulture);
                    var typedHeader = TransitionMetadataHelper.ReadTypedHeaderValues(srcConfig, rawHeader, systemSourceRegistry);
                    var allDetails = await LoadAllTypedDetailsAsync(srcConfig, srcId, tenantId);

                    var rowsToInspect = isHeaderSrc
                        ? new List<(long? LineId, Dictionary<string, object?> Values)> { (null, typedHeader) }
                        : allDetails.GetValueOrDefault(srcDetailCode, [])
                            .Select(r => (LineId: (long?)Convert.ToInt64(r["id"], CultureInfo.InvariantCulture), Values: r))
                            .ToList();

                    foreach (var (srcLineId, lineValues) in rowsToInspect)
                    {
                        var dateVal = ExtractDateValue(lineValues, typedHeader, dateFieldCode);
                        if (!dateVal.HasValue)
                            continue;

                        var dueDate = dateVal.Value.Date.AddDays(afterDays);
                        if (dueDate > today)
                            continue;

                        var condOk = await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                            rule, srcConfig, typedHeader, allDetails, lineValues, db, referenceLoader, paramSnapshot, ruleEngine, tenantId, ct);
                        if (!condOk)
                            continue;

                        var eff = await quantityEngine.ComputeSourceLineRemainingAsync(
                            rule, srcPage, srcId, srcLineId, lineValues, srcFields, ct);
                        if (eff.EffectiveRemaining <= 0m)
                            continue;

                        var eventKey = $"schedule:{dueDate:yyyy-MM-dd}";
                        var alreadyLogged = await db.Queryable<LcPushLog>()
                            .Where(l => l.TenantId == tenantId && !l.IsDeleted
                                     && l.RuleCode == rule.Code
                                     && l.SourceId == srcId
                                     && l.Event == eventKey)
                            .WhereIF(srcLineId.HasValue, l => l.SourceLineId == srcLineId!.Value)
                            .WhereIF(!srcLineId.HasValue, l => l.SourceLineId == null)
                            .AnyAsync(ct);

                        if (alreadyLogged)
                            continue;

                        var payload = new AutoPushOutboxPayload
                        {
                            RuleCode = rule.Code,
                            SourcePage = srcPage,
                            SourceId = srcId,
                            SourceLineId = srcLineId,
                            Event = eventKey,
                            Depth = 1,
                            TraceId = TraceContext.CurrentTraceId
                        };

                        await outboxService.EnqueueAsync(
                            TransitionAutoPushOutboxHandler.OutboxType,
                            payload,
                            bizKey: $"lc-sched:{rule.Code}:{srcPage}:{srcId}:{srcLineId ?? 0}:{eventKey}",
                            ct: ct);

                        triggeredCount++;
                    }
                }
            }
        }

        return new
        {
            triggered = triggeredCount,
            rulesScanned = scheduleRules.Count
        };
    }

    private static DateTime? ExtractDateValue(
        IReadOnlyDictionary<string, object?> lineValues,
        IReadOnlyDictionary<string, object?> headerValues,
        string dateFieldCode)
    {
        object? raw = null;
        if (!lineValues.TryGetValue(dateFieldCode, out raw) || raw is null or DBNull)
        {
            headerValues.TryGetValue(dateFieldCode, out raw);
        }

        return TransitionMetadataHelper.ConvertToUtcDateTime(raw);
    }

    private async Task<Dictionary<string, List<Dictionary<string, object?>>>> LoadAllTypedDetailsAsync(
        PageConfig config,
        long headerId,
        long tenantId)
    {
        var dict = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var detail in config.Details ?? [])
        {
            var rawRows = await TransitionMetadataHelper.LoadRawDetailsAsync(
                db, config, detail.Code, headerId, tenantId, systemSourceRegistry);
            var list = new List<Dictionary<string, object?>>(rawRows.Count);
            foreach (var rawRow in rawRows)
            {
                list.Add(TransitionMetadataHelper.ReadTypedDetailValues(config, detail.Code, rawRow, systemSourceRegistry));
            }
            dict[detail.Code] = list;
        }
        return dict;
    }
}

/// <summary>
/// 定时触发流转规则后台周期作业（默认间隔 60 分钟，Testing 环境自动禁用）。
/// </summary>
public sealed class TransitionScheduleScanJob(
    IServiceScopeFactory scopeFactory,
    IOptions<PeriodicJobOptions> options,
    IHostEnvironment hostEnvironment)
    : TenantPeriodicJobService(scopeFactory, options, hostEnvironment)
{
    protected override TimeSpan GetInterval(PeriodicJobOptions opts)
        => TimeSpan.FromMinutes(60);

    protected override async Task ExecuteForTenantAsync(
        IServiceProvider sp,
        TenantExecutionInfo tenant,
        CancellationToken ct)
    {
        var scanService = sp.GetRequiredService<TransitionScheduleScanService>();
        await scanService.ScanCurrentTenantAsync(ct);
    }
}
