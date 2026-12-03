using System.Data;
using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using Admin.Server.Features.MasterData.Queries;
using MiniExcelLibs;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Services;

/// <summary>
/// BOM 版本审核、替代料管理、多级展开、Excel 导出与 Where-Used 反查服务（S3 B3-01）。
/// </summary>
public sealed class BomService(
    ISqlSugarClient db,
    IBomQueryService bomQueryService,
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null,
    ICurrentTenant? currentTenant = null,
    IDbLockManager? dbLockManager = null,
    TimeProvider? timeProvider = null) : IBomService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<BomDetailDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var bom = await db.Queryable<MdBom>()
            .Where(b => b.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("BOM 不存在", 404, 404);

        return await BuildBomDetailAsync(bom, ct);
    }

    public async Task<BomDetailDto?> GetEffectiveBomAsync(
        long parentMaterialId,
        DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        if (parentMaterialId <= 0)
        {
            throw new BizException("父件物料 ID 无效", 422, 422);
        }

        var bom = await bomQueryService.GetActiveBomByMaterialAsync(parentMaterialId, asOfDate, ct);
        return bom is null ? null : await BuildBomDetailAsync(bom, ct);
    }

    public async Task<BomDetailDto> AuditAsync(long id, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            if (dbLockManager is not null)
            {
                await dbLockManager.LockRowsAsync(db, "md_bom", [id], ct);
            }

            var bom = await db.Queryable<MdBom>()
                .Where(b => b.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 不存在", 404, 404);

            if (bom.DocStatus == MesMasterDocStatus.Audited)
            {
                throw new BizException("BOM 已审核，请勿重复审核", 422, 422);
            }

            if (bom.DocStatus == MesMasterDocStatus.Disabled)
            {
                throw new BizException("已失效的 BOM 不能审核，请创建新版本", 422, 422);
            }

            if (bom.EffectiveTo.HasValue && bom.EffectiveTo.Value.Date < bom.EffectiveDate.Date)
            {
                throw new BizException("BOM 失效日期不能早于生效日期", 422, 422);
            }

            var lines = await db.Queryable<MdBomLine>()
                .Where(l => l.HeaderId == id)
                .ToListAsync(ct);

            if (lines.Count == 0)
            {
                throw new BizException("BOM 至少需要包含一条子件明细才能审核", 422, 422);
            }

            await bomQueryService.ValidateBomByIdNoCycleAsync(id, ct);

            var hasOtherEnabled = await db.Queryable<MdBom>()
                .Where(b => b.ParentMaterialId == bom.ParentMaterialId
                            && b.Id != bom.Id
                            && b.Status == MasterDataStatus.Enabled)
                .AnyAsync(ct);

            var nextStatus = bom.Status == MasterDataStatus.Enabled || !hasOtherEnabled
                ? MasterDataStatus.Enabled
                : MasterDataStatus.Disabled;

            var prevVersion = bom.Version;
            var nextVersion = prevVersion + 1;
            var affected = await db.Updateable<MdBom>()
                .SetColumns(b => b.DocStatus == MesMasterDocStatus.Audited)
                .SetColumns(b => b.Status == nextStatus)
                .SetColumns(b => b.AuditedBy == userId)
                .SetColumns(b => b.AuditedAt == now)
                .SetColumns(b => b.Version == nextVersion)
                .SetColumns(b => b.UpdatedBy == userId)
                .SetColumns(b => b.UpdatedAt == now)
                .Where(b => b.Id == id && b.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<BomDetailDto> UnauditAsync(long id, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            if (dbLockManager is not null)
            {
                await dbLockManager.LockRowsAsync(db, "md_bom", [id], ct);
            }

            var bom = await db.Queryable<MdBom>()
                .Where(b => b.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 不存在", 404, 404);

            if (bom.DocStatus != MesMasterDocStatus.Audited)
            {
                throw new BizException("仅已审核状态的 BOM 允许反审核", 422, 422);
            }

            await referenceGuard.EnsureCanDisableAsync("md_bom", id, ct);

            var prevVersion = bom.Version;
            var nextVersion = prevVersion + 1;
            var affected = await db.Updateable<MdBom>()
                .SetColumns(b => b.DocStatus == MesMasterDocStatus.Draft)
                .SetColumns(b => b.AuditedBy == null)
                .SetColumns(b => b.AuditedAt == null)
                .SetColumns(b => b.Version == nextVersion)
                .SetColumns(b => b.UpdatedBy == userId)
                .SetColumns(b => b.UpdatedAt == now)
                .Where(b => b.Id == id && b.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<BomDetailDto> DisableAsync(long id, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            if (dbLockManager is not null)
            {
                await dbLockManager.LockRowsAsync(db, "md_bom", [id], ct);
            }

            var bom = await db.Queryable<MdBom>()
                .Where(b => b.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 不存在", 404, 404);

            if (bom.DocStatus == MesMasterDocStatus.Disabled)
            {
                throw new BizException("BOM 已停用/失效", 422, 422);
            }

            await referenceGuard.EnsureCanDisableAsync("md_bom", id, ct);

            var prevVersion = bom.Version;
            var nextVersion = prevVersion + 1;
            var affected = await db.Updateable<MdBom>()
                .SetColumns(b => b.DocStatus == MesMasterDocStatus.Disabled)
                .SetColumns(b => b.Status == MasterDataStatus.Disabled)
                .SetColumns(b => b.Version == nextVersion)
                .SetColumns(b => b.UpdatedBy == userId)
                .SetColumns(b => b.UpdatedAt == now)
                .Where(b => b.Id == id && b.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<BomDetailDto> CreateNewVersionAsync(
        long id,
        CreateBomNewVersionRequest? request = null,
        CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var tenantId = ResolveTenantId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        long newBomId = 0;

        await ExecuteInTransactionAsync(async () =>
        {
            var source = await db.Queryable<MdBom>()
                .Where(b => b.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("源 BOM 不存在", 404, 404);

            var existingVersions = (await db.Queryable<MdBom>()
                    .Where(b => b.ParentMaterialId == source.ParentMaterialId)
                    .Select(b => b.BomVersion)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var nextVersion = MasterDataVersionHelper.ResolveNextVersion(
                source.BomVersion,
                existingVersions,
                request?.NewVersion);

            if (string.IsNullOrWhiteSpace(nextVersion) || nextVersion.Length > 32)
            {
                throw new BizException("BOM 版本号无效或超过 32 个字符", 422, 422);
            }

            if (existingVersions.Contains(nextVersion))
            {
                throw new BizException($"BOM 版本 '{nextVersion}' 已存在", 422, 422);
            }

            var effectiveDate = (request?.EffectiveDate ?? now).Date;
            var effectiveTo = request?.EffectiveTo?.Date ?? source.EffectiveTo;
            if (effectiveTo.HasValue && effectiveTo.Value < effectiveDate)
            {
                throw new BizException("BOM 失效日期不能早于生效日期", 422, 422);
            }

            var effectiveTenantId = source.TenantId > 0 ? source.TenantId : tenantId;
            var orgId = source.OrgId > 0 ? source.OrgId : (currentUser?.OrgId ?? 0);
            newBomId = SnowFlakeSingle.Instance.NextId();

            var newBom = new MdBom
            {
                Id = newBomId,
                TenantId = effectiveTenantId,
                OrgId = orgId,
                ParentMaterialId = source.ParentMaterialId,
                BomVersion = nextVersion,
                DocStatus = MesMasterDocStatus.Draft,
                EffectiveDate = effectiveDate,
                EffectiveTo = effectiveTo,
                IsDefault = request?.IsDefault ?? false,
                Status = MasterDataStatus.Disabled,
                AuditedBy = null,
                AuditedAt = null,
                Remark = request?.Remark?.Trim() ?? source.Remark,
                Version = 1,
                Progress = 0,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            };
            await db.Insertable(newBom).ExecuteCommandAsync(ct);

            var sourceLines = await db.Queryable<MdBomLine>()
                .Where(l => l.HeaderId == source.Id)
                .OrderBy(l => l.Sort, OrderByType.Asc)
                .OrderBy(l => l.Id, OrderByType.Asc)
                .ToListAsync(ct);

            var lineIdMap = new Dictionary<long, long>(sourceLines.Count);
            var newLines = new List<MdBomLine>(sourceLines.Count);
            foreach (var line in sourceLines)
            {
                var newLineId = SnowFlakeSingle.Instance.NextId();
                lineIdMap[line.Id] = newLineId;
                newLines.Add(new MdBomLine
                {
                    Id = newLineId,
                    TenantId = effectiveTenantId,
                    OrgId = line.OrgId > 0 ? line.OrgId : orgId,
                    HeaderId = newBomId,
                    Sort = line.Sort,
                    ChildMaterialId = line.ChildMaterialId,
                    Qty = line.Qty,
                    UomId = line.UomId,
                    ScrapRate = line.ScrapRate,
                    IssueMode = line.IssueMode,
                    Remark = line.Remark,
                    Version = 1,
                    Progress = 0,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                });
            }

            if (newLines.Count > 0)
            {
                await db.Insertable(newLines).ExecuteCommandAsync(ct);
            }

            var sourceSubs = await db.Queryable<MdBomSubstitute>()
                .Where(s => s.BomId == source.Id)
                .OrderBy(s => s.Priority, OrderByType.Asc)
                .OrderBy(s => s.Id, OrderByType.Asc)
                .ToListAsync(ct);

            var newSubs = new List<MdBomSubstitute>(sourceSubs.Count);
            foreach (var sub in sourceSubs)
            {
                if (!lineIdMap.TryGetValue(sub.BomLineId, out var newLineId))
                {
                    continue;
                }

                newSubs.Add(new MdBomSubstitute
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = effectiveTenantId,
                    OrgId = sub.OrgId > 0 ? sub.OrgId : orgId,
                    BomId = newBomId,
                    BomLineId = newLineId,
                    SubstituteMaterialId = sub.SubstituteMaterialId,
                    Priority = sub.Priority,
                    Ratio = sub.Ratio,
                    EffectiveFrom = sub.EffectiveFrom,
                    EffectiveTo = sub.EffectiveTo,
                    Status = sub.Status,
                    Remark = sub.Remark,
                    Version = 1,
                    Progress = 0,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                });
            }

            if (newSubs.Count > 0)
            {
                await db.Insertable(newSubs).ExecuteCommandAsync(ct);
            }
        }, ct);

        return await GetByIdAsync(newBomId, ct);
    }

    public async Task<IReadOnlyList<BomSubstituteDto>> GetSubstitutesAsync(
        long bomId,
        long? bomLineId = null,
        CancellationToken ct = default)
    {
        var bom = await db.Queryable<MdBom>()
            .Where(b => b.Id == bomId)
            .FirstAsync(ct)
            ?? throw new BizException("BOM 不存在", 404, 404);

        var lines = await db.Queryable<MdBomLine>()
            .Where(l => l.HeaderId == bom.Id)
            .ToListAsync(ct);
        var lineMap = lines.ToDictionary(l => l.Id);

        var subs = await db.Queryable<MdBomSubstitute>()
            .Where(s => s.BomId == bom.Id)
            .WhereIF(bomLineId.HasValue && bomLineId.Value > 0, s => s.BomLineId == bomLineId!.Value)
            .OrderBy(s => s.Priority, OrderByType.Asc)
            .OrderBy(s => s.Id, OrderByType.Asc)
            .ToListAsync(ct);

        if (subs.Count == 0)
        {
            return [];
        }

        var matIds = subs.Select(s => s.SubstituteMaterialId)
            .Concat(lines.Select(l => l.ChildMaterialId))
            .Distinct()
            .ToList();

        var materialMap = await LoadMaterialMapAsync(matIds, ct);

        return subs.Select(s =>
        {
            lineMap.TryGetValue(s.BomLineId, out var line);
            var childId = line?.ChildMaterialId ?? 0;
            materialMap.TryGetValue(childId, out var childMat);
            materialMap.TryGetValue(s.SubstituteMaterialId, out var subMat);
            return new BomSubstituteDto(
                Id: s.Id,
                BomId: s.BomId,
                BomLineId: s.BomLineId,
                ChildMaterialId: childId,
                ChildMaterialCode: childMat?.Code ?? string.Empty,
                ChildMaterialName: childMat?.Name ?? string.Empty,
                SubstituteMaterialId: s.SubstituteMaterialId,
                SubstituteMaterialCode: subMat?.Code ?? string.Empty,
                SubstituteMaterialName: subMat?.Name ?? string.Empty,
                Priority: s.Priority,
                Ratio: s.Ratio,
                EffectiveFrom: s.EffectiveFrom,
                EffectiveTo: s.EffectiveTo,
                Status: s.Status,
                Remark: s.Remark);
        }).ToList();
    }

    public async Task<BomSubstituteDto> CreateSubstituteAsync(
        long bomId,
        SaveBomSubstituteRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = currentUser?.UserId ?? 0;
        var tenantId = ResolveTenantId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        long subId = 0;

        await ExecuteInTransactionAsync(async () =>
        {
            var (bom, _) = await ValidateSubstituteInputAsync(bomId, excludeSubId: null, request, ct);

            var effectiveTenantId = bom.TenantId > 0 ? bom.TenantId : tenantId;
            var orgId = bom.OrgId > 0 ? bom.OrgId : (currentUser?.OrgId ?? 0);
            subId = SnowFlakeSingle.Instance.NextId();

            var entity = new MdBomSubstitute
            {
                Id = subId,
                TenantId = effectiveTenantId,
                OrgId = orgId,
                BomId = bom.Id,
                BomLineId = request.BomLineId,
                SubstituteMaterialId = request.SubstituteMaterialId,
                Priority = request.Priority,
                Ratio = Math.Round(request.Ratio, 6, MidpointRounding.AwayFromZero),
                EffectiveFrom = request.EffectiveFrom?.Date,
                EffectiveTo = request.EffectiveTo?.Date,
                Status = request.Status,
                Remark = request.Remark?.Trim(),
                Version = 1,
                Progress = 0,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            };
            await db.Insertable(entity).ExecuteCommandAsync(ct);
        }, ct);

        return (await GetSubstitutesAsync(bomId, null, ct)).First(s => s.Id == subId);
    }

    public async Task<BomSubstituteDto> UpdateSubstituteAsync(
        long bomId,
        long subId,
        SaveBomSubstituteRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            var existing = await db.Queryable<MdBomSubstitute>()
                .Where(s => s.Id == subId && s.BomId == bomId)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 替代料记录不存在", 404, 404);

            await ValidateSubstituteInputAsync(bomId, excludeSubId: subId, request, ct);

            var nextVersion = existing.Version + 1;
            var nextRatio = Math.Round(request.Ratio, 6, MidpointRounding.AwayFromZero);
            var effFrom = request.EffectiveFrom?.Date;
            var effTo = request.EffectiveTo?.Date;
            var remark = request.Remark?.Trim();

            await db.Updateable<MdBomSubstitute>()
                .SetColumns(s => s.BomLineId == request.BomLineId)
                .SetColumns(s => s.SubstituteMaterialId == request.SubstituteMaterialId)
                .SetColumns(s => s.Priority == request.Priority)
                .SetColumns(s => s.Ratio == nextRatio)
                .SetColumns(s => s.EffectiveFrom == effFrom)
                .SetColumns(s => s.EffectiveTo == effTo)
                .SetColumns(s => s.Status == request.Status)
                .SetColumns(s => s.Remark == remark)
                .SetColumns(s => s.Version == nextVersion)
                .SetColumns(s => s.UpdatedBy == userId)
                .SetColumns(s => s.UpdatedAt == now)
                .Where(s => s.Id == subId)
                .ExecuteCommandAsync(ct);
        }, ct);

        return (await GetSubstitutesAsync(bomId, null, ct)).First(s => s.Id == subId);
    }

    public async Task DeleteSubstituteAsync(long bomId, long subId, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;

        await ExecuteInTransactionAsync(async () =>
        {
            var bom = await db.Queryable<MdBom>()
                .Where(b => b.Id == bomId)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 不存在", 404, 404);

            EnsureBomEditable(bom, "删除替代料");

            var existing = await db.Queryable<MdBomSubstitute>()
                .Where(s => s.Id == subId && s.BomId == bomId)
                .FirstAsync(ct)
                ?? throw new BizException("BOM 替代料记录不存在", 404, 404);

            await db.SoftDeleteByIdAsync<MdBomSubstitute>(existing.Id, userId);
        }, ct);
    }

    public async Task<BomExplodeResultDto> ExplodeAsync(
        long bomId,
        decimal qty = 1m,
        DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        if (qty <= 0m)
        {
            throw new BizException("BOM 展开数量必须大于 0", 422, 422);
        }

        var rootBom = await db.Queryable<MdBom>()
            .Where(b => b.Id == bomId)
            .FirstAsync(ct)
            ?? throw new BizException("BOM 不存在", 404, 404);

        var targetDate = (asOfDate ?? DateTime.UtcNow).Date;

        // 预加载当前租户全部未删除 BOM、明细行、启用替代料，减少往返查询
        var allBoms = await db.Queryable<MdBom>().ToListAsync(ct);
        var bomById = allBoms.ToDictionary(b => b.Id);

        var activeBomByParent = allBoms
            .Where(b => b.DocStatus != MesMasterDocStatus.Disabled
                        && (b.Status == MasterDataStatus.Enabled || b.DocStatus == MesMasterDocStatus.Audited)
                        && b.EffectiveDate.Date <= targetDate
                        && (!b.EffectiveTo.HasValue || b.EffectiveTo.Value.Date >= targetDate))
            .GroupBy(b => b.ParentMaterialId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(b => b.Status)
                    .ThenByDescending(b => b.DocStatus)
                    .ThenByDescending(b => b.IsDefault)
                    .ThenByDescending(b => b.EffectiveDate)
                    .ThenByDescending(b => b.Id)
                    .First());

        var allLines = await db.Queryable<MdBomLine>()
            .OrderBy(l => l.Sort, OrderByType.Asc)
            .OrderBy(l => l.Id, OrderByType.Asc)
            .ToListAsync(ct);
        var linesByBomId = allLines.GroupBy(l => l.HeaderId).ToDictionary(g => g.Key, g => g.ToList());

        var allSubs = await db.Queryable<MdBomSubstitute>()
            .Where(s => s.Status == MasterDataStatus.Enabled)
            .OrderBy(s => s.Priority, OrderByType.Asc)
            .OrderBy(s => s.Id, OrderByType.Asc)
            .ToListAsync(ct);
        var subsByLineId = allSubs
            .Where(s => (!s.EffectiveFrom.HasValue || s.EffectiveFrom.Value.Date <= targetDate)
                        && (!s.EffectiveTo.HasValue || s.EffectiveTo.Value.Date >= targetDate))
            .GroupBy(s => s.BomLineId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var matIds = new HashSet<long> { rootBom.ParentMaterialId };
        foreach (var l in allLines)
        {
            matIds.Add(l.ChildMaterialId);
        }
        foreach (var s in allSubs)
        {
            matIds.Add(s.SubstituteMaterialId);
        }
        foreach (var b in allBoms)
        {
            matIds.Add(b.ParentMaterialId);
        }

        var uomIds = allLines.Select(l => l.UomId).Where(id => id > 0).Distinct().ToList();
        var materialMap = await LoadMaterialMapAsync(matIds, ct);
        var uomMap = await LoadUomMapAsync(uomIds, ct);

        var explodedItems = new List<BomExplodeItemDto>();
        var pathStack = new List<long> { rootBom.ParentMaterialId };
        var pathSet = new HashSet<long> { rootBom.ParentMaterialId };

        void ExplodeRecursive(MdBom currentBom, decimal parentQty, int level, string pathPrefix)
        {
            if (!linesByBomId.TryGetValue(currentBom.Id, out var currentLines) || currentLines.Count == 0)
            {
                return;
            }

            materialMap.TryGetValue(currentBom.ParentMaterialId, out var parentMat);

            for (var i = 0; i < currentLines.Count; i++)
            {
                var line = currentLines[i];
                var itemPath = string.IsNullOrEmpty(pathPrefix)
                    ? (i + 1).ToString(CultureInfo.InvariantCulture)
                    : $"{pathPrefix}.{i + 1}";

                if (pathSet.Contains(line.ChildMaterialId))
                {
                    var cycleChain = string.Join(
                        " -> ",
                        pathStack.Append(line.ChildMaterialId)
                            .Select(id => materialMap.TryGetValue(id, out var m) ? m.Code : id.ToString(CultureInfo.InvariantCulture)));
                    throw new BizException($"BOM 多级展开检测到循环引用：{cycleChain}", 422, 422);
                }

                var netQty = Math.Round(parentQty * line.Qty, 6, MidpointRounding.AwayFromZero);
                var grossQty = Math.Round(parentQty * line.Qty * (1m + line.ScrapRate), 6, MidpointRounding.AwayFromZero);

                materialMap.TryGetValue(line.ChildMaterialId, out var childMat);
                uomMap.TryGetValue(line.UomId, out var uom);

                MdBom? childBom = null;
                var hasChildBom = activeBomByParent.TryGetValue(line.ChildMaterialId, out childBom)
                                  && linesByBomId.TryGetValue(childBom.Id, out var childLines)
                                  && childLines.Count > 0;

                var lineSubs = subsByLineId.TryGetValue(line.Id, out var rawSubs)
                    ? rawSubs.Select(s =>
                    {
                        materialMap.TryGetValue(s.SubstituteMaterialId, out var subMat);
                        return new BomExplodeSubstituteDto(
                            Id: s.Id,
                            SubstituteMaterialId: s.SubstituteMaterialId,
                            SubstituteMaterialCode: subMat?.Code ?? string.Empty,
                            SubstituteMaterialName: subMat?.Name ?? string.Empty,
                            Priority: s.Priority,
                            Ratio: s.Ratio,
                            SubstituteQty: Math.Round(grossQty * s.Ratio, 6, MidpointRounding.AwayFromZero),
                            EffectiveFrom: s.EffectiveFrom,
                            EffectiveTo: s.EffectiveTo);
                    }).ToList()
                    : [];

                explodedItems.Add(new BomExplodeItemDto(
                    Level: level,
                    Path: itemPath,
                    BomId: currentBom.Id,
                    LineId: line.Id,
                    ParentMaterialId: currentBom.ParentMaterialId,
                    ParentMaterialCode: parentMat?.Code ?? string.Empty,
                    ParentMaterialName: parentMat?.Name ?? string.Empty,
                    ChildMaterialId: line.ChildMaterialId,
                    ChildMaterialCode: childMat?.Code ?? string.Empty,
                    ChildMaterialName: childMat?.Name ?? string.Empty,
                    UomId: line.UomId,
                    UomCode: uom?.Code ?? string.Empty,
                    UomName: uom?.Name ?? string.Empty,
                    UnitQty: line.Qty,
                    ScrapRate: line.ScrapRate,
                    IssueMode: line.IssueMode,
                    NetQty: netQty,
                    GrossQty: grossQty,
                    HasChildBom: hasChildBom,
                    ChildBomId: hasChildBom ? childBom!.Id : null,
                    Substitutes: lineSubs));

                if (hasChildBom && childBom is not null)
                {
                    pathSet.Add(line.ChildMaterialId);
                    pathStack.Add(line.ChildMaterialId);
                    ExplodeRecursive(childBom, grossQty, level + 1, itemPath);
                    pathStack.RemoveAt(pathStack.Count - 1);
                    pathSet.Remove(line.ChildMaterialId);
                }
            }
        }

        ExplodeRecursive(rootBom, qty, level: 1, pathPrefix: string.Empty);

        var summary = explodedItems
            .Where(x => !x.HasChildBom)
            .GroupBy(x => new { x.ChildMaterialId, x.ChildMaterialCode, x.ChildMaterialName, x.UomId, x.UomCode, x.UomName })
            .OrderBy(g => g.Key.ChildMaterialCode, StringComparer.Ordinal)
            .Select(g => new BomExplodeSummaryDto(
                MaterialId: g.Key.ChildMaterialId,
                MaterialCode: g.Key.ChildMaterialCode,
                MaterialName: g.Key.ChildMaterialName,
                UomId: g.Key.UomId,
                UomCode: g.Key.UomCode,
                UomName: g.Key.UomName,
                TotalNetQty: g.Sum(x => x.NetQty),
                TotalGrossQty: g.Sum(x => x.GrossQty)))
            .ToList();

        materialMap.TryGetValue(rootBom.ParentMaterialId, out var rootMat);

        return new BomExplodeResultDto(
            BomId: rootBom.Id,
            BomVersion: rootBom.BomVersion,
            DocStatus: rootBom.DocStatus,
            ParentMaterialId: rootBom.ParentMaterialId,
            ParentMaterialCode: rootMat?.Code ?? string.Empty,
            ParentMaterialName: rootMat?.Name ?? string.Empty,
            RequestQty: qty,
            AsOfDate: targetDate,
            Items: explodedItems,
            Summary: summary);
    }

    public async Task<(byte[] Content, string FileName)> ExportExplodeExcelAsync(
        long bomId,
        decimal qty = 1m,
        DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        var result = await ExplodeAsync(bomId, qty, asOfDate, ct);

        using var dt = new DataTable("BOM展开");
        dt.Columns.Add("层级");
        dt.Columns.Add("路径");
        dt.Columns.Add("父件编码");
        dt.Columns.Add("子件编码");
        dt.Columns.Add("子件名称");
        dt.Columns.Add("单位用量");
        dt.Columns.Add("损耗率");
        dt.Columns.Add("净需求");
        dt.Columns.Add("毛需求");
        dt.Columns.Add("计量单位");
        dt.Columns.Add("发料方式");
        dt.Columns.Add("替代料");

        foreach (var item in result.Items)
        {
            var subText = item.Substitutes.Count == 0
                ? string.Empty
                : string.Join("; ", item.Substitutes.Select(s => $"{s.SubstituteMaterialCode}(P{s.Priority}*{s.Ratio:0.####}={s.SubstituteQty:0.####})"));

            dt.Rows.Add(
                item.Level,
                item.Path,
                item.ParentMaterialCode,
                item.ChildMaterialCode,
                item.ChildMaterialName,
                item.UnitQty,
                item.ScrapRate,
                item.NetQty,
                item.GrossQty,
                item.UomName,
                item.IssueMode,
                subText);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, dt);
        var safeCode = string.IsNullOrWhiteSpace(result.ParentMaterialCode)
            ? result.ParentMaterialId.ToString(CultureInfo.InvariantCulture)
            : result.ParentMaterialCode;
        var fileName = $"bom-explode-{safeCode}-{result.BomVersion}.xlsx";
        return (ms.ToArray(), fileName);
    }

    public async Task<IReadOnlyList<BomWhereUsedItemDto>> WhereUsedAsync(
        long materialId,
        bool includeSubstitutes = true,
        CancellationToken ct = default)
    {
        if (materialId <= 0)
        {
            throw new BizException("物料 ID 无效", 422, 422);
        }

        _ = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == materialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        var allBoms = await db.Queryable<MdBom>().ToListAsync(ct);
        var bomById = allBoms.ToDictionary(b => b.Id);

        var allLines = await db.Queryable<MdBomLine>().ToListAsync(ct);
        var lineById = allLines.ToDictionary(l => l.Id);
        var linesByChild = allLines.GroupBy(l => l.ChildMaterialId).ToDictionary(g => g.Key, g => g.ToList());

        var subsBySubMat = includeSubstitutes
            ? (await db.Queryable<MdBomSubstitute>()
                    .Where(s => s.Status == MasterDataStatus.Enabled)
                    .ToListAsync(ct))
                .GroupBy(s => s.SubstituteMaterialId)
                .ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<long, List<MdBomSubstitute>>();

        var matIds = new HashSet<long> { materialId };
        foreach (var b in allBoms) matIds.Add(b.ParentMaterialId);
        foreach (var l in allLines) matIds.Add(l.ChildMaterialId);
        var materialMap = await LoadMaterialMapAsync(matIds, ct);

        var results = new List<BomWhereUsedItemDto>();
        var queue = new Queue<(long TargetMaterialId, int Level, HashSet<long> Path)>();
        queue.Enqueue((materialId, 1, [materialId]));

        while (queue.Count > 0)
        {
            var (targetId, level, path) = queue.Dequeue();

            if (linesByChild.TryGetValue(targetId, out var directLines))
            {
                foreach (var line in directLines)
                {
                    if (!bomById.TryGetValue(line.HeaderId, out var bom))
                        continue;

                    materialMap.TryGetValue(bom.ParentMaterialId, out var parentMat);
                    materialMap.TryGetValue(line.ChildMaterialId, out var childMat);

                    results.Add(new BomWhereUsedItemDto(
                        Level: level,
                        BomId: bom.Id,
                        BomVersion: bom.BomVersion,
                        DocStatus: bom.DocStatus,
                        Status: bom.Status,
                        ParentMaterialId: bom.ParentMaterialId,
                        ParentMaterialCode: parentMat?.Code ?? string.Empty,
                        ParentMaterialName: parentMat?.Name ?? string.Empty,
                        BomLineId: line.Id,
                        UsageType: "main",
                        ChildMaterialId: line.ChildMaterialId,
                        ChildMaterialCode: childMat?.Code ?? string.Empty,
                        ChildMaterialName: childMat?.Name ?? string.Empty,
                        Qty: line.Qty,
                        ScrapRate: line.ScrapRate,
                        IssueMode: line.IssueMode,
                        SubstitutePriority: null,
                        SubstituteRatio: null));

                    if (!path.Contains(bom.ParentMaterialId))
                    {
                        var nextPath = new HashSet<long>(path) { bom.ParentMaterialId };
                        queue.Enqueue((bom.ParentMaterialId, level + 1, nextPath));
                    }
                }
            }

            if (includeSubstitutes && subsBySubMat.TryGetValue(targetId, out var subRows))
            {
                foreach (var sub in subRows)
                {
                    if (!lineById.TryGetValue(sub.BomLineId, out var line)
                        || !bomById.TryGetValue(sub.BomId, out var bom))
                    {
                        continue;
                    }

                    materialMap.TryGetValue(bom.ParentMaterialId, out var parentMat);
                    materialMap.TryGetValue(line.ChildMaterialId, out var mainChildMat);

                    results.Add(new BomWhereUsedItemDto(
                        Level: level,
                        BomId: bom.Id,
                        BomVersion: bom.BomVersion,
                        DocStatus: bom.DocStatus,
                        Status: bom.Status,
                        ParentMaterialId: bom.ParentMaterialId,
                        ParentMaterialCode: parentMat?.Code ?? string.Empty,
                        ParentMaterialName: parentMat?.Name ?? string.Empty,
                        BomLineId: line.Id,
                        UsageType: "substitute",
                        ChildMaterialId: line.ChildMaterialId,
                        ChildMaterialCode: mainChildMat?.Code ?? string.Empty,
                        ChildMaterialName: mainChildMat?.Name ?? string.Empty,
                        Qty: line.Qty,
                        ScrapRate: line.ScrapRate,
                        IssueMode: line.IssueMode,
                        SubstitutePriority: sub.Priority,
                        SubstituteRatio: sub.Ratio));

                    if (!path.Contains(bom.ParentMaterialId))
                    {
                        var nextPath = new HashSet<long>(path) { bom.ParentMaterialId };
                        queue.Enqueue((bom.ParentMaterialId, level + 1, nextPath));
                    }
                }
            }
        }

        return results
            .OrderBy(r => r.Level)
            .ThenBy(r => r.ParentMaterialCode, StringComparer.Ordinal)
            .ThenBy(r => r.BomVersion, StringComparer.Ordinal)
            .ThenBy(r => r.UsageType, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<(MdBom Bom, MdBomLine Line)> ValidateSubstituteInputAsync(
        long bomId,
        long? excludeSubId,
        SaveBomSubstituteRequest request,
        CancellationToken ct)
    {
        var bom = await db.Queryable<MdBom>()
            .Where(b => b.Id == bomId)
            .FirstAsync(ct)
            ?? throw new BizException("BOM 不存在", 404, 404);

        EnsureBomEditable(bom, "维护替代料");

        if (request.BomLineId <= 0)
            throw new BizException("必须指定有效的 BOM 子件行", 422, 422);

        var line = await db.Queryable<MdBomLine>()
            .Where(l => l.Id == request.BomLineId && l.HeaderId == bomId)
            .FirstAsync(ct)
            ?? throw new BizException("指定的 BOM 子件行不存在或不属于当前 BOM", 422, 422);

        if (request.SubstituteMaterialId <= 0)
            throw new BizException("必须选择有效的替代料物料", 422, 422);

        if (request.SubstituteMaterialId == line.ChildMaterialId)
            throw new BizException("替代料不能与原主料相同", 422, 422);

        if (request.SubstituteMaterialId == bom.ParentMaterialId)
            throw new BizException("替代料不能与父件物料相同，否则会形成 BOM 环路", 422, 422);

        if (request.Priority < 1)
            throw new BizException("替代料优先级必须大于等于 1", 422, 422);

        if (request.Ratio <= 0m)
            throw new BizException("替代换算比例必须大于 0", 422, 422);

        if (!MasterDataStatus.IsValid(request.Status))
            throw new BizException("替代料状态值无效，必须为 1(启用) 或 0(停用)", 422, 422);

        if (request.EffectiveFrom.HasValue && request.EffectiveTo.HasValue
            && request.EffectiveTo.Value.Date < request.EffectiveFrom.Value.Date)
        {
            throw new BizException("替代料失效日期不能早于生效日期", 422, 422);
        }

        var subMat = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.SubstituteMaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("替代料物料不存在", 422, 422);

        if (subMat.Status != MasterDataStatus.Enabled)
            throw new BizException($"替代料物料 '{subMat.Code}' 已停用，禁止选择", 422, 422);

        var exclSubId = excludeSubId ?? 0L;
        var dupExists = await db.Queryable<MdBomSubstitute>()
            .Where(s => s.BomLineId == request.BomLineId
                        && s.SubstituteMaterialId == request.SubstituteMaterialId)
            .WhereIF(excludeSubId.HasValue, s => s.Id != exclSubId)
            .AnyAsync(ct);

        if (dupExists)
            throw new BizException($"该子件行已存在替代料 '{subMat.Code}'", 422, 422);

        // 校验替代料不会形成 BOM 环路
        var currentLines = await db.Queryable<MdBomLine>()
            .Where(l => l.HeaderId == bomId)
            .Select(l => l.ChildMaterialId)
            .ToListAsync(ct);

        var otherSubMatIds = await db.Queryable<MdBomSubstitute>()
            .Where(s => s.BomId == bomId && s.Status == MasterDataStatus.Enabled)
            .WhereIF(excludeSubId.HasValue, s => s.Id != exclSubId)
            .Select(s => s.SubstituteMaterialId)
            .ToListAsync(ct);

        var combinedChildren = currentLines
            .Concat(otherSubMatIds)
            .Append(request.SubstituteMaterialId)
            .Distinct()
            .ToList();

        await bomQueryService.ValidateBomNoCycleAsync(bom.ParentMaterialId, combinedChildren, ct);

        return (bom, line);
    }

    private static void EnsureBomEditable(MdBom bom, string actionLabel)
    {
        if (MesMasterDocStatus.IsReadOnly(bom.DocStatus))
        {
            throw new BizException($"BOM 版本 '{bom.BomVersion}' 已审核或已失效，禁止{actionLabel}", 422, 422);
        }
    }

    private async Task<BomDetailDto> BuildBomDetailAsync(MdBom bom, CancellationToken ct)
    {
        var lines = await db.Queryable<MdBomLine>()
            .Where(l => l.HeaderId == bom.Id)
            .OrderBy(l => l.Sort, OrderByType.Asc)
            .OrderBy(l => l.Id, OrderByType.Asc)
            .ToListAsync(ct);

        var subs = await db.Queryable<MdBomSubstitute>()
            .Where(s => s.BomId == bom.Id)
            .OrderBy(s => s.Priority, OrderByType.Asc)
            .OrderBy(s => s.Id, OrderByType.Asc)
            .ToListAsync(ct);

        var matIds = new HashSet<long> { bom.ParentMaterialId };
        foreach (var l in lines) matIds.Add(l.ChildMaterialId);
        foreach (var s in subs) matIds.Add(s.SubstituteMaterialId);

        var uomIds = lines.Select(l => l.UomId).Where(id => id > 0).Distinct().ToList();
        var materialMap = await LoadMaterialMapAsync(matIds, ct);
        var uomMap = await LoadUomMapAsync(uomIds, ct);
        var subsByLine = subs.GroupBy(s => s.BomLineId).ToDictionary(g => g.Key, g => g.ToList());

        materialMap.TryGetValue(bom.ParentMaterialId, out var parentMat);

        var lineDtos = lines.Select(l =>
        {
            materialMap.TryGetValue(l.ChildMaterialId, out var childMat);
            uomMap.TryGetValue(l.UomId, out var uom);
            var lineSubs = subsByLine.TryGetValue(l.Id, out var rawSubs)
                ? rawSubs.Select(s =>
                {
                    materialMap.TryGetValue(s.SubstituteMaterialId, out var subMat);
                    return new BomSubstituteDto(
                        Id: s.Id,
                        BomId: s.BomId,
                        BomLineId: s.BomLineId,
                        ChildMaterialId: l.ChildMaterialId,
                        ChildMaterialCode: childMat?.Code ?? string.Empty,
                        ChildMaterialName: childMat?.Name ?? string.Empty,
                        SubstituteMaterialId: s.SubstituteMaterialId,
                        SubstituteMaterialCode: subMat?.Code ?? string.Empty,
                        SubstituteMaterialName: subMat?.Name ?? string.Empty,
                        Priority: s.Priority,
                        Ratio: s.Ratio,
                        EffectiveFrom: s.EffectiveFrom,
                        EffectiveTo: s.EffectiveTo,
                        Status: s.Status,
                        Remark: s.Remark);
                }).ToList()
                : [];

            return new BomLineWithSubstitutesDto(
                LineId: l.Id,
                Sort: l.Sort,
                ChildMaterialId: l.ChildMaterialId,
                ChildMaterialCode: childMat?.Code ?? string.Empty,
                ChildMaterialName: childMat?.Name ?? string.Empty,
                Qty: l.Qty,
                UomId: l.UomId,
                UomCode: uom?.Code ?? string.Empty,
                UomName: uom?.Name ?? string.Empty,
                ScrapRate: l.ScrapRate,
                IssueMode: l.IssueMode,
                Remark: l.Remark,
                Substitutes: lineSubs);
        }).ToList();

        return new BomDetailDto(
            Id: bom.Id,
            ParentMaterialId: bom.ParentMaterialId,
            ParentMaterialCode: parentMat?.Code ?? string.Empty,
            ParentMaterialName: parentMat?.Name ?? string.Empty,
            BomVersion: bom.BomVersion,
            DocStatus: bom.DocStatus,
            EffectiveDate: bom.EffectiveDate,
            EffectiveTo: bom.EffectiveTo,
            IsDefault: bom.IsDefault,
            Status: bom.Status,
            AuditedBy: bom.AuditedBy,
            AuditedAt: bom.AuditedAt,
            Remark: bom.Remark,
            Version: bom.Version,
            Lines: lineDtos);
    }

    private async Task<Dictionary<long, MdMaterial>> LoadMaterialMapAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var distinct = ids.Where(x => x > 0).Distinct().ToList();
        if (distinct.Count == 0)
        {
            return new Dictionary<long, MdMaterial>();
        }

        return (await db.Queryable<MdMaterial>()
                .Where(m => distinct.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);
    }

    private async Task<Dictionary<long, MdUom>> LoadUomMapAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var distinct = ids.Where(x => x > 0).Distinct().ToList();
        if (distinct.Count == 0)
        {
            return new Dictionary<long, MdUom>();
        }

        return (await db.Queryable<MdUom>()
                .Where(u => distinct.Contains(u.Id))
                .ToListAsync(ct))
            .ToDictionary(u => u.Id);
    }

    private long ResolveTenantId()
        => currentTenant?.TenantId ?? currentUser?.TenantId ?? 0;

    private async Task ExecuteInTransactionAsync(Func<Task> action, CancellationToken ct)
    {
        if (dbLockManager is not null)
        {
            await dbLockManager.ExecuteImmediateAsync(db, action, ct);
            return;
        }

        var result = await db.Ado.UseTranAsync(action);
        if (!result.IsSuccess)
        {
            throw result.ErrorException;
        }
    }
}
