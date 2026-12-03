using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// 质量统计报表服务实现（S8 B8-04）：严格对账 <c>qm_nc</c>、来料检验单与质量门禁日志。
/// </summary>
public sealed class QualityReportService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IQualityReportService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<QualityReportSummaryDto> GetSummaryAsync(QualityReportQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (start, end, stageFilter) = ResolveWindowAndStage(query);
        var tenantId = ResolveTenantId();

        var iqcRecords = (stageFilter is null || stageFilter == QmsNcSourceStages.Iqc)
            ? await LoadIqcInspectionsAsync(tenantId, start, end, query.MaterialId, query.PartnerId, ct)
            : [];

        var gateRecords = await LoadGateLogsAsync(tenantId, start, end, stageFilter, query.MaterialId, query.PartnerId, ct);
        var ncRecords = await LoadNcsAsync(tenantId, start, end, stageFilter, query.MaterialId, query.PartnerId, ct);

        var targetStages = stageFilter is null
            ? QmsNcSourceStages.AllList
            : new[] { stageFilter };

        var stageItems = new List<QualityStageSummaryItem>(targetStages.Count);
        foreach (var stage in targetStages)
        {
            int lots = 0;
            int passedLots = 0;
            decimal inspectQty = 0m;
            decimal qualifiedQty = 0m;
            decimal unqualifiedQty = 0m;

            if (stage == QmsNcSourceStages.Iqc)
            {
                lots = iqcRecords.Count;
                passedLots = iqcRecords.Count(x => x.Passed);
                inspectQty = iqcRecords.Sum(x => x.InspectQty);
                qualifiedQty = iqcRecords.Sum(x => x.QualifiedQty);
                unqualifiedQty = iqcRecords.Sum(x => x.UnqualifiedQty);
            }
            else if (stage is QmsNcSourceStages.Ipqc or QmsNcSourceStages.Fqc or QmsNcSourceStages.Oqc)
            {
                var stageGates = gateRecords.Where(g => string.Equals(g.Stage, stage, StringComparison.OrdinalIgnoreCase)).ToList();
                lots = stageGates.Count;
                passedLots = stageGates.Count(g => string.Equals(g.Decision, QmsGateDecisions.Pass, StringComparison.OrdinalIgnoreCase));
            }

            var failedLots = lots - passedLots;
            var stageNcs = ncRecords.Where(n => string.Equals(n.SourceStage, stage, StringComparison.OrdinalIgnoreCase)).ToList();
            var ncDefectQty = stageNcs.Sum(n => n.DefectQty);
            var openNcCount = stageNcs.Count(n => n.Status != QmsNcStatuses.Closed);
            var closedNcCount = stageNcs.Count(n => n.Status == QmsNcStatuses.Closed);

            stageItems.Add(new QualityStageSummaryItem
            {
                Stage = stage,
                InspectionLots = lots,
                PassedLots = passedLots,
                FailedLots = failedLots,
                LotPassRate = lots > 0 ? Math.Round(passedLots * 100m / lots, 2, MidpointRounding.AwayFromZero) : 0m,
                InspectQty = Math.Round(inspectQty, 6, MidpointRounding.AwayFromZero),
                QualifiedQty = Math.Round(qualifiedQty, 6, MidpointRounding.AwayFromZero),
                UnqualifiedQty = Math.Round(unqualifiedQty, 6, MidpointRounding.AwayFromZero),
                QtyPassRate = inspectQty > 0m ? Math.Round(qualifiedQty * 100m / inspectQty, 2, MidpointRounding.AwayFromZero) : 0m,
                NcCount = stageNcs.Count,
                NcDefectQty = Math.Round(ncDefectQty, 6, MidpointRounding.AwayFromZero),
                OpenNcCount = openNcCount,
                ClosedNcCount = closedNcCount
            });
        }

        var totalLots = stageItems.Sum(s => s.InspectionLots);
        var totalPassedLots = stageItems.Sum(s => s.PassedLots);
        var totalFailedLots = stageItems.Sum(s => s.FailedLots);
        var totalInspectQty = stageItems.Sum(s => s.InspectQty);
        var totalQualifiedQty = stageItems.Sum(s => s.QualifiedQty);
        var totalUnqualifiedQty = stageItems.Sum(s => s.UnqualifiedQty);
        var totalNcCount = stageItems.Sum(s => s.NcCount);
        var totalNcDefectQty = stageItems.Sum(s => s.NcDefectQty);

        return new QualityReportSummaryDto
        {
            StartDate = start,
            EndDate = end,
            TotalInspectionLots = totalLots,
            TotalPassedLots = totalPassedLots,
            TotalFailedLots = totalFailedLots,
            OverallLotPassRate = totalLots > 0 ? Math.Round(totalPassedLots * 100m / totalLots, 2, MidpointRounding.AwayFromZero) : 0m,
            TotalInspectQty = totalInspectQty,
            TotalQualifiedQty = totalQualifiedQty,
            TotalUnqualifiedQty = totalUnqualifiedQty,
            OverallQtyPassRate = totalInspectQty > 0m ? Math.Round(totalQualifiedQty * 100m / totalInspectQty, 2, MidpointRounding.AwayFromZero) : 0m,
            TotalNcCount = totalNcCount,
            TotalNcDefectQty = totalNcDefectQty,
            OpenNcCount = stageItems.Sum(s => s.OpenNcCount),
            ClosedNcCount = stageItems.Sum(s => s.ClosedNcCount),
            Stages = stageItems
        };
    }

    public async Task<QualityParetoDto> GetParetoAsync(QualityReportQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (start, end, stageFilter) = ResolveWindowAndStage(query);
        var tenantId = ResolveTenantId();

        var ncs = await LoadNcsAsync(tenantId, start, end, stageFilter, query.MaterialId, query.PartnerId, ct);
        if (ncs.Count == 0)
        {
            return new QualityParetoDto
            {
                StartDate = start,
                EndDate = end,
                Stage = stageFilter,
                TotalNcCount = 0,
                TotalDefectQty = 0m,
                Items = []
            };
        }

        var grouped = ncs
            .GroupBy(n => new
            {
                Code = string.IsNullOrWhiteSpace(n.DefectCode) ? "UNSPECIFIED" : n.DefectCode.Trim(),
                Name = string.IsNullOrWhiteSpace(n.DefectName)
                    ? (string.IsNullOrWhiteSpace(n.DefectCode) ? "未分类不良" : n.DefectCode.Trim())
                    : n.DefectName.Trim()
            })
            .Select(g => new
            {
                g.Key.Code,
                g.Key.Name,
                NcCount = g.Count(),
                DefectQty = Math.Round(g.Sum(x => x.DefectQty), 6, MidpointRounding.AwayFromZero)
            })
            .OrderByDescending(x => x.DefectQty)
            .ThenByDescending(x => x.NcCount)
            .ThenBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var totalQty = grouped.Sum(x => x.DefectQty);
        var items = new List<QualityParetoItemDto>(grouped.Count);
        decimal runningQty = 0m;

        for (var i = 0; i < grouped.Count; i++)
        {
            var g = grouped[i];
            runningQty += g.DefectQty;
            var share = totalQty > 0m ? Math.Round(g.DefectQty * 100m / totalQty, 2, MidpointRounding.AwayFromZero) : 0m;
            var cumPct = totalQty > 0m
                ? (i == grouped.Count - 1
                    ? 100m
                    : Math.Min(100m, Math.Round(runningQty * 100m / totalQty, 2, MidpointRounding.AwayFromZero)))
                : 0m;

            items.Add(new QualityParetoItemDto
            {
                DefectCode = g.Code,
                DefectName = g.Name,
                NcCount = g.NcCount,
                DefectQty = g.DefectQty,
                SharePercent = share,
                CumulativeQty = Math.Round(runningQty, 6, MidpointRounding.AwayFromZero),
                CumulativePercent = cumPct
            });
        }

        return new QualityParetoDto
        {
            StartDate = start,
            EndDate = end,
            Stage = stageFilter,
            TotalNcCount = ncs.Count,
            TotalDefectQty = Math.Round(totalQty, 6, MidpointRounding.AwayFromZero),
            Items = items
        };
    }

    public async Task<QualityTrendDto> GetTrendAsync(QualityReportQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (start, end, stageFilter) = ResolveWindowAndStage(query);
        var granularity = NormalizeGranularity(query.Granularity);
        var tenantId = ResolveTenantId();

        var iqcRecords = (stageFilter is null || stageFilter == QmsNcSourceStages.Iqc)
            ? await LoadIqcInspectionsAsync(tenantId, start, end, query.MaterialId, query.PartnerId, ct)
            : [];

        var gateRecords = await LoadGateLogsAsync(tenantId, start, end, stageFilter, query.MaterialId, query.PartnerId, ct);
        var ncRecords = await LoadNcsAsync(tenantId, start, end, stageFilter, query.MaterialId, query.PartnerId, ct);

        var buckets = new SortedDictionary<string, TrendBucket>(StringComparer.Ordinal);

        TrendBucket GetOrAdd(DateTime at)
        {
            var key = FormatPeriodKey(at, granularity);
            if (!buckets.TryGetValue(key, out var b))
            {
                b = new TrendBucket();
                buckets[key] = b;
            }
            return b;
        }

        foreach (var iqc in iqcRecords)
        {
            var b = GetOrAdd(iqc.OccurredAt);
            b.Lots++;
            if (iqc.Passed) b.PassedLots++;
            b.InspectQty += iqc.InspectQty;
            b.QualifiedQty += iqc.QualifiedQty;
            b.UnqualifiedQty += iqc.UnqualifiedQty;
        }

        foreach (var gate in gateRecords)
        {
            if (string.Equals(gate.Stage, QmsNcSourceStages.Iqc, StringComparison.OrdinalIgnoreCase))
                continue;

            var b = GetOrAdd(gate.EvaluatedAt);
            b.Lots++;
            if (string.Equals(gate.Decision, QmsGateDecisions.Pass, StringComparison.OrdinalIgnoreCase))
                b.PassedLots++;
        }

        foreach (var nc in ncRecords)
        {
            var b = GetOrAdd(nc.CreatedAt);
            b.NcCount++;
            b.NcDefectQty += nc.DefectQty;
        }

        var points = buckets.Select(kvp =>
        {
            var b = kvp.Value;
            var failed = b.Lots - b.PassedLots;
            return new QualityTrendPointDto
            {
                PeriodKey = kvp.Key,
                InspectionLots = b.Lots,
                PassedLots = b.PassedLots,
                FailedLots = failed,
                LotPassRate = b.Lots > 0 ? Math.Round(b.PassedLots * 100m / b.Lots, 2, MidpointRounding.AwayFromZero) : 0m,
                InspectQty = Math.Round(b.InspectQty, 6, MidpointRounding.AwayFromZero),
                QualifiedQty = Math.Round(b.QualifiedQty, 6, MidpointRounding.AwayFromZero),
                UnqualifiedQty = Math.Round(b.UnqualifiedQty, 6, MidpointRounding.AwayFromZero),
                NcCount = b.NcCount,
                NcDefectQty = Math.Round(b.NcDefectQty, 6, MidpointRounding.AwayFromZero)
            };
        }).ToList();

        return new QualityTrendDto
        {
            StartDate = start,
            EndDate = end,
            Granularity = granularity,
            Stage = stageFilter,
            Points = points
        };
    }

    private sealed class TrendBucket
    {
        public int Lots { get; set; }
        public int PassedLots { get; set; }
        public decimal InspectQty { get; set; }
        public decimal QualifiedQty { get; set; }
        public decimal UnqualifiedQty { get; set; }
        public int NcCount { get; set; }
        public decimal NcDefectQty { get; set; }
    }

    private sealed record IqcLineFact(
        DateTime OccurredAt,
        bool Passed,
        decimal InspectQty,
        decimal QualifiedQty,
        decimal UnqualifiedQty);

    private async Task<List<IqcLineFact>> LoadIqcInspectionsAsync(
        long tenantId,
        DateTime start,
        DateTime end,
        long? materialId,
        long? partnerId,
        CancellationToken ct)
    {
        var headers = await db.Queryable<WmsPurIqcHeader>()
            .Where(h => h.TenantId == tenantId
                     && !h.IsDeleted
                     && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
            .WhereIF(partnerId is > 0, h => h.PartnerId == partnerId!.Value)
            .ToListAsync(ct);

        var inRangeHeaders = headers
            .Select(h => new { Header = h, OccurredAt = h.InspectDate ?? h.AuditedAt ?? h.CreatedAt })
            .Where(x => x.OccurredAt >= start && x.OccurredAt <= end)
            .ToDictionary(x => x.Header.Id, x => x.OccurredAt);

        if (inRangeHeaders.Count == 0)
            return [];

        var lines = await db.Queryable<WmsPurIqcLine>()
            .Where(l => inRangeHeaders.Keys.Contains(l.HeaderId) && l.TenantId == tenantId && !l.IsDeleted)
            .WhereIF(materialId is > 0, l => l.MaterialId == materialId!.Value)
            .ToListAsync(ct);

        return lines.Select(l =>
        {
            var passed = l.UnqualifiedQty <= 0m
                && !string.Equals(l.Conclusion, PurchaseIqcConclusions.Unqualified, StringComparison.OrdinalIgnoreCase);
            var inspectQty = l.InspectQty > 0m ? l.InspectQty : (l.QualifiedQty + l.UnqualifiedQty);
            return new IqcLineFact(
                inRangeHeaders[l.HeaderId],
                passed,
                inspectQty,
                l.QualifiedQty,
                l.UnqualifiedQty);
        }).ToList();
    }

    private async Task<List<QmGateLog>> LoadGateLogsAsync(
        long tenantId,
        DateTime start,
        DateTime end,
        string? stageFilter,
        long? materialId,
        long? partnerId,
        CancellationToken ct)
    {
        if (stageFilter is QmsNcSourceStages.Iqc or QmsNcSourceStages.CustomerComplaint)
            return [];

        return await db.Queryable<QmGateLog>()
            .Where(g => g.TenantId == tenantId
                     && !g.IsDeleted
                     && g.EvaluatedAt >= start
                     && g.EvaluatedAt <= end
                     && (g.Decision == QmsGateDecisions.Pass || g.Decision == QmsGateDecisions.Blocked))
            .WhereIF(!string.IsNullOrEmpty(stageFilter), g => g.Stage == stageFilter)
            .WhereIF(materialId is > 0, g => g.MaterialId == materialId!.Value)
            .WhereIF(partnerId is > 0, g => g.PartnerId == partnerId!.Value)
            .ToListAsync(ct);
    }

    private async Task<List<QmNonconformance>> LoadNcsAsync(
        long tenantId,
        DateTime start,
        DateTime end,
        string? stageFilter,
        long? materialId,
        long? partnerId,
        CancellationToken ct)
    {
        return await db.Queryable<QmNonconformance>()
            .Where(n => n.TenantId == tenantId
                     && !n.IsDeleted
                     && n.CreatedAt >= start
                     && n.CreatedAt <= end)
            .WhereIF(!string.IsNullOrEmpty(stageFilter), n => n.SourceStage == stageFilter)
            .WhereIF(materialId is > 0, n => n.MaterialId == materialId!.Value)
            .WhereIF(partnerId is > 0, n => n.PartnerId == partnerId!.Value)
            .ToListAsync(ct);
    }

    private (DateTime Start, DateTime End, string? Stage) ResolveWindowAndStage(QualityReportQuery query)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var start = query.StartDate ?? now.Date.AddDays(-30);
        var rawEnd = query.EndDate ?? now;
        var end = rawEnd.TimeOfDay == TimeSpan.Zero
            ? rawEnd.Date.AddDays(1).AddTicks(-1)
            : rawEnd;

        if (end < start)
            throw new BizException("结束日期不能早于开始日期", 422, 422);

        string? stage = null;
        if (!string.IsNullOrWhiteSpace(query.Stage))
        {
            stage = QmsNcSourceStages.Normalize(query.Stage);
            if (!QmsNcSourceStages.IsValid(stage))
                throw new BizException($"无效的质量阶段 '{query.Stage}'", 422, 422);
        }

        return (start, end, stage);
    }

    private static string NormalizeGranularity(string? value)
    {
        var g = string.IsNullOrWhiteSpace(value) ? "day" : value.Trim().ToLowerInvariant();
        if (g is not ("day" or "week" or "month"))
            throw new BizException($"不支持的趋势统计粒度 '{value}'，仅支持 day / week / month", 422, 422);
        return g;
    }

    private static string FormatPeriodKey(DateTime dt, string granularity) => granularity switch
    {
        "month" => dt.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        "week" => $"{ISOWeek.GetYear(dt):D4}-W{ISOWeek.GetWeekOfYear(dt):D2}",
        _ => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
    };
}
