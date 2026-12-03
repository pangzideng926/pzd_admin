using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// 供应商质量绩效计算、评级预警与准入暂停服务实现（S8 B8-03）。
/// </summary>
public sealed class SupplierQualityService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDbLockManager dbLockManager,
    IParamResolver paramResolver,
    TimeProvider? timeProvider = null) : ISupplierQualityService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;
    private long ResolveUserId() => currentUser.UserId ?? throw new UnauthorizedAccessException("未识别当前登录用户");

    public async Task<PagedResult<SupplierQualityDto>> GetPageAsync(SupplierQualityQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;
        var period = string.IsNullOrWhiteSpace(query.Period) ? null : query.Period.Trim();
        var grade = string.IsNullOrWhiteSpace(query.Grade) ? null : query.Grade.Trim().ToUpperInvariant();
        var keyword = query.Keyword?.Trim();

        List<long>? matchedPartnerIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            matchedPartnerIds = await db.Queryable<MdPartner>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && (p.Code.Contains(keyword) || p.Name.Contains(keyword)))
                .Select(p => p.Id)
                .ToListAsync(ct);
        }

        var sugarQuery = db.Queryable<QmSupplierQualitySnapshot>()
            .Where(s => s.TenantId == tenantId && !s.IsDeleted)
            .WhereIF(!string.IsNullOrEmpty(period), s => s.Period == period)
            .WhereIF(query.PartnerId is > 0, s => s.PartnerId == query.PartnerId!.Value)
            .WhereIF(!string.IsNullOrEmpty(grade), s => s.Grade == grade)
            .WhereIF(query.WarningOnly == true, s => s.WarningFlag)
            .WhereIF(query.SuspendedOnly == true, s => s.QualificationSuspended)
            .WhereIF(!string.IsNullOrEmpty(keyword), s =>
                s.Period.Contains(keyword!)
                || (matchedPartnerIds != null && matchedPartnerIds.Contains(s.PartnerId)))
            .OrderByDescending(s => s.CalculatedAt)
            .OrderByDescending(s => s.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(page, pageSize, total, ct);
        var items = await MapDtosAsync(rows, ct);

        return new PagedResult<SupplierQualityDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<SupplierQualityDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var entity = await db.Queryable<QmSupplierQualitySnapshot>()
            .Where(s => s.Id == id && s.TenantId == tenantId && !s.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException($"供应商质量绩效记录 {id} 不存在", 404, 404);

        return (await MapDtosAsync([entity], ct))[0];
    }

    public async Task<List<SupplierQualityDto>> CalculateAsync(CalculateSupplierQualityRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PeriodEnd < request.PeriodStart)
            throw new BizException("统计结束时间不能早于开始时间", 422, 422);

        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var start = request.PeriodStart;
        var end = request.PeriodEnd.TimeOfDay == TimeSpan.Zero
            ? request.PeriodEnd.Date.AddDays(1).AddTicks(-1)
            : request.PeriodEnd;

        var period = string.IsNullOrWhiteSpace(request.Period)
            ? $"{start:yyyy-MM-dd}~{end:yyyy-MM-dd}"
            : request.Period.Trim();

        // 查询周期内已审核/已关闭 IQC 来料检验单
        var iqcHeaders = await db.Queryable<WmsPurIqcHeader>()
            .Where(h => h.TenantId == tenantId
                     && !h.IsDeleted
                     && h.PartnerId != null
                     && h.PartnerId > 0
                     && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
            .WhereIF(request.PartnerId is > 0, h => h.PartnerId == request.PartnerId!.Value)
            .ToListAsync(ct);

        var inRangeHeaders = iqcHeaders
            .Where(h =>
            {
                var d = h.InspectDate ?? h.AuditedAt ?? h.CreatedAt;
                return d >= start && d <= end;
            })
            .ToList();

        var headerMap = inRangeHeaders.ToDictionary(h => h.Id);
        var iqcLines = headerMap.Count == 0
            ? new List<WmsPurIqcLine>()
            : await db.Queryable<WmsPurIqcLine>()
                .Where(l => headerMap.Keys.Contains(l.HeaderId) && l.TenantId == tenantId && !l.IsDeleted)
                .ToListAsync(ct);

        // 查询周期内 NC 质量异常单
        var ncs = await db.Queryable<QmNonconformance>()
            .Where(n => n.TenantId == tenantId
                     && !n.IsDeleted
                     && n.PartnerId != null
                     && n.PartnerId > 0
                     && n.CreatedAt >= start
                     && n.CreatedAt <= end)
            .WhereIF(request.PartnerId is > 0, n => n.PartnerId == request.PartnerId!.Value)
            .ToListAsync(ct);

        // 确定需要评估的供应商列表
        var targetPartnerIds = new HashSet<long>();
        if (request.PartnerId is > 0)
        {
            var exists = await db.Queryable<MdPartner>()
                .AnyAsync(p => p.Id == request.PartnerId.Value && p.TenantId == tenantId && !p.IsDeleted, ct);
            if (!exists)
                throw new BizException($"往来单位 {request.PartnerId.Value} 不存在", 404, 404);
            targetPartnerIds.Add(request.PartnerId.Value);
        }
        else
        {
            var activeSuppliers = await db.Queryable<MdPartner>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.IsSupplier && p.Status == MasterDataStatus.Enabled)
                .Select(p => p.Id)
                .ToListAsync(ct);

            foreach (var pid in activeSuppliers) targetPartnerIds.Add(pid);
            foreach (var h in inRangeHeaders) if (h.PartnerId is > 0) targetPartnerIds.Add(h.PartnerId.Value);
            foreach (var nc in ncs) if (nc.PartnerId is > 0) targetPartnerIds.Add(nc.PartnerId.Value);
        }

        if (targetPartnerIds.Count == 0)
            return [];

        var linesByPartner = iqcLines
            .GroupBy(l => headerMap[l.HeaderId].PartnerId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var ncsByPartner = ncs
            .GroupBy(n => n.PartnerId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var savedSnapshots = new List<QmSupplierQualitySnapshot>(targetPartnerIds.Count);

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var existingPeriodSnapshots = (await db.Queryable<QmSupplierQualitySnapshot>()
                    .Where(s => s.TenantId == tenantId && !s.IsDeleted && s.Period == period && targetPartnerIds.Contains(s.PartnerId))
                    .ToListAsync(ct))
                .ToDictionary(s => s.PartnerId);

            // 获取供应商最近一条准入暂停状态，避免重算周期覆盖手工暂停标志
            var allPartnerSnapshots = await db.Queryable<QmSupplierQualitySnapshot>()
                .Where(s => s.TenantId == tenantId && !s.IsDeleted && targetPartnerIds.Contains(s.PartnerId))
                .OrderByDescending(s => s.CalculatedAt)
                .OrderByDescending(s => s.Id)
                .ToListAsync(ct);
            var latestSuspensionByPartner = allPartnerSnapshots
                .GroupBy(s => s.PartnerId)
                .ToDictionary(g => g.Key, g => g.First());

            foreach (var partnerId in targetPartnerIds.OrderBy(id => id))
            {
                linesByPartner.TryGetValue(partnerId, out var pLines);
                pLines ??= [];
                ncsByPartner.TryGetValue(partnerId, out var pNcs);
                pNcs ??= [];

                var totalLots = pLines.Count;
                var passedLots = pLines.Count(l =>
                    l.UnqualifiedQty <= 0m
                    && !string.Equals(l.Conclusion, PurchaseIqcConclusions.Unqualified, StringComparison.OrdinalIgnoreCase));
                var rejectedLots = totalLots - passedLots;

                var totalInspectQty = pLines.Sum(l => l.InspectQty > 0m ? l.InspectQty : l.QualifiedQty + l.UnqualifiedQty);
                var qualifiedQty = pLines.Sum(l => l.QualifiedQty);
                var unqualifiedQty = pLines.Sum(l => l.UnqualifiedQty);

                var lotPassRate = totalLots > 0
                    ? Math.Round(passedLots * 100m / totalLots, 4, MidpointRounding.AwayFromZero)
                    : (pNcs.Count == 0 ? 100m : 0m);
                var lotRejectRate = totalLots > 0
                    ? Math.Round(rejectedLots * 100m / totalLots, 4, MidpointRounding.AwayFromZero)
                    : 0m;

                var ncCount = pNcs.Count;
                var criticalNcCount = pNcs.Count(n => string.Equals(n.Severity, QmsNcSeverities.Critical, StringComparison.OrdinalIgnoreCase));
                var majorNcCount = pNcs.Count(n => string.Equals(n.Severity, QmsNcSeverities.Major, StringComparison.OrdinalIgnoreCase));
                var minorNcCount = pNcs.Count(n => string.Equals(n.Severity, QmsNcSeverities.Minor, StringComparison.OrdinalIgnoreCase));

                // 百分制扣分绩效公式：100 - 批退率*0.4 - 严重NC*15 - 一般NC*5 - 轻微NC*2
                var scoreRaw = 100m
                    - (lotRejectRate * 0.4m)
                    - (criticalNcCount * 15m)
                    - (majorNcCount * 5m)
                    - (minorNcCount * 2m);
                var score = Math.Max(0m, Math.Min(100m, Math.Round(scoreRaw, 2, MidpointRounding.AwayFromZero)));
                var grade = QmsSupplierGrades.ResolveGrade(score);

                var paramCtx = new ParamResolveContext(PartnerId: partnerId);
                var warningScoreThreshold = await ResolveDecimalParamAsync(
                    QmsClosedLoopParamKeys.SupplierWarningScoreThreshold, 70m, paramCtx, ct);
                var rejectRateThreshold = await ResolveDecimalParamAsync(
                    QmsClosedLoopParamKeys.SupplierRejectRateWarningThreshold, 10m, paramCtx, ct);

                var warningFlag = score < warningScoreThreshold
                    || lotRejectRate > rejectRateThreshold
                    || criticalNcCount > 0;

                if (existingPeriodSnapshots.TryGetValue(partnerId, out var existing))
                {
                    existing.PeriodStart = start;
                    existing.PeriodEnd = end;
                    existing.TotalLots = totalLots;
                    existing.PassedLots = passedLots;
                    existing.RejectedLots = rejectedLots;
                    existing.TotalInspectQty = Math.Round(totalInspectQty, 6, MidpointRounding.AwayFromZero);
                    existing.QualifiedQty = Math.Round(qualifiedQty, 6, MidpointRounding.AwayFromZero);
                    existing.UnqualifiedQty = Math.Round(unqualifiedQty, 6, MidpointRounding.AwayFromZero);
                    existing.LotPassRate = lotPassRate;
                    existing.LotRejectRate = lotRejectRate;
                    existing.NcCount = ncCount;
                    existing.CriticalNcCount = criticalNcCount;
                    existing.Score = score;
                    existing.Grade = grade;
                    existing.WarningFlag = warningFlag;
                    existing.CalculatedAt = now;
                    existing.UpdatedBy = userId;
                    existing.UpdatedAt = now;

                    await db.Updateable(existing).ExecuteCommandAsync(ct);
                    savedSnapshots.Add(existing);
                }
                else
                {
                    latestSuspensionByPartner.TryGetValue(partnerId, out var prev);
                    var snapshot = new QmSupplierQualitySnapshot
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        PartnerId = partnerId,
                        Period = period,
                        PeriodStart = start,
                        PeriodEnd = end,
                        TotalLots = totalLots,
                        PassedLots = passedLots,
                        RejectedLots = rejectedLots,
                        TotalInspectQty = Math.Round(totalInspectQty, 6, MidpointRounding.AwayFromZero),
                        QualifiedQty = Math.Round(qualifiedQty, 6, MidpointRounding.AwayFromZero),
                        UnqualifiedQty = Math.Round(unqualifiedQty, 6, MidpointRounding.AwayFromZero),
                        LotPassRate = lotPassRate,
                        LotRejectRate = lotRejectRate,
                        NcCount = ncCount,
                        CriticalNcCount = criticalNcCount,
                        Score = score,
                        Grade = grade,
                        WarningFlag = warningFlag,
                        QualificationSuspended = prev?.QualificationSuspended ?? false,
                        SuspendReason = prev?.QualificationSuspended == true ? prev.SuspendReason : null,
                        CalculatedAt = now
                    };

                    await db.Insertable(snapshot).ExecuteCommandAsync(ct);
                    savedSnapshots.Add(snapshot);
                }
            }
        }, ct);

        return await MapDtosAsync(savedSnapshots, ct);
    }

    public async Task<SupplierQualityDto> ToggleSuspensionAsync(long id, ToggleSupplierSuspensionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        QmSupplierQualitySnapshot target = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_supplier_quality", [id], ct);
            target = await db.Queryable<QmSupplierQualitySnapshot>()
                .Where(s => s.Id == id && s.TenantId == tenantId && !s.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"供应商质量绩效记录 {id} 不存在", 404, 404);

            var reason = request.Suspended
                ? (string.IsNullOrWhiteSpace(request.Reason) ? "质量绩效未达标，暂停供货准入" : request.Reason.Trim())
                : (string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim());

            await db.Updateable<QmSupplierQualitySnapshot>()
                .SetColumns(s => new QmSupplierQualitySnapshot
                {
                    QualificationSuspended = request.Suspended,
                    SuspendReason = reason,
                    UpdatedBy = userId,
                    UpdatedAt = now
                })
                .Where(s => s.TenantId == tenantId && s.PartnerId == target.PartnerId && !s.IsDeleted)
                .ExecuteCommandAsync(ct);

            target.QualificationSuspended = request.Suspended;
            target.SuspendReason = reason;
            target.UpdatedBy = userId;
            target.UpdatedAt = now;
        }, ct);

        return (await MapDtosAsync([target], ct))[0];
    }

    public async Task<SupplierSuspensionStatusDto> TogglePartnerSuspensionAsync(
        long partnerId,
        ToggleSupplierSuspensionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var partnerExists = await db.Queryable<MdPartner>()
            .AnyAsync(p => p.Id == partnerId && p.TenantId == tenantId && !p.IsDeleted, ct);
        if (!partnerExists)
            throw new BizException($"往来单位 {partnerId} 不存在", 404, 404);

        var reason = request.Suspended
            ? (string.IsNullOrWhiteSpace(request.Reason) ? "质量管控暂停供货准入" : request.Reason.Trim())
            : (string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim());

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var latest = await db.Queryable<QmSupplierQualitySnapshot>()
                .Where(s => s.TenantId == tenantId && s.PartnerId == partnerId && !s.IsDeleted)
                .OrderByDescending(s => s.CalculatedAt)
                .OrderByDescending(s => s.Id)
                .FirstAsync(ct);

            if (latest is not null)
            {
                await db.Updateable<QmSupplierQualitySnapshot>()
                    .SetColumns(s => new QmSupplierQualitySnapshot
                    {
                        QualificationSuspended = request.Suspended,
                        SuspendReason = reason,
                        UpdatedBy = userId,
                        UpdatedAt = now
                    })
                    .Where(s => s.TenantId == tenantId && s.PartnerId == partnerId && !s.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
            else
            {
                var snapshot = new QmSupplierQualitySnapshot
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    PartnerId = partnerId,
                    Period = $"{now:yyyy-MM}",
                    PeriodStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc),
                    PeriodEnd = now,
                    LotPassRate = 100m,
                    LotRejectRate = 0m,
                    Score = 100m,
                    Grade = QmsSupplierGrades.A,
                    WarningFlag = request.Suspended,
                    QualificationSuspended = request.Suspended,
                    SuspendReason = reason,
                    CalculatedAt = now
                };
                await db.Insertable(snapshot).ExecuteCommandAsync(ct);
            }
        }, ct);

        return await GetSuspensionStatusAsync(partnerId, ct);
    }

    public async Task<SupplierSuspensionStatusDto> GetSuspensionStatusAsync(long partnerId, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var latest = await db.Queryable<QmSupplierQualitySnapshot>()
            .Where(s => s.TenantId == tenantId && s.PartnerId == partnerId && !s.IsDeleted)
            .OrderByDescending(s => s.CalculatedAt)
            .OrderByDescending(s => s.Id)
            .FirstAsync(ct);

        return new SupplierSuspensionStatusDto
        {
            PartnerId = partnerId,
            QualificationSuspended = latest?.QualificationSuspended ?? false,
            SuspendReason = latest?.SuspendReason,
            LatestPeriod = latest?.Period,
            LatestGrade = latest?.Grade,
            LatestScore = latest?.Score
        };
    }

    public async Task<bool> IsSupplierSuspendedAsync(long tenantId, long partnerId, CancellationToken ct = default)
    {
        if (tenantId <= 0 || partnerId <= 0)
            return false;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var latest = await db.Queryable<QmSupplierQualitySnapshot>()
                .Where(s => s.TenantId == tenantId && s.PartnerId == partnerId && !s.IsDeleted)
                .OrderByDescending(s => s.CalculatedAt)
                .OrderByDescending(s => s.Id)
                .FirstAsync(ct);

            return latest?.QualificationSuspended ?? false;
        }
    }

    private async Task<decimal> ResolveDecimalParamAsync(string key, decimal fallback, ParamResolveContext ctx, CancellationToken ct)
    {
        try
        {
            var val = await paramResolver.GetAsync<decimal>(key, ctx, ct);
            return val > 0m ? val : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private async Task<List<SupplierQualityDto>> MapDtosAsync(List<QmSupplierQualitySnapshot> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var partnerIds = rows.Select(r => r.PartnerId).Distinct().ToList();
        var partnerMap = (await db.Queryable<MdPartner>()
                .Where(p => partnerIds.Contains(p.Id) && !p.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(p => p.Id);

        return rows.Select(s =>
        {
            partnerMap.TryGetValue(s.PartnerId, out var p);
            return new SupplierQualityDto
            {
                Id = s.Id,
                PartnerId = s.PartnerId,
                PartnerCode = p?.Code,
                PartnerName = p?.Name,
                Period = s.Period,
                PeriodStart = s.PeriodStart,
                PeriodEnd = s.PeriodEnd,
                TotalLots = s.TotalLots,
                PassedLots = s.PassedLots,
                RejectedLots = s.RejectedLots,
                TotalInspectQty = s.TotalInspectQty,
                QualifiedQty = s.QualifiedQty,
                UnqualifiedQty = s.UnqualifiedQty,
                LotPassRate = s.LotPassRate,
                LotRejectRate = s.LotRejectRate,
                NcCount = s.NcCount,
                CriticalNcCount = s.CriticalNcCount,
                Score = s.Score,
                Grade = s.Grade,
                WarningFlag = s.WarningFlag,
                QualificationSuspended = s.QualificationSuspended,
                SuspendReason = s.SuspendReason,
                CalculatedAt = s.CalculatedAt
            };
        }).ToList();
    }
}
