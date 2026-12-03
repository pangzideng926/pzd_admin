using System.Globalization;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.Engine.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.Engine.Services;

/// <summary>
/// 统一检验方案管理与版本解析服务实现（S6 B6-01）。
/// </summary>
public sealed partial class InspectPlanService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IInspectPlanService
{
    [GeneratedRegex(@"^V?(\d+)(?:\.(\d+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VersionPattern();

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;
    private long ResolveUserId() => currentUser.UserId ?? 0;

    public async Task<PagedResult<InspectPlanDto>> GetPlansAsync(InspectPlanQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<QmInspectPlan>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Stage))
        {
            var stage = QmsStages.Normalize(query.Stage);
            q = q.Where(x => x.Stage == stage);
        }

        if (query.DocStatus.HasValue)
        {
            q = q.Where(x => x.DocStatus == query.DocStatus.Value);
        }

        if (query.MaterialId is > 0)
        {
            q = q.Where(x => x.MaterialId == query.MaterialId.Value);
        }

        if (query.MaterialCategoryId is > 0)
        {
            q = q.Where(x => x.MaterialCategoryId == query.MaterialCategoryId.Value);
        }

        if (query.PartnerId is > 0)
        {
            q = q.Where(x => x.PartnerId == query.PartnerId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x => x.PlanCode.Contains(kw) || x.PlanName.Contains(kw));
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(x => x.UpdatedAt)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapPlanDtosAsync(tenantId, rows, includeItems: false, ct);
        return new PagedResult<InspectPlanDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<InspectPlanDto> GetPlanByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var plan = await RequirePlanAsync(tenantId, id, ct);
        var mapped = await MapPlanDtosAsync(tenantId, [plan], includeItems: true, ct);
        return mapped[0];
    }

    public async Task<InspectPlanDto> CreatePlanAsync(SaveInspectPlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();

        var normalized = await ValidateAndNormalizeRequestAsync(tenantId, excludePlanId: null, request, ct);
        var now = DateTime.UtcNow;

        var plan = new QmInspectPlan
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PlanCode = normalized.PlanCode,
            PlanName = normalized.PlanName,
            Stage = normalized.Stage,
            MaterialId = normalized.MaterialId,
            MaterialCategoryId = normalized.MaterialCategoryId,
            PartnerId = normalized.PartnerId,
            Version = normalized.Version,
            DocStatus = InspectPlanDocStatus.Draft,
            EffectiveFrom = request.EffectiveFrom,
            EffectiveTo = request.EffectiveTo,
            SamplingMode = normalized.SamplingMode,
            InspectionLevel = normalized.InspectionLevel,
            DefaultAql = normalized.DefaultAql,
            FixedSampleQty = normalized.FixedSampleQty,
            SamplePercent = normalized.SamplePercent,
            Remark = NormalizeOptional(request.Remark),
            CreatedBy = userId,
            UpdatedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

        var items = BuildPlanItems(tenantId, plan.Id, userId, now, normalized.Items);

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.Insertable(plan).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            if (items.Count > 0)
            {
                await db.Insertable(items).ExecuteCommandAsync(ct);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("创建检验方案失败");

        return await GetPlanByIdAsync(plan.Id, ct);
    }

    public async Task<InspectPlanDto> UpdatePlanAsync(long id, SaveInspectPlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();

        var existing = await RequirePlanAsync(tenantId, id, ct);
        if (existing.DocStatus != InspectPlanDocStatus.Draft)
        {
            throw new BizException("已审核或已失效的检验方案只读，禁止修改，请使用生成新版本", 422, 422);
        }

        var normalized = await ValidateAndNormalizeRequestAsync(tenantId, existing.Id, request, ct);
        var now = DateTime.UtcNow;

        existing.PlanCode = normalized.PlanCode;
        existing.PlanName = normalized.PlanName;
        existing.Stage = normalized.Stage;
        existing.MaterialId = normalized.MaterialId;
        existing.MaterialCategoryId = normalized.MaterialCategoryId;
        existing.PartnerId = normalized.PartnerId;
        existing.Version = normalized.Version;
        existing.EffectiveFrom = request.EffectiveFrom;
        existing.EffectiveTo = request.EffectiveTo;
        existing.SamplingMode = normalized.SamplingMode;
        existing.InspectionLevel = normalized.InspectionLevel;
        existing.DefaultAql = normalized.DefaultAql;
        existing.FixedSampleQty = normalized.FixedSampleQty;
        existing.SamplePercent = normalized.SamplePercent;
        existing.Remark = NormalizeOptional(request.Remark);
        existing.UpdatedBy = userId;
        existing.UpdatedAt = now;

        var items = BuildPlanItems(tenantId, existing.Id, userId, now, normalized.Items);

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.Updateable(existing)
                .UpdateColumns(x => new
                {
                    x.PlanCode,
                    x.PlanName,
                    x.Stage,
                    x.MaterialId,
                    x.MaterialCategoryId,
                    x.PartnerId,
                    x.Version,
                    x.EffectiveFrom,
                    x.EffectiveTo,
                    x.SamplingMode,
                    x.InspectionLevel,
                    x.DefaultAql,
                    x.FixedSampleQty,
                    x.SamplePercent,
                    x.Remark,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await db.Deleteable<QmInspectPlanItem>()
                .Where(x => x.TenantId == tenantId && x.PlanId == existing.Id)
                .ExecuteCommandAsync(ct);

            if (items.Count > 0)
            {
                await db.Insertable(items).ExecuteCommandAsync(ct);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("更新检验方案失败");

        return await GetPlanByIdAsync(existing.Id, ct);
    }

    public async Task DeletePlanAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var existing = await RequirePlanAsync(tenantId, id, ct);

        if (existing.DocStatus != InspectPlanDocStatus.Draft)
        {
            throw new BizException("已审核或已失效的检验方案禁止删除", 422, 422);
        }

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.SoftDeleteByIdAsync<QmInspectPlan>(existing.Id, userId);
            await db.SoftDeleteAsync<QmInspectPlanItem>(
                x => x.TenantId == tenantId && x.PlanId == existing.Id,
                userId);
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("删除检验方案失败");
    }

    public async Task<InspectPlanDto> AuditPlanAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var existing = await RequirePlanAsync(tenantId, id, ct);

        if (existing.DocStatus == InspectPlanDocStatus.Audited)
        {
            throw new BizException("检验方案已审核，请勿重复审核", 422, 422);
        }

        if (existing.DocStatus != InspectPlanDocStatus.Draft)
        {
            throw new BizException("仅草稿状态的检验方案允许审核生效", 422, 422);
        }

        var now = DateTime.UtcNow;
        existing.DocStatus = InspectPlanDocStatus.Audited;
        existing.AuditedBy = userId;
        existing.AuditedAt = now;
        existing.UpdatedBy = userId;
        existing.UpdatedAt = now;

        await db.Updateable(existing)
            .UpdateColumns(x => new { x.DocStatus, x.AuditedBy, x.AuditedAt, x.UpdatedBy, x.UpdatedAt })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetPlanByIdAsync(existing.Id, ct);
    }

    public async Task<InspectPlanDto> InvalidatePlanAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var existing = await RequirePlanAsync(tenantId, id, ct);

        if (existing.DocStatus == InspectPlanDocStatus.Draft)
        {
            throw new BizException("草稿状态方案无需失效，请直接编辑或删除", 422, 422);
        }

        if (existing.DocStatus == InspectPlanDocStatus.Invalid)
        {
            return await GetPlanByIdAsync(existing.Id, ct);
        }

        var now = DateTime.UtcNow;
        existing.DocStatus = InspectPlanDocStatus.Invalid;
        existing.UpdatedBy = userId;
        existing.UpdatedAt = now;

        await db.Updateable(existing)
            .UpdateColumns(x => new { x.DocStatus, x.UpdatedBy, x.UpdatedAt })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetPlanByIdAsync(existing.Id, ct);
    }

    public async Task<InspectPlanDto> CreateNewVersionAsync(
        long id,
        CreateNewVersionRequest? request = null,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var source = await RequirePlanAsync(tenantId, id, ct);

        var existingVersions = (await db.Queryable<QmInspectPlan>()
                .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.PlanCode == source.PlanCode)
                .Select(x => x.Version)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string targetVersion;
        if (!string.IsNullOrWhiteSpace(request?.Version))
        {
            targetVersion = request.Version.Trim();
            if (existingVersions.Contains(targetVersion))
            {
                throw new BizException($"方案编码「{source.PlanCode}」已存在版本「{targetVersion}」", 422, 422);
            }
        }
        else
        {
            targetVersion = ComputeNextVersion(source.Version, existingVersions);
        }

        var sourceItems = await db.Queryable<QmInspectPlanItem>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted && x.PlanId == source.Id)
            .OrderBy(x => x.Seq)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        var cloned = new QmInspectPlan
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PlanCode = source.PlanCode,
            PlanName = source.PlanName,
            Stage = source.Stage,
            MaterialId = source.MaterialId,
            MaterialCategoryId = source.MaterialCategoryId,
            PartnerId = source.PartnerId,
            Version = targetVersion,
            DocStatus = InspectPlanDocStatus.Draft,
            EffectiveFrom = request?.EffectiveFrom ?? source.EffectiveFrom,
            EffectiveTo = request?.EffectiveTo ?? source.EffectiveTo,
            SamplingMode = source.SamplingMode,
            InspectionLevel = source.InspectionLevel,
            DefaultAql = source.DefaultAql,
            FixedSampleQty = source.FixedSampleQty,
            SamplePercent = source.SamplePercent,
            Remark = NormalizeOptional(request?.Remark) ?? source.Remark,
            CreatedBy = userId,
            UpdatedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

        var clonedItems = sourceItems.Select(item => new QmInspectPlanItem
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PlanId = cloned.Id,
            Seq = item.Seq,
            InspectItemId = item.InspectItemId,
            ItemCode = item.ItemCode,
            ItemName = item.ItemName,
            InspectType = item.InspectType,
            TargetValue = item.TargetValue,
            LowerLimit = item.LowerLimit,
            UpperLimit = item.UpperLimit,
            Unit = item.Unit,
            SamplingMode = item.SamplingMode,
            Aql = item.Aql,
            DefectLevel = item.DefectLevel,
            IsMandatory = item.IsMandatory,
            CreatedBy = userId,
            UpdatedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        }).ToList();

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.Insertable(cloned).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            if (clonedItems.Count > 0)
            {
                await db.Insertable(clonedItems).ExecuteCommandAsync(ct);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("生成新版本检验方案失败");

        return await GetPlanByIdAsync(cloned.Id, ct);
    }

    public async Task<ResolvedInspectPlanDto?> ResolvePlanAsync(
        string stage,
        long materialId,
        long? partnerId = null,
        DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        if (!QmsStages.IsValid(stage))
        {
            throw new BizException($"无效的检验阶段：{stage}（支持 IQC / IPQC / FQC / OQC）", 422, 422);
        }

        if (materialId <= 0)
        {
            throw new BizException("materialId 必须大于 0", 422, 422);
        }

        var tenantId = ResolveTenantId();
        var normalizedStage = QmsStages.Normalize(stage);
        var asOf = asOfDate ?? DateTime.UtcNow;
        var effectivePartnerId = partnerId is > 0 ? partnerId : null;

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.TenantId == tenantId && m.Id == materialId && !m.IsDeleted)
            .FirstAsync(ct);

        var categoryChain = await GetCategoryChainAsync(tenantId, material?.CategoryId, ct);

        var candidatePlans = await db.Queryable<QmInspectPlan>()
            .Where(p => p.TenantId == tenantId
                        && !p.IsDeleted
                        && p.Stage == normalizedStage
                        && p.DocStatus == InspectPlanDocStatus.Audited)
            .ToListAsync(ct);

        var activePlans = candidatePlans
            .Where(p => IsEffectiveOn(p.EffectiveFrom, p.EffectiveTo, asOf))
            .ToList();

        QmInspectPlan? matched = null;
        string matchScope = string.Empty;

        // 1. 物料 + 往来单位
        if (effectivePartnerId.HasValue)
        {
            matched = SelectLatest(activePlans.Where(p =>
                p.MaterialId == materialId && p.PartnerId == effectivePartnerId.Value));
            if (matched is not null) matchScope = "material_partner";
        }

        // 2. 物料通用
        if (matched is null)
        {
            matched = SelectLatest(activePlans.Where(p =>
                p.MaterialId == materialId && p.PartnerId == null));
            if (matched is not null) matchScope = "material";
        }

        // 3. 物料类别 + 往来单位（由近及远遍历分类链）
        if (matched is null && effectivePartnerId.HasValue && categoryChain.Count > 0)
        {
            foreach (var catId in categoryChain)
            {
                matched = SelectLatest(activePlans.Where(p =>
                    p.MaterialId == null
                    && p.MaterialCategoryId == catId
                    && p.PartnerId == effectivePartnerId.Value));
                if (matched is not null)
                {
                    matchScope = "category_partner";
                    break;
                }
            }
        }

        // 4. 物料类别通用（由近及远遍历分类链）
        if (matched is null && categoryChain.Count > 0)
        {
            foreach (var catId in categoryChain)
            {
                matched = SelectLatest(activePlans.Where(p =>
                    p.MaterialId == null
                    && p.MaterialCategoryId == catId
                    && p.PartnerId == null));
                if (matched is not null)
                {
                    matchScope = "category";
                    break;
                }
            }
        }

        if (matched is not null)
        {
            var planItems = await db.Queryable<QmInspectPlanItem>()
                .Where(i => i.TenantId == tenantId && !i.IsDeleted && i.PlanId == matched.Id)
                .OrderBy(i => i.Seq)
                .OrderBy(i => i.Id)
                .ToListAsync(ct);

            return new ResolvedInspectPlanDto
            {
                PlanId = matched.Id,
                PlanCode = matched.PlanCode,
                PlanName = matched.PlanName,
                Stage = matched.Stage,
                Version = matched.Version,
                MatchScope = matchScope,
                IsFallback = false,
                InspectRequired = true,
                SamplingMode = matched.SamplingMode,
                InspectionLevel = matched.InspectionLevel,
                DefaultAql = matched.DefaultAql,
                FixedSampleQty = matched.FixedSampleQty,
                SamplePercent = matched.SamplePercent,
                Items = planItems.Select(i => new ResolvedInspectPlanItemDto
                {
                    PlanItemId = i.Id,
                    Seq = i.Seq,
                    InspectItemId = i.InspectItemId,
                    ItemCode = i.ItemCode,
                    ItemName = i.ItemName,
                    InspectType = i.InspectType,
                    TargetValue = i.TargetValue,
                    LowerLimit = i.LowerLimit,
                    UpperLimit = i.UpperLimit,
                    Unit = i.Unit,
                    SamplingMode = string.IsNullOrWhiteSpace(i.SamplingMode) ? matched.SamplingMode : i.SamplingMode!,
                    Aql = i.Aql ?? matched.DefaultAql,
                    FixedSampleQty = matched.FixedSampleQty,
                    SamplePercent = matched.SamplePercent,
                    DefectLevel = i.DefectLevel,
                    IsMandatory = i.IsMandatory
                }).ToList()
            };
        }

        // 5. IQC 兼容回退：读取物料检验模式与 qm_inspect_item 主数据
        if (normalizedStage == QmsStages.Iqc && material is not null)
        {
            return await BuildIqcLegacyFallbackAsync(tenantId, material, ct);
        }

        return null;
    }

