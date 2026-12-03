using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Equipment.Services;

/// <summary>
/// S9 B9-04 简版设备 OEE 服务实现：
/// 1) 结合工作中心日产能/班次计划计算 <c>PlannedMinutes</c>；
/// 2) 汇总区间内 <c>MesDowntimeLog</c> 计算时间稼动率 <c>Availability = (PlannedMinutes - DowntimeMinutes) / PlannedMinutes</c>；
/// 3) 与区间内有效未冲回完工报工 <c>MesReport</c>（<c>ActionType == "complete" &amp;&amp; !IsReversed</c>）严格对账，
///    计算 <c>PerformanceRate = WorkMinutes / OperatingMinutes</c>、<c>QualityRate = GoodQty / (GoodQty + NgQty + ScrapQty)</c>
///    与 <c>OEE = Availability * PerformanceRate * QualityRate</c>。
/// </summary>
public sealed class MesOeeService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null) : IMesOeeService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<MesOeeOverviewDto> GetOeeAsync(MesOeeQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var endDate = (query.EndDate ?? now).Date;
        var startDate = (query.StartDate ?? endDate.AddDays(-6)).Date;

        if (startDate > endDate)
        {
            throw new BizException("开始日期不能晚于结束日期", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var rangeStart = startDate;
        var rangeEndExclusive = endDate.AddDays(1);
        var effectiveNow = now < rangeEndExclusive ? now : rangeEndExclusive;

        var eqQuery = db.Queryable<MesEquipment>()
            .Where(e => e.TenantId == tenantId && !e.IsDeleted);

        if (query.EquipmentId is > 0)
        {
            var eqId = query.EquipmentId.Value;
            eqQuery = eqQuery.Where(e => e.Id == eqId);
        }
        else
        {
            eqQuery = eqQuery.Where(e => e.Status != MesEquipmentStatuses.Retired);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            eqQuery = eqQuery.Where(e => e.WorkCenterId == wcId);
        }

        var equipments = await eqQuery.OrderBy(e => e.EquipmentCode).ToListAsync(ct);

        if (equipments.Count == 0)
        {
            return new MesOeeOverviewDto
            {
                StartDate = startDate,
                EndDate = endDate
            };
        }

        var workCenters = await db.Queryable<MesWorkCenter>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted)
            .ToListAsync(ct);
        var wcById = workCenters.ToDictionary(w => w.Id);
        var wcByEquipId = workCenters
            .Where(w => w.EquipmentId is > 0)
            .GroupBy(w => w.EquipmentId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var shifts = await db.Queryable<MesShiftCalendar>()
            .Where(s => s.TenantId == tenantId && !s.IsDeleted && s.Status == 1)
            .ToListAsync(ct);
        var shiftsByWc = shifts
            .Where(s => s.WorkCenterId is > 0)
            .GroupBy(s => s.WorkCenterId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var eqIds = equipments.Select(e => e.Id).ToList();
        var downtimeLogs = await db.Queryable<MesDowntimeLog>()
            .Where(l => l.TenantId == tenantId
                        && !l.IsDeleted
                        && eqIds.Contains(l.EquipmentId)
                        && l.StartAt < rangeEndExclusive
                        && (l.EndAt == null || l.EndAt > rangeStart))
            .ToListAsync(ct);

        var logsByEquip = downtimeLogs.GroupBy(l => l.EquipmentId).ToDictionary(g => g.Key, g => g.ToList());

        // 严格对账有效未冲回完工报工（ActionType == "complete" && !IsReversed）
        var activeReports = await db.Queryable<MesReport>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.ActionType == MesReportActionTypes.Complete
                        && !r.IsReversed
                        && r.OccurredAt >= rangeStart
                        && r.OccurredAt < rangeEndExclusive)
            .ToListAsync(ct);

        var reportsByWc = activeReports
            .Where(r => r.WorkCenterId is > 0)
            .GroupBy(r => r.WorkCenterId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var items = new List<EquipmentOeeItemDto>(equipments.Count);
        var distinctTargetWcIds = new HashSet<long>();
        var allDowntimeEntries = new List<(string ReasonCode, string ReasonName, decimal Minutes)>();

        foreach (var eq in equipments)
        {
            MesWorkCenter? wc = null;
            if (eq.WorkCenterId.HasValue && wcById.TryGetValue(eq.WorkCenterId.Value, out var w1))
            {
                wc = w1;
            }
            else if (wcByEquipId.TryGetValue(eq.Id, out var w2))
            {
                wc = w2;
            }

            if (wc is not null)
            {
                distinctTargetWcIds.Add(wc.Id);
            }

            var plannedMinutes = ComputePlannedMinutes(wc, shiftsByWc, startDate, endDate);
            var eqLogs = logsByEquip.GetValueOrDefault(eq.Id, []);
            var eqDowntimes = ExtractDowntimes(eqLogs, rangeStart, rangeEndExclusive, effectiveNow);
            allDowntimeEntries.AddRange(eqDowntimes);

            var downtimeMinutes = Math.Round(eqDowntimes.Sum(d => d.Minutes), 2, MidpointRounding.AwayFromZero);
            var operatingMinutes = Math.Max(0m, Math.Round(plannedMinutes - downtimeMinutes, 2, MidpointRounding.AwayFromZero));

            var eqReports = wc is not null ? reportsByWc.GetValueOrDefault(wc.Id, []) : [];
            var reportedWorkMinutes = Math.Round(eqReports.Sum(r => r.WorkMinutes), 2, MidpointRounding.AwayFromZero);
            var goodQty = Math.Round(eqReports.Sum(r => r.GoodQty), 6, MidpointRounding.AwayFromZero);
            var ngQty = Math.Round(eqReports.Sum(r => r.NgQty), 6, MidpointRounding.AwayFromZero);
            var scrapQty = Math.Round(eqReports.Sum(r => r.ScrapQty), 6, MidpointRounding.AwayFromZero);
            var totalOutputQty = goodQty + ngQty + scrapQty;

            var (avail, perf, qual, oee) = ComputeOeeFactors(
                plannedMinutes,
                operatingMinutes,
                reportedWorkMinutes,
                goodQty,
                totalOutputQty);

            items.Add(new EquipmentOeeItemDto
            {
                EquipmentId = eq.Id,
                EquipmentCode = eq.EquipmentCode,
                EquipmentName = eq.EquipmentName,
                Status = eq.Status,
                WorkCenterId = wc?.Id ?? eq.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                PlannedMinutes = plannedMinutes,
                DowntimeMinutes = downtimeMinutes,
                OperatingMinutes = operatingMinutes,
                ReportedWorkMinutes = reportedWorkMinutes,
                GoodQty = goodQty,
                NgQty = ngQty,
                ScrapQty = scrapQty,
                TotalOutputQty = totalOutputQty,
                Availability = avail,
                PerformanceRate = perf,
                QualityRate = qual,
                Oee = oee,
                AvailabilityPct = ToPct(avail),
                PerformanceRatePct = ToPct(perf),
                QualityRatePct = ToPct(qual),
                OeePct = ToPct(oee),
                DowntimeByReason = GroupDowntimeReasons(eqDowntimes, downtimeMinutes)
            });
        }

        // 汇总层对同一工作中心的 MesReport 按单去重，防止多台设备绑定同工作中心时重复累加产量/工时
        var totalPlanned = Math.Round(items.Sum(i => i.PlannedMinutes), 2, MidpointRounding.AwayFromZero);
        var totalDowntime = Math.Round(items.Sum(i => i.DowntimeMinutes), 2, MidpointRounding.AwayFromZero);
        var totalOperating = Math.Max(0m, Math.Round(totalPlanned - totalDowntime, 2, MidpointRounding.AwayFromZero));

        var matchedReports = activeReports
            .Where(r => r.WorkCenterId.HasValue && distinctTargetWcIds.Contains(r.WorkCenterId.Value))
            .ToList();

        var totalWorkMinutes = Math.Round(matchedReports.Sum(r => r.WorkMinutes), 2, MidpointRounding.AwayFromZero);
        var totalGood = Math.Round(matchedReports.Sum(r => r.GoodQty), 6, MidpointRounding.AwayFromZero);
        var totalNg = Math.Round(matchedReports.Sum(r => r.NgQty), 6, MidpointRounding.AwayFromZero);
        var totalScrap = Math.Round(matchedReports.Sum(r => r.ScrapQty), 6, MidpointRounding.AwayFromZero);
        var totalOutput = totalGood + totalNg + totalScrap;

        var (totAvail, totPerf, totQual, totOee) = ComputeOeeFactors(
            totalPlanned,
            totalOperating,
            totalWorkMinutes,
            totalGood,
            totalOutput);

        return new MesOeeOverviewDto
        {
            StartDate = startDate,
            EndDate = endDate,
            EquipmentCount = items.Count,
            PlannedMinutes = totalPlanned,
            DowntimeMinutes = totalDowntime,
            OperatingMinutes = totalOperating,
            ReportedWorkMinutes = totalWorkMinutes,
            GoodQty = totalGood,
            NgQty = totalNg,
            ScrapQty = totalScrap,
            TotalOutputQty = totalOutput,
            Availability = totAvail,
            PerformanceRate = totPerf,
            QualityRate = totQual,
            Oee = totOee,
            AvailabilityPct = ToPct(totAvail),
            PerformanceRatePct = ToPct(totPerf),
            QualityRatePct = ToPct(totQual),
            OeePct = ToPct(totOee),
            DowntimeByReason = GroupDowntimeReasons(allDowntimeEntries, totalDowntime),
            Items = items
        };
    }

    private static decimal ComputePlannedMinutes(
        MesWorkCenter? wc,
        IReadOnlyDictionary<long, List<MesShiftCalendar>> shiftsByWc,
        DateTime startDate,
        DateTime endDate)
    {
        var dayCount = (endDate - startDate).Days + 1;
        if (wc is not null && shiftsByWc.TryGetValue(wc.Id, out var wcShifts) && wcShifts.Count > 0)
        {
            decimal totalShiftMinutes = 0m;
            for (var d = startDate; d <= endDate; d = d.AddDays(1))
            {
                var isoDay = d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;
                foreach (var shift in wcShifts)
                {
                    if (MatchesWorkDay(shift.WorkDays, isoDay))
                    {
                        totalShiftMinutes += shift.WorkMinutes;
                    }
                }
            }
            if (totalShiftMinutes > 0m)
            {
                return Math.Round(totalShiftMinutes, 2, MidpointRounding.AwayFromZero);
            }
        }

        var dailyHours = wc is not null && wc.DailyCapacityHours > 0m ? wc.DailyCapacityHours : 8m;
        return Math.Round(dayCount * dailyHours * 60m, 2, MidpointRounding.AwayFromZero);
    }

    private static bool MatchesWorkDay(string? workDays, int isoDay)
    {
        if (string.IsNullOrWhiteSpace(workDays))
            return true;

        var target = isoDay.ToString(CultureInfo.InvariantCulture);
        foreach (var token in workDays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(token, target, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static List<(string ReasonCode, string ReasonName, decimal Minutes)> ExtractDowntimes(
        IReadOnlyList<MesDowntimeLog> logs,
        DateTime rangeStart,
        DateTime rangeEndExclusive,
        DateTime effectiveNow)
    {
        var list = new List<(string, string, decimal)>(logs.Count);
        foreach (var log in logs)
        {
            var effectiveEnd = log.EndAt ?? effectiveNow;
            if (log.StartAt >= rangeStart && log.EndAt.HasValue && log.EndAt.Value <= rangeEndExclusive && log.DurationMinutes > 0m)
            {
                list.Add((log.ReasonCode, log.ReasonName, log.DurationMinutes));
                continue;
            }

            var overlapStart = log.StartAt > rangeStart ? log.StartAt : rangeStart;
            var overlapEnd = effectiveEnd < rangeEndExclusive ? effectiveEnd : rangeEndExclusive;
            if (overlapEnd <= overlapStart)
                continue;

            var mins = Math.Round((decimal)(overlapEnd - overlapStart).TotalMinutes, 2, MidpointRounding.AwayFromZero);
            if (mins > 0m)
            {
                list.Add((log.ReasonCode, log.ReasonName, mins));
            }
        }
        return list;
    }

    private static (decimal Availability, decimal PerformanceRate, decimal QualityRate, decimal Oee) ComputeOeeFactors(
        decimal plannedMinutes,
        decimal operatingMinutes,
        decimal reportedWorkMinutes,
        decimal goodQty,
        decimal totalOutputQty)
    {
        var availability = plannedMinutes > 0m
            ? Math.Clamp(Math.Round(operatingMinutes / plannedMinutes, 4, MidpointRounding.AwayFromZero), 0m, 1m)
            : 0m;

        var performanceRate = operatingMinutes > 0m && reportedWorkMinutes > 0m
            ? Math.Clamp(Math.Round(reportedWorkMinutes / operatingMinutes, 4, MidpointRounding.AwayFromZero), 0m, 1m)
            : 0m;

        var qualityRate = totalOutputQty > 0m
            ? Math.Clamp(Math.Round(goodQty / totalOutputQty, 4, MidpointRounding.AwayFromZero), 0m, 1m)
            : 0m;

        var oee = Math.Round(availability * performanceRate * qualityRate, 4, MidpointRounding.AwayFromZero);
        return (availability, performanceRate, qualityRate, oee);
    }

    private static decimal ToPct(decimal ratio)
        => Math.Round(ratio * 100m, 2, MidpointRounding.AwayFromZero);

    private static IReadOnlyList<OeeDowntimeReasonDto> GroupDowntimeReasons(
        IReadOnlyList<(string ReasonCode, string ReasonName, decimal Minutes)> entries,
        decimal totalMinutes)
    {
        if (entries.Count == 0)
            return [];

        return entries
            .GroupBy(e => e.ReasonCode, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var mins = Math.Round(g.Sum(x => x.Minutes), 2, MidpointRounding.AwayFromZero);
                var ratio = totalMinutes > 0m
                    ? Math.Round(mins / totalMinutes, 4, MidpointRounding.AwayFromZero)
                    : 0m;
                return new OeeDowntimeReasonDto
                {
                    ReasonCode = g.Key,
                    ReasonName = g.First().ReasonName,
                    Minutes = mins,
                    Count = g.Count(),
                    Ratio = ratio
                };
            })
            .OrderByDescending(x => x.Minutes)
            .ToList();
    }
}