    private async Task<ResolvedInspectPlanDto> BuildIqcLegacyFallbackAsync(
        long tenantId,
        MdMaterial material,
        CancellationToken ct)
    {
        var inspectMode = MaterialInspectModes.Normalize(material.InspectMode);
        var inspectRequired = !string.Equals(inspectMode, MaterialInspectModes.Exempt, StringComparison.OrdinalIgnoreCase);

        var matInspects = await db.Queryable<MdMaterialInspect>()
            .Where(x => x.TenantId == tenantId && x.HeaderId == material.Id && !x.IsDeleted)
            .OrderBy(x => x.Sort)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

        var itemIds = matInspects.Select(x => x.InspectItemId).Distinct().ToList();
        var itemMap = itemIds.Count == 0
            ? new Dictionary<long, QmInspectItem>()
            : (await db.Queryable<QmInspectItem>()
                    .Where(x => x.TenantId == tenantId && itemIds.Contains(x.Id) && !x.IsDeleted && x.Status == MasterDataStatus.Enabled)
                    .ToListAsync(ct))
                .ToDictionary(x => x.Id);

        var resolvedItems = new List<ResolvedInspectPlanItemDto>();
        var seq = 1;
        foreach (var mi in matInspects)
        {
            if (!itemMap.TryGetValue(mi.InspectItemId, out var qmItem))
            {
                continue;
            }

            var itemMode = QmsSamplingModes.IsValid(mi.SamplingMode)
                ? mi.SamplingMode.Trim().ToLowerInvariant()
                : QmsSamplingModes.Fixed;

            resolvedItems.Add(new ResolvedInspectPlanItemDto
            {
                PlanItemId = null,
                Seq = seq++,
                InspectItemId = qmItem.Id,
                ItemCode = qmItem.Code,
                ItemName = qmItem.Name,
                InspectType = string.Equals(qmItem.Kind, InspectItemKinds.Measure, StringComparison.OrdinalIgnoreCase)
                    ? QmsInspectTypes.Quantitative
                    : QmsInspectTypes.Qualitative,
                TargetValue = qmItem.StdValue?.ToString("G29", CultureInfo.InvariantCulture),
                LowerLimit = qmItem.Lower,
                UpperLimit = qmItem.Upper,
                Unit = qmItem.Unit,
                SamplingMode = itemMode,
                Aql = null,
                FixedSampleQty = itemMode == QmsSamplingModes.Fixed ? mi.SamplingValue : null,
                SamplePercent = itemMode == QmsSamplingModes.Percent ? mi.SamplingValue : null,
                DefectLevel = qmItem.IsKey ? DefectLevels.Critical : DefectLevels.Major,
                IsMandatory = true
            });
        }

        var firstItem = resolvedItems.FirstOrDefault();
        var planSamplingMode = firstItem?.SamplingMode ?? QmsSamplingModes.Fixed;

        return new ResolvedInspectPlanDto
        {
            PlanId = null,
            PlanCode = $"LEGACY-IQC-{material.Code}",
            PlanName = $"{material.Name}（物料主数据 IQC 兼容回退）",
            Stage = QmsStages.Iqc,
            Version = "LEGACY",
            MatchScope = "legacy_iqc_fallback",
            IsFallback = true,
            FallbackSource = "material_master",
            LegacyInspectMode = inspectMode,
            InspectRequired = inspectRequired,
            SamplingMode = planSamplingMode,
            InspectionLevel = QmsInspectionLevels.LevelII,
            DefaultAql = 1.0m,
            FixedSampleQty = firstItem?.FixedSampleQty,
            SamplePercent = firstItem?.SamplePercent,
            Items = resolvedItems
        };
    }

    private async Task<List<long>> GetCategoryChainAsync(long tenantId, long? categoryId, CancellationToken ct)
    {
        if (categoryId is not > 0)
            return [];

        var category = await db.Queryable<MdMaterialCategory>()
            .Where(c => c.TenantId == tenantId && c.Id == categoryId.Value && !c.IsDeleted)
            .FirstAsync(ct);

        if (category is null)
            return [categoryId.Value];

        var chain = new List<long> { category.Id };
        if (!string.IsNullOrWhiteSpace(category.TreePath))
        {
            var parts = category.TreePath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = parts.Length - 1; i >= 0; i--)
            {
                if (long.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ancestorId)
                    && ancestorId > 0
                    && !chain.Contains(ancestorId))
                {
                    chain.Add(ancestorId);
                }
            }
        }

        return chain;
    }

    private static QmInspectPlan? SelectLatest(IEnumerable<QmInspectPlan> candidates)
        => candidates
            .OrderByDescending(p => ParseVersionSortKey(p.Version))
            .ThenByDescending(p => p.UpdatedAt)
            .ThenByDescending(p => p.Id)
            .FirstOrDefault();

    private static (int Major, int Minor, string Raw) ParseVersionSortKey(string version)
    {
        var match = VersionPattern().Match(version.Trim());
        if (match.Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major))
        {
            var minor = match.Groups[2].Success
                        && int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
                ? m
                : 0;
            return (major, minor, version);
        }

        return (0, 0, version);
    }

    private static string ComputeNextVersion(string currentVersion, HashSet<string> existingVersions)
    {
        var match = VersionPattern().Match(currentVersion.Trim());
        var major = 1;
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            major = parsed;
        }

        var nextMajor = major + 1;
        while (existingVersions.Contains($"V{nextMajor}.0"))
        {
            nextMajor++;
        }

        return $"V{nextMajor}.0";
    }

    private static bool IsEffectiveOn(DateTime? from, DateTime? to, DateTime asOf)
    {
        if (from.HasValue)
        {
            var effectiveStart = from.Value.TimeOfDay == TimeSpan.Zero ? from.Value.Date : from.Value;
            var cmpTarget = from.Value.TimeOfDay == TimeSpan.Zero ? asOf.Date : asOf;
            if (cmpTarget < effectiveStart)
                return false;
        }

        if (to.HasValue)
        {
            if (to.Value.TimeOfDay == TimeSpan.Zero)
            {
                if (asOf.Date > to.Value.Date)
                    return false;
            }
            else if (asOf > to.Value)
            {
                return false;
            }
        }

        return true;
    }

    private sealed record NormalizedPlanInput(
        string PlanCode,
        string PlanName,
        string Stage,
        long? MaterialId,
        long? MaterialCategoryId,
        long? PartnerId,
        string Version,
        string SamplingMode,
        string InspectionLevel,
        decimal DefaultAql,
        decimal? FixedSampleQty,
        decimal? SamplePercent,
        List<NormalizedPlanItemInput> Items);

    private sealed record NormalizedPlanItemInput(
        int Seq,
        long? InspectItemId,
        string ItemCode,
        string ItemName,
        string InspectType,
        string? TargetValue,
        decimal? LowerLimit,
        decimal? UpperLimit,
        string? Unit,
        string? SamplingMode,
        decimal? Aql,
        string DefectLevel,
        bool IsMandatory);

    private async Task<NormalizedPlanInput> ValidateAndNormalizeRequestAsync(
        long tenantId,
        long? excludePlanId,
        SaveInspectPlanRequest request,
        CancellationToken ct)
    {
        var planCode = request.PlanCode?.Trim() ?? string.Empty;
        var planName = request.PlanName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(planCode))
            throw new BizException("方案编码不能为空", 422, 422);
        if (string.IsNullOrWhiteSpace(planName))
            throw new BizException("方案名称不能为空", 422, 422);

        if (!QmsStages.IsValid(request.Stage))
            throw new BizException($"无效检验阶段：{request.Stage}", 422, 422);
        var stage = QmsStages.Normalize(request.Stage);

        var version = string.IsNullOrWhiteSpace(request.Version) ? "V1.0" : request.Version.Trim();

        if (!QmsSamplingModes.IsValid(request.SamplingMode))
            throw new BizException($"无效抽样方式：{request.SamplingMode}", 422, 422);
        var samplingMode = QmsSamplingModes.Normalize(request.SamplingMode);

        if (!QmsInspectionLevels.IsValid(request.InspectionLevel))
            throw new BizException($"无效检验水平：{request.InspectionLevel}（支持 I / II / III）", 422, 422);
        var level = QmsInspectionLevels.Normalize(request.InspectionLevel);

        if (request.EffectiveFrom.HasValue && request.EffectiveTo.HasValue && request.EffectiveFrom > request.EffectiveTo)
            throw new BizException("生效开始时间不能晚于生效结束时间", 422, 422);

        var defaultAql = request.DefaultAql > 0 ? request.DefaultAql : 1.0m;
        if (samplingMode == QmsSamplingModes.Aql && !Gb2828SamplingEngine.IsSupportedAql(defaultAql))
            throw new BizException($"不支持的 AQL 值：{defaultAql}", 422, 422);

        if (samplingMode == QmsSamplingModes.Fixed && request.FixedSampleQty is not > 0)
            throw new BizException("固定抽样模式下，固定样本量必须大于 0", 422, 422);

        if (samplingMode == QmsSamplingModes.Percent && (request.SamplePercent is not > 0 || request.SamplePercent > 100))
            throw new BizException("百分比抽样模式下，抽样比例必须在 (0, 100] 之间", 422, 422);

        var dupQuery = db.Queryable<QmInspectPlan>()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.PlanCode == planCode && p.Version == version);
        if (excludePlanId.HasValue)
        {
            dupQuery = dupQuery.Where(p => p.Id != excludePlanId.Value);
        }
        if (await dupQuery.AnyAsync(ct))
        {
            throw new BizException($"方案编码「{planCode}」版本「{version}」已存在", 422, 422);
        }

        var materialId = request.MaterialId is > 0 ? request.MaterialId : null;
        var categoryId = request.MaterialCategoryId is > 0 ? request.MaterialCategoryId : null;
        var partnerId = request.PartnerId is > 0 ? request.PartnerId : null;

        if (materialId.HasValue)
        {
            var matExists = await db.Queryable<MdMaterial>()
                .AnyAsync(m => m.TenantId == tenantId && m.Id == materialId.Value && !m.IsDeleted, ct);
            if (!matExists)
                throw new BizException($"物料 ID={materialId.Value} 不存在", 422, 422);
        }

        if (categoryId.HasValue)
        {
            var catExists = await db.Queryable<MdMaterialCategory>()
                .AnyAsync(c => c.TenantId == tenantId && c.Id == categoryId.Value && !c.IsDeleted, ct);
            if (!catExists)
                throw new BizException($"物料分类 ID={categoryId.Value} 不存在", 422, 422);
        }

        if (partnerId.HasValue)
        {
            var partnerExists = await db.Queryable<MdPartner>()
                .AnyAsync(p => p.TenantId == tenantId && p.Id == partnerId.Value && !p.IsDeleted, ct);
            if (!partnerExists)
                throw new BizException($"往来单位 ID={partnerId.Value} 不存在", 422, 422);
        }

        var rawItems = request.Items ?? [];
        var refItemIds = rawItems
            .Where(i => i.InspectItemId is > 0)
            .Select(i => i.InspectItemId!.Value)
            .Distinct()
            .ToList();

        var refItemMap = refItemIds.Count == 0
            ? new Dictionary<long, QmInspectItem>()
            : (await db.Queryable<QmInspectItem>()
                    .Where(q => q.TenantId == tenantId && refItemIds.Contains(q.Id) && !q.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(q => q.Id);

        var normalizedItems = new List<NormalizedPlanItemInput>(rawItems.Count);
        for (var idx = 0; idx < rawItems.Count; idx++)
        {
            var item = rawItems[idx];
            QmInspectItem? refItem = null;
            if (item.InspectItemId is > 0 && !refItemMap.TryGetValue(item.InspectItemId.Value, out refItem))
            {
                throw new BizException($"第 {idx + 1} 行检验项目 ID={item.InspectItemId.Value} 不存在", 422, 422);
            }

            var itemCode = !string.IsNullOrWhiteSpace(item.ItemCode)
                ? item.ItemCode.Trim()
                : refItem?.Code ?? string.Empty;
            var itemName = !string.IsNullOrWhiteSpace(item.ItemName)
                ? item.ItemName.Trim()
                : refItem?.Name ?? string.Empty;

            if (string.IsNullOrWhiteSpace(itemCode) || string.IsNullOrWhiteSpace(itemName))
                throw new BizException($"第 {idx + 1} 行检验项目编码和名称不能为空", 422, 422);

            var inspectType = !string.IsNullOrWhiteSpace(item.InspectType)
                ? QmsInspectTypes.Normalize(item.InspectType)
                : refItem is not null && string.Equals(refItem.Kind, InspectItemKinds.Measure, StringComparison.OrdinalIgnoreCase)
                    ? QmsInspectTypes.Quantitative
                    : QmsInspectTypes.Qualitative;

            if (!QmsInspectTypes.IsValid(inspectType))
                throw new BizException($"第 {idx + 1} 行检验类型无效：{inspectType}", 422, 422);

            var lower = item.LowerLimit ?? refItem?.Lower;
            var upper = item.UpperLimit ?? refItem?.Upper;
            if (lower.HasValue && upper.HasValue && lower > upper)
                throw new BizException($"第 {idx + 1} 行检验项目下限不能大于上限", 422, 422);

            var target = NormalizeOptional(item.TargetValue)
                         ?? refItem?.StdValue?.ToString("G29", CultureInfo.InvariantCulture);
            var unit = NormalizeOptional(item.Unit) ?? refItem?.Unit;

            string? itemSamplingMode = null;
            if (!string.IsNullOrWhiteSpace(item.SamplingMode))
            {
                if (!QmsSamplingModes.IsValid(item.SamplingMode))
                    throw new BizException($"第 {idx + 1} 行抽样方式无效：{item.SamplingMode}", 422, 422);
                itemSamplingMode = QmsSamplingModes.Normalize(item.SamplingMode);
            }

            if (item.Aql.HasValue && !Gb2828SamplingEngine.IsSupportedAql(item.Aql.Value))
                throw new BizException($"第 {idx + 1} 行 AQL 值不支持：{item.Aql.Value}", 422, 422);

            var defectLevel = string.IsNullOrWhiteSpace(item.DefectLevel)
                ? DefectLevels.Major
                : item.DefectLevel.Trim().ToLowerInvariant();
            if (!DefectLevels.IsValid(defectLevel))
                throw new BizException($"第 {idx + 1} 行缺陷等级无效：{defectLevel}", 422, 422);

            normalizedItems.Add(new NormalizedPlanItemInput(
                Seq: item.Seq > 0 ? item.Seq : idx + 1,
                InspectItemId: item.InspectItemId is > 0 ? item.InspectItemId : null,
                ItemCode: itemCode,
                ItemName: itemName,
                InspectType: inspectType,
                TargetValue: target,
                LowerLimit: lower,
                UpperLimit: upper,
                Unit: unit,
                SamplingMode: itemSamplingMode,
                Aql: item.Aql,
                DefectLevel: defectLevel,
                IsMandatory: item.IsMandatory));
        }

        return new NormalizedPlanInput(
            PlanCode: planCode,
            PlanName: planName,
            Stage: stage,
            MaterialId: materialId,
            MaterialCategoryId: categoryId,
            PartnerId: partnerId,
            Version: version,
            SamplingMode: samplingMode,
            InspectionLevel: level,
            DefaultAql: defaultAql,
            FixedSampleQty: samplingMode == QmsSamplingModes.Fixed ? request.FixedSampleQty : request.FixedSampleQty,
            SamplePercent: samplingMode == QmsSamplingModes.Percent ? request.SamplePercent : request.SamplePercent,
            Items: normalizedItems);
    }

    private static List<QmInspectPlanItem> BuildPlanItems(
        long tenantId,
        long planId,
        long userId,
        DateTime now,
        List<NormalizedPlanItemInput> items)
        => items.Select(i => new QmInspectPlanItem
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PlanId = planId,
            Seq = i.Seq,
            InspectItemId = i.InspectItemId,
            ItemCode = i.ItemCode,
            ItemName = i.ItemName,
            InspectType = i.InspectType,
            TargetValue = i.TargetValue,
            LowerLimit = i.LowerLimit,
            UpperLimit = i.UpperLimit,
            Unit = i.Unit,
            SamplingMode = i.SamplingMode,
            Aql = i.Aql,
            DefectLevel = i.DefectLevel,
            IsMandatory = i.IsMandatory,
            CreatedBy = userId,
            UpdatedBy = userId,
            CreatedAt = now,
            UpdatedAt = now
        }).ToList();

    private async Task<QmInspectPlan> RequirePlanAsync(long tenantId, long id, CancellationToken ct)
    {
        var plan = await db.Queryable<QmInspectPlan>()
            .Where(p => p.TenantId == tenantId && p.Id == id && !p.IsDeleted)
            .FirstAsync(ct);

        return plan ?? throw new BizException($"检验方案 ID={id} 不存在", 404, 404);
    }

    private async Task<List<InspectPlanDto>> MapPlanDtosAsync(
        long tenantId,
        List<QmInspectPlan> plans,
        bool includeItems,
        CancellationToken ct)
    {
        if (plans.Count == 0)
            return [];

        var matIds = plans.Where(p => p.MaterialId is > 0).Select(p => p.MaterialId!.Value).Distinct().ToList();
        var catIds = plans.Where(p => p.MaterialCategoryId is > 0).Select(p => p.MaterialCategoryId!.Value).Distinct().ToList();
        var partnerIds = plans.Where(p => p.PartnerId is > 0).Select(p => p.PartnerId!.Value).Distinct().ToList();
        var planIds = plans.Select(p => p.Id).ToList();

        var matMap = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>()
                    .Where(m => m.TenantId == tenantId && matIds.Contains(m.Id) && !m.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var catMap = catIds.Count == 0
            ? new Dictionary<long, MdMaterialCategory>()
            : (await db.Queryable<MdMaterialCategory>()
                    .Where(c => c.TenantId == tenantId && catIds.Contains(c.Id) && !c.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(c => c.Id);

        var partnerMap = partnerIds.Count == 0
            ? new Dictionary<long, MdPartner>()
            : (await db.Queryable<MdPartner>()
                    .Where(p => p.TenantId == tenantId && partnerIds.Contains(p.Id) && !p.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(p => p.Id);

        Dictionary<long, List<InspectPlanItemDto>> itemMap = [];
        if (includeItems)
        {
            var allItems = await db.Queryable<QmInspectPlanItem>()
                .Where(i => i.TenantId == tenantId && planIds.Contains(i.PlanId) && !i.IsDeleted)
                .OrderBy(i => i.Seq)
                .OrderBy(i => i.Id)
                .ToListAsync(ct);

            itemMap = allItems
                .GroupBy(i => i.PlanId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(i => new InspectPlanItemDto
                    {
                        Id = i.Id,
                        PlanId = i.PlanId,
                        Seq = i.Seq,
                        InspectItemId = i.InspectItemId,
                        ItemCode = i.ItemCode,
                        ItemName = i.ItemName,
                        InspectType = i.InspectType,
                        TargetValue = i.TargetValue,
                        LowerLimit = i.LowerLimit,
                        UpperLimit = i.UpperLimit,
                        Unit = i.Unit,
                        SamplingMode = i.SamplingMode,
                        Aql = i.Aql,
                        DefectLevel = i.DefectLevel,
                        IsMandatory = i.IsMandatory
                    }).ToList());
        }

        return plans.Select(p =>
        {
            matMap.TryGetValue(p.MaterialId ?? 0, out var mat);
            catMap.TryGetValue(p.MaterialCategoryId ?? 0, out var cat);
            partnerMap.TryGetValue(p.PartnerId ?? 0, out var partner);
            itemMap.TryGetValue(p.Id, out var items);

            return new InspectPlanDto
            {
                Id = p.Id,
                PlanCode = p.PlanCode,
                PlanName = p.PlanName,
                Stage = p.Stage,
                MaterialId = p.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                MaterialCategoryId = p.MaterialCategoryId,
                MaterialCategoryName = cat?.Name,
                PartnerId = p.PartnerId,
                PartnerCode = partner?.Code,
                PartnerName = partner?.Name,
                Version = p.Version,
                DocStatus = p.DocStatus,
                EffectiveFrom = p.EffectiveFrom,
                EffectiveTo = p.EffectiveTo,
                SamplingMode = p.SamplingMode,
                InspectionLevel = p.InspectionLevel,
                DefaultAql = p.DefaultAql,
                FixedSampleQty = p.FixedSampleQty,
                SamplePercent = p.SamplePercent,
                Remark = p.Remark,
                AuditedBy = p.AuditedBy,
                AuditedAt = p.AuditedAt,
                CreatedAt = p.CreatedAt,
                UpdatedAt = p.UpdatedAt,
                Items = items ?? []
            };
        }).ToList();
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
