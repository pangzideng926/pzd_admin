using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Services;

/// <summary>
/// 上架策略规则、推荐库位引擎与上架确认留痕服务实现（S2 B2-01）。
/// </summary>
public sealed class PutawayStrategyService(
    ISqlSugarClient db,
    IInventoryPostingKernel postingKernel,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IPutawayStrategyService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<PutawayRuleDto>> GetRulesAsync(
        PutawayRulePageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        if (query.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(query.WarehouseId.Value);
        }

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;
        var kw = query.Keyword?.Trim();

        var q = db.Queryable<WmsPutawayRule>()
            .WhereIF(hasScope, r => allowedWhIds.Contains(r.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, r => r.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.Enabled.HasValue, r => r.Enabled == query.Enabled!.Value)
            .WhereIF(!string.IsNullOrEmpty(kw), r =>
                r.RuleCode.Contains(kw!)
                || r.RuleName.Contains(kw!)
                || (r.TargetZone != null && r.TargetZone.Contains(kw!)))
            .OrderBy(r => r.Priority)
            .OrderBy(r => r.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(page, pageSize, total, ct);
        var dtos = await MapRuleDtosAsync(rows, ct);

        return new PagedResult<PutawayRuleDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<PutawayRuleDto> GetRuleByIdAsync(long id, CancellationToken ct = default)
    {
        var rule = await db.Queryable<WmsPutawayRule>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException($"上架策略规则 {id} 不存在", 404, 404);

        EnsureWarehouseAccess(rule.WarehouseId);
        return (await MapRuleDtosAsync([rule], ct))[0];
    }

    public async Task<PutawayRuleDto> SaveRuleAsync(
        SavePutawayRuleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ruleCode = request.RuleCode?.Trim() ?? string.Empty;
        var ruleName = request.RuleName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ruleCode))
        {
            throw new BizException("规则编码不能为空", 422, 422);
        }
        if (string.IsNullOrWhiteSpace(ruleName))
        {
            throw new BizException("规则名称不能为空", 422, 422);
        }
        if (request.WarehouseId <= 0)
        {
            throw new BizException("必须指定适用仓库", 422, 422);
        }
        if (request.Priority < 0)
        {
            throw new BizException("优先级不能为负数", 422, 422);
        }
        if (request.MaxCapacityQty is <= 0m)
        {
            throw new BizException("最大容量必须大于 0", 422, 422);
        }

        EnsureWarehouseAccess(request.WarehouseId);

        _ = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == request.WarehouseId)
            .FirstAsync(ct)
            ?? throw new BizException("指定仓库不存在", 404, 404);

        if (request.MaterialCategoryId is > 0)
        {
            var catExists = await db.Queryable<MdMaterialCategory>()
                .AnyAsync(c => c.Id == request.MaterialCategoryId.Value, ct);
            if (!catExists)
            {
                throw new BizException("指定物料分类不存在", 404, 404);
            }
        }

        if (request.MaterialId is > 0)
        {
            var matExists = await db.Queryable<MdMaterial>()
                .AnyAsync(m => m.Id == request.MaterialId.Value, ct);
            if (!matExists)
            {
                throw new BizException("指定物料不存在", 404, 404);
            }
        }

        if (request.ContainerTypeId is > 0)
        {
            var ctExists = await db.Queryable<MdContainerType>()
                .AnyAsync(c => c.Id == request.ContainerTypeId.Value, ct);
            if (!ctExists)
            {
                throw new BizException("指定容器类型不存在", 404, 404);
            }
        }

        if (request.TargetLocationId is > 0)
        {
            var loc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == request.TargetLocationId.Value)
                .FirstAsync(ct)
                ?? throw new BizException("指定目标库位不存在", 404, 404);

            if (loc.WarehouseId != request.WarehouseId)
            {
                throw new BizException("指定目标库位不属于所选仓库", 422, 422);
            }
        }

        var (tenantId, userId) = ResolveActor();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var targetZone = string.IsNullOrWhiteSpace(request.TargetZone) ? null : request.TargetZone.Trim();
        var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

        WmsPutawayRule entity;
        if (request.Id is > 0)
        {
            entity = await db.Queryable<WmsPutawayRule>()
                .Where(r => r.Id == request.Id.Value)
                .FirstAsync(ct)
                ?? throw new BizException("上架策略规则不存在", 404, 404);

            EnsureWarehouseAccess(entity.WarehouseId);

            var duplicate = await db.Queryable<WmsPutawayRule>()
                .AnyAsync(r => r.RuleCode == ruleCode && r.Id != entity.Id, ct);
            if (duplicate)
            {
                throw new BizException($"规则编码「{ruleCode}」已存在", 422, 422);
            }

            entity.RuleCode = ruleCode;
            entity.RuleName = ruleName;
            entity.Priority = request.Priority;
            entity.WarehouseId = request.WarehouseId;
            entity.MaterialCategoryId = request.MaterialCategoryId is > 0 ? request.MaterialCategoryId : null;
            entity.MaterialId = request.MaterialId is > 0 ? request.MaterialId : null;
            entity.ContainerTypeId = request.ContainerTypeId is > 0 ? request.ContainerTypeId : null;
            entity.TargetZone = targetZone;
            entity.TargetLocationId = request.TargetLocationId is > 0 ? request.TargetLocationId : null;
            entity.AllowMixedMaterial = request.AllowMixedMaterial;
            entity.AllowMixedLot = request.AllowMixedLot;
            entity.MaxCapacityQty = request.MaxCapacityQty;
            entity.Enabled = request.Enabled;
            entity.Remark = remark;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(r => new
                {
                    r.RuleCode,
                    r.RuleName,
                    r.Priority,
                    r.WarehouseId,
                    r.MaterialCategoryId,
                    r.MaterialId,
                    r.ContainerTypeId,
                    r.TargetZone,
                    r.TargetLocationId,
                    r.AllowMixedMaterial,
                    r.AllowMixedLot,
                    r.MaxCapacityQty,
                    r.Enabled,
                    r.Remark,
                    r.UpdatedBy,
                    r.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }
        else
        {
            var duplicate = await db.Queryable<WmsPutawayRule>()
                .AnyAsync(r => r.RuleCode == ruleCode, ct);
            if (duplicate)
            {
                throw new BizException($"规则编码「{ruleCode}」已存在", 422, 422);
            }

            entity = new WmsPutawayRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                RuleCode = ruleCode,
                RuleName = ruleName,
                Priority = request.Priority,
                WarehouseId = request.WarehouseId,
                MaterialCategoryId = request.MaterialCategoryId is > 0 ? request.MaterialCategoryId : null,
                MaterialId = request.MaterialId is > 0 ? request.MaterialId : null,
                ContainerTypeId = request.ContainerTypeId is > 0 ? request.ContainerTypeId : null,
                TargetZone = targetZone,
                TargetLocationId = request.TargetLocationId is > 0 ? request.TargetLocationId : null,
                AllowMixedMaterial = request.AllowMixedMaterial,
                AllowMixedLot = request.AllowMixedLot,
                MaxCapacityQty = request.MaxCapacityQty,
                Enabled = request.Enabled,
                Remark = remark
            };

            await db.Insertable(entity).ExecuteCommandAsync(ct);
        }

        return (await MapRuleDtosAsync([entity], ct))[0];
    }

    public async Task DeleteRuleAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<WmsPutawayRule>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("上架策略规则不存在", 404, 404);

        EnsureWarehouseAccess(entity.WarehouseId);

        var (_, userId) = ResolveActor();
        entity.IsDeleted = true;
        entity.UpdatedBy = userId;
        entity.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        await db.Updateable(entity)
            .UpdateColumns(r => new { r.IsDeleted, r.UpdatedBy, r.UpdatedAt })
            .ExecuteCommandAsync(ct);
    }

    public async Task<PutawayRecommendResultDto> RecommendLocationAsync(
        PutawayRecommendRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.WarehouseId <= 0)
        {
            throw new BizException("必须指定目标仓库", 422, 422);
        }
        if (request.MaterialId <= 0)
        {
            throw new BizException("必须指定上架物料", 422, 422);
        }

        var qty = request.Qty ?? 1m;
        if (qty <= 0m)
        {
            throw new BizException("上架数量必须大于 0", 422, 422);
        }

        EnsureWarehouseAccess(request.WarehouseId);

        var warehouse = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == request.WarehouseId && w.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct)
            ?? throw new BizException("指定仓库不存在或已停用", 404, 404);

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId && m.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct)
            ?? throw new BizException("指定物料不存在或已停用", 404, 404);

        var lotNo = InventoryLotHelper.NormalizeLotNo(request.LotNo);

        var materialCategoryIds = await ResolveCategoryAndAncestorIdsAsync(material.CategoryId, ct);

        var locations = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouse.Id && l.Status == MasterDataStatus.Enabled && !l.IsFrozen)
            .OrderBy(l => l.Code)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var frozenLocIds = new HashSet<long>();
        var warehouseFrozen = false;
        if (db.DbMaintenance.IsAnyTable("inv_freeze", false))
        {
            var freezes = await db.Queryable<InvFreeze>()
                .Where(f => f.WarehouseId == warehouse.Id && f.Status == InventoryFreezeStatuses.Frozen)
                .ToListAsync(ct);
            warehouseFrozen = freezes.Any(f => !f.LocationId.HasValue);
            foreach (var f in freezes.Where(f => f.LocationId.HasValue))
            {
                frozenLocIds.Add(f.LocationId!.Value);
            }
        }

        if (warehouseFrozen)
        {
            throw new BizException($"仓库「{warehouse.Name}」当前处于盘点冻结状态，暂无可用上架库位", 422, 422);
        }

        var usableLocations = locations
            .Where(l => !frozenLocIds.Contains(l.Id)
                        && (!request.ExcludeLocationId.HasValue || l.Id != request.ExcludeLocationId.Value))
            .ToList();

        if (usableLocations.Count == 0)
        {
            throw new BizException($"仓库「{warehouse.Name}」没有可用的上架库位", 422, 422);
        }

        var zones = await db.Queryable<MdZone>()
            .Where(z => z.WarehouseId == warehouse.Id && z.Status == MasterDataStatus.Enabled)
            .ToListAsync(ct);
        var frozenZoneIds = zones.Where(z => z.IsFrozen).Select(z => z.Id).ToHashSet();
        var zoneCodeMap = zones.ToDictionary(z => z.Id, z => z.Code);

        usableLocations = usableLocations
            .Where(l => !l.ZoneId.HasValue || !frozenZoneIds.Contains(l.ZoneId.Value))
            .ToList();

        if (usableLocations.Count == 0)
        {
            throw new BizException($"仓库「{warehouse.Name}」没有未冻结的可用上架库位", 422, 422);
        }

        var activeBalances = await db.Queryable<InvBalance>()
            .Where(b => b.WarehouseId == warehouse.Id && b.OnHand > 0m)
            .ToListAsync(ct);

        var balancesByLocation = activeBalances
            .GroupBy(b => b.LocationId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var rules = await db.Queryable<WmsPutawayRule>()
            .Where(r => r.WarehouseId == warehouse.Id && r.Enabled)
            .OrderBy(r => r.Priority)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        var disqualifiedLocationIds = new HashSet<long>();
        var enforceNoMixedMaterial = false;
        var enforceNoMixedLot = false;
        var rejectedTargetRules = new List<(WmsPutawayRule Rule, MdLocation TargetLoc)>();

        foreach (var rule in rules)
        {
            if (rule.MaterialId.HasValue && rule.MaterialId.Value != material.Id)
            {
                continue;
            }
            if (rule.MaterialCategoryId.HasValue && !materialCategoryIds.Contains(rule.MaterialCategoryId.Value))
            {
                continue;
            }
            if (rule.ContainerTypeId.HasValue && rule.ContainerTypeId.Value != request.ContainerTypeId)
            {
                continue;
            }

            if (!rule.AllowMixedMaterial)
            {
                enforceNoMixedMaterial = true;
            }
            if (!rule.AllowMixedLot)
            {
                enforceNoMixedLot = true;
            }

            var scopedLocations = FilterRuleLocations(rule, usableLocations, zoneCodeMap);
            var ruleCandidates = new List<MdLocation>();
            foreach (var loc in scopedLocations)
            {
                var locBalances = balancesByLocation.GetValueOrDefault(loc.Id);
                if (SatisfiesRuleConstraints(rule, loc, locBalances, material.Id, lotNo, qty)
                    && !disqualifiedLocationIds.Contains(loc.Id)
                    && SatisfiesAggregateMixingConstraints(locBalances, material.Id, lotNo, enforceNoMixedMaterial, enforceNoMixedLot))
                {
                    ruleCandidates.Add(loc);
                }
                else if (!rule.AllowMixedMaterial || !rule.AllowMixedLot || rule.MaxCapacityQty > 0m)
                {
                    disqualifiedLocationIds.Add(loc.Id);
                }
            }

            ruleCandidates = ruleCandidates
                .OrderBy(loc => loc.IsDefault ? 1 : 0)
                .ThenBy(loc => IsEmptyLocation(balancesByLocation.GetValueOrDefault(loc.Id)) ? 0 : 1)
                .ThenBy(loc => loc.Code, StringComparer.Ordinal)
                .ToList();

            if (ruleCandidates.Count == 0)
            {
                if (rule.TargetLocationId is > 0)
                {
                    var targetLoc = locations.FirstOrDefault(l => l.Id == rule.TargetLocationId.Value);
                    if (targetLoc is not null)
                    {
                        rejectedTargetRules.Add((rule, targetLoc));
                    }
                }
                continue;
            }

            var primary = ruleCandidates[0];
            return BuildRecommendResult(
                warehouse,
                material,
                lotNo,
                qty,
                matchedRule: rule,
                matchType: "rule",
                primary: primary,
                candidates: ruleCandidates,
                balancesByLocation: balancesByLocation,
                zoneCodeMap: zoneCodeMap);
        }

        // 若规则指定了 TargetLocationId 但因混放/容量被拒绝，优先在同库区/同仓寻找其他满足约束的空闲/同料库位
        foreach (var (rule, targetLoc) in rejectedTargetRules)
        {
            var altCandidates = usableLocations
                .Where(loc => !disqualifiedLocationIds.Contains(loc.Id)
                              && SatisfiesRuleConstraints(rule, loc, balancesByLocation.GetValueOrDefault(loc.Id), material.Id, lotNo, qty)
                              && SatisfiesAggregateMixingConstraints(
                                  balancesByLocation.GetValueOrDefault(loc.Id),
                                  material.Id,
                                  lotNo,
                                  enforceNoMixedMaterial,
                                  enforceNoMixedLot))
                .OrderBy(loc => IsSameZone(targetLoc, loc, zoneCodeMap) ? 0 : 1)
                .ThenBy(loc => IsEmptyLocation(balancesByLocation.GetValueOrDefault(loc.Id)) ? 0 : 1)
                .ThenBy(loc => loc.IsDefault ? 1 : 0)
                .ThenBy(loc => loc.Code, StringComparer.Ordinal)
                .ToList();

            if (altCandidates.Count > 0)
            {
                return BuildRecommendResult(
                    warehouse,
                    material,
                    lotNo,
                    qty,
                    matchedRule: rule,
                    matchType: "rule",
                    primary: altCandidates[0],
                    candidates: altCandidates,
                    balancesByLocation: balancesByLocation,
                    zoneCodeMap: zoneCodeMap);
            }
        }

        // 无命中规则：回退物料默认库位 / 物料入库场景默认库位 / 空库位 / 仓内兜底库位（严格遵守禁混放与排除集）
        bool IsFallbackEligible(MdLocation loc)
            => !disqualifiedLocationIds.Contains(loc.Id)
               && SatisfiesAggregateMixingConstraints(
                   balancesByLocation.GetValueOrDefault(loc.Id),
                   material.Id,
                   lotNo,
                   enforceNoMixedMaterial,
                   enforceNoMixedLot);

        var eligibleFallbackLocations = usableLocations.Where(IsFallbackEligible).ToList();
        var locById = eligibleFallbackLocations.ToDictionary(l => l.Id);

        if (material.DefaultLocationId is > 0
            && (!material.DefaultWarehouseId.HasValue || material.DefaultWarehouseId.Value == warehouse.Id)
            && locById.TryGetValue(material.DefaultLocationId.Value, out var defaultLoc))
        {
            return BuildRecommendResult(
                warehouse,
                material,
                lotNo,
                qty,
                matchedRule: null,
                matchType: "material_default",
                primary: defaultLoc,
                candidates: OrderFallbackCandidates(defaultLoc, eligibleFallbackLocations, balancesByLocation),
                balancesByLocation: balancesByLocation,
                zoneCodeMap: zoneCodeMap);
        }

        var sceneDefaults = await db.Queryable<MdMaterialLocation>()
            .Where(ml => ml.HeaderId == material.Id
                         && ml.WarehouseId == warehouse.Id
                         && ml.SceneCode == MaterialLocationScenes.Inbound
                         && ml.LocationId != null)
            .OrderBy(ml => ml.Priority)
            .OrderBy(ml => ml.Sort)
            .ToListAsync(ct);

        foreach (var sd in sceneDefaults)
        {
            if (sd.LocationId.HasValue && locById.TryGetValue(sd.LocationId.Value, out var sceneLoc))
            {
                return BuildRecommendResult(
                    warehouse,
                    material,
                    lotNo,
                    qty,
                    matchedRule: null,
                    matchType: "material_default",
                    primary: sceneLoc,
                    candidates: OrderFallbackCandidates(sceneLoc, eligibleFallbackLocations, balancesByLocation),
                    balancesByLocation: balancesByLocation,
                    zoneCodeMap: zoneCodeMap);
            }
        }

        var emptyLocations = eligibleFallbackLocations
            .Where(l => IsEmptyLocation(balancesByLocation.GetValueOrDefault(l.Id)))
            .OrderBy(l => l.IsDefault ? 1 : 0)
            .ThenBy(l => l.Code, StringComparer.Ordinal)
            .ToList();

        if (emptyLocations.Count > 0)
        {
            var chosen = emptyLocations[0];
            return BuildRecommendResult(
                warehouse,
                material,
                lotNo,
                qty,
                matchedRule: null,
                matchType: "empty_location",
                primary: chosen,
                candidates: OrderFallbackCandidates(chosen, eligibleFallbackLocations, balancesByLocation),
                balancesByLocation: balancesByLocation,
                zoneCodeMap: zoneCodeMap);
        }

        if (eligibleFallbackLocations.Count == 0)
        {
            throw new BizException("目标库位及同仓均无满足禁混放策略的可用库位", 422, 422);
        }

        var fallback = eligibleFallbackLocations
            .OrderBy(l => l.IsDefault ? 1 : 0)
            .ThenBy(l => l.Code, StringComparer.Ordinal)
            .First();

        return BuildRecommendResult(
            warehouse,
            material,
            lotNo,
            qty,
            matchedRule: null,
            matchType: "warehouse_fallback",
            primary: fallback,
            candidates: OrderFallbackCandidates(fallback, eligibleFallbackLocations, balancesByLocation),
            balancesByLocation: balancesByLocation,
            zoneCodeMap: zoneCodeMap);
    }

    public async Task<ConfirmPutawayResultDto> ConfirmPutawayAsync(
        ConfirmPutawayRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.WarehouseId <= 0)
        {
            throw new BizException("必须指定上架仓库", 422, 422);
        }
        if (request.MaterialId <= 0)
        {
            throw new BizException("必须指定上架物料", 422, 422);
        }
        if (request.Qty <= 0m)
        {
            throw new BizException("上架数量必须大于 0", 422, 422);
        }

        EnsureWarehouseAccess(request.WarehouseId);

        var warehouse = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == request.WarehouseId && w.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct)
            ?? throw new BizException("指定仓库不存在或已停用", 404, 404);

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId && m.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct)
            ?? throw new BizException("指定物料不存在或已停用", 404, 404);

        MdLocation? actualLoc = null;
        if (request.ActualLocationId is > 0)
        {
            actualLoc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == request.ActualLocationId.Value)
                .FirstAsync(ct);
        }
        else if (!string.IsNullOrWhiteSpace(request.ActualLocationCode))
        {
            var code = request.ActualLocationCode.Trim();
            actualLoc = await db.Queryable<MdLocation>()
                .Where(l => l.WarehouseId == warehouse.Id && l.Code == code)
                .FirstAsync(ct);
        }

        if (actualLoc is null)
        {
            throw new BizException("实际目标上架库位不存在", 404, 404);
        }
        if (actualLoc.WarehouseId != warehouse.Id)
        {
            throw new BizException("目标库位不属于所选仓库", 422, 422);
        }
        if (actualLoc.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"库位「{actualLoc.Code}」已停用，禁止上架", 422, 422);
        }
        if (actualLoc.IsFrozen)
        {
            throw new BizException($"库位「{actualLoc.Code}」已冻结，禁止上架", 422, 422);
        }

        long? fromLocationId = request.FromLocationId is > 0 ? request.FromLocationId : null;
        if (!fromLocationId.HasValue && !string.IsNullOrWhiteSpace(request.FromLocationCode))
        {
            var fromCode = request.FromLocationCode.Trim();
            var fromLoc = await db.Queryable<MdLocation>()
                .Where(l => l.WarehouseId == warehouse.Id && l.Code == fromCode)
                .FirstAsync(ct)
                ?? throw new BizException($"源库位「{fromCode}」不存在", 404, 404);
            fromLocationId = fromLoc.Id;
        }

        var lotNo = InventoryLotHelper.NormalizeLotNo(request.LotNo);

        string? recLocCode = string.IsNullOrWhiteSpace(request.RecommendedLocationCode)
            ? null
            : request.RecommendedLocationCode.Trim();
        if (request.RecommendedLocationId is > 0 && string.IsNullOrWhiteSpace(recLocCode))
        {
            var recLoc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == request.RecommendedLocationId.Value)
                .FirstAsync(ct);
            recLocCode = recLoc?.Code;
        }

        var isOverridden = request.RecommendedLocationId is > 0
            ? request.RecommendedLocationId.Value != actualLoc.Id
            : !string.IsNullOrWhiteSpace(recLocCode)
              && !string.Equals(recLocCode, actualLoc.Code, StringComparison.OrdinalIgnoreCase);

        var (tenantId, userId) = ResolveActor();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        long? postingId = null;
        if (fromLocationId is > 0 && fromLocationId.Value != actualLoc.Id)
        {
            var idempKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
                ? $"putaway-move:{warehouse.Id}:{material.Id}:{fromLocationId.Value}:{actualLoc.Id}:{Guid.NewGuid():N}"
                : $"putaway-move:{request.IdempotencyKey.Trim()}";

            var batch = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = idempKey,
                SourcePage = string.IsNullOrWhiteSpace(request.SourcePage)
                    ? PutawayReplenishTables.PutawayLog
                    : request.SourcePage.Trim(),
                SourceId = actualLoc.Id,
                SourceNo = string.IsNullOrWhiteSpace(request.SourceNo) ? actualLoc.Code : request.SourceNo.Trim(),
                Action = "putaway",
                OccurredAt = now,
                Remark = string.IsNullOrWhiteSpace(request.Remark)
                    ? $"上架移库至 {actualLoc.Code}"
                    : request.Remark.Trim(),
                Commands =
                [
                    PostingCommand.Move(
                        new InventoryDimensionKey(material.Id, warehouse.Id, fromLocationId.Value, lotNo),
                        new InventoryDimensionKey(material.Id, warehouse.Id, actualLoc.Id, lotNo),
                        request.Qty,
                        InventoryChangeTypes.MoveOut,
                        barcodes: request.Barcodes,
                        targetChangeType: InventoryChangeTypes.MoveIn,
                        remark: isOverridden ? $"推荐覆盖上架：{request.OverrideReason?.Trim()}" : "按策略推荐上架")
                ]
            }, ct);
            postingId = batch.PostingId;
        }

        var log = new WmsPutawayLog
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now,
            IsDeleted = false,
            WarehouseId = warehouse.Id,
            MaterialId = material.Id,
            LotNo = lotNo,
            Qty = request.Qty,
            MatchedRuleId = request.MatchedRuleId is > 0 ? request.MatchedRuleId : null,
            RecommendedLocationId = request.RecommendedLocationId is > 0 ? request.RecommendedLocationId : null,
            RecommendedLocationCode = recLocCode,
            ActualLocationId = actualLoc.Id,
            ActualLocationCode = actualLoc.Code,
            IsOverridden = isOverridden,
            OverrideReason = isOverridden && !string.IsNullOrWhiteSpace(request.OverrideReason)
                ? request.OverrideReason.Trim()
                : string.IsNullOrWhiteSpace(request.OverrideReason) ? null : request.OverrideReason.Trim(),
            SourcePage = string.IsNullOrWhiteSpace(request.SourcePage) ? null : request.SourcePage.Trim(),
            SourceNo = string.IsNullOrWhiteSpace(request.SourceNo) ? null : request.SourceNo.Trim(),
            OperatorId = userId,
            OccurredAt = now
        };

        await db.Insertable(log).ExecuteCommandAsync(ct);

        var logDto = (await MapLogDtosAsync([log], ct))[0];
        return new ConfirmPutawayResultDto
        {
            Log = logDto,
            PostingId = postingId
        };
    }

    public async Task<PagedResult<PutawayLogDto>> GetLogsAsync(
        PutawayLogQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        if (query.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(query.WarehouseId.Value);
        }

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;
        var kw = query.Keyword?.Trim();

        var q = db.Queryable<WmsPutawayLog>()
            .WhereIF(hasScope, l => allowedWhIds.Contains(l.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, l => l.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.MaterialId is > 0, l => l.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.IsOverridden.HasValue, l => l.IsOverridden == query.IsOverridden!.Value)
            .WhereIF(!string.IsNullOrEmpty(kw), l =>
                l.ActualLocationCode.Contains(kw!)
                || (l.RecommendedLocationCode != null && l.RecommendedLocationCode.Contains(kw!))
                || (l.SourceNo != null && l.SourceNo.Contains(kw!))
                || (l.OverrideReason != null && l.OverrideReason.Contains(kw!)))
            .OrderByDescending(l => l.OccurredAt)
            .OrderByDescending(l => l.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(page, pageSize, total, ct);
        var dtos = await MapLogDtosAsync(rows, ct);

        return new PagedResult<PutawayLogDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    private async Task<HashSet<long>> ResolveCategoryAndAncestorIdsAsync(long? categoryId, CancellationToken ct)
    {
        var ids = new HashSet<long>();
        if (categoryId is not > 0)
        {
            return ids;
        }

        ids.Add(categoryId.Value);
        var cat = await db.Queryable<MdMaterialCategory>()
            .Where(c => c.Id == categoryId.Value)
            .FirstAsync(ct);

        if (cat is not null && !string.IsNullOrWhiteSpace(cat.TreePath))
        {
            foreach (var seg in cat.TreePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (long.TryParse(seg, out var ancId) && ancId > 0)
                {
                    ids.Add(ancId);
                }
            }
        }

        return ids;
    }

    private static IReadOnlyList<MdLocation> FilterRuleLocations(
        WmsPutawayRule rule,
        IReadOnlyList<MdLocation> usableLocations,
        IReadOnlyDictionary<long, string> zoneCodeMap)
    {
        if (rule.TargetLocationId is > 0)
        {
            return usableLocations.Where(l => l.Id == rule.TargetLocationId.Value).ToList();
        }

        if (!string.IsNullOrWhiteSpace(rule.TargetZone))
        {
            var tz = rule.TargetZone.Trim();
            return usableLocations
                .Where(l =>
                    (!string.IsNullOrWhiteSpace(l.Zone)
                     && (string.Equals(l.Zone.Trim(), tz, StringComparison.OrdinalIgnoreCase)
                         || l.Zone.Trim().StartsWith(tz, StringComparison.OrdinalIgnoreCase)))
                    || (l.ZoneId.HasValue
                        && zoneCodeMap.TryGetValue(l.ZoneId.Value, out var zCode)
                        && (string.Equals(zCode, tz, StringComparison.OrdinalIgnoreCase)
                            || zCode.StartsWith(tz, StringComparison.OrdinalIgnoreCase)))
                    || l.Code.StartsWith(tz, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return usableLocations;
    }

    private static bool SatisfiesRuleConstraints(
        WmsPutawayRule rule,
        MdLocation location,
        IReadOnlyList<InvBalance>? existingBalances,
        long targetMaterialId,
        string targetLotNo,
        decimal incomingQty)
    {
        var balances = existingBalances ?? [];
        var currentQty = balances.Sum(b => b.OnHand);

        if (rule.MaxCapacityQty.HasValue && currentQty + incomingQty > rule.MaxCapacityQty.Value)
        {
            return false;
        }

        if (!rule.AllowMixedMaterial && balances.Any(b => b.MaterialId != targetMaterialId))
        {
            return false;
        }

        if (!rule.AllowMixedLot
            && balances.Any(b => b.MaterialId == targetMaterialId
                                 && !string.Equals(b.LotNo, targetLotNo, StringComparison.Ordinal)))
        {
            return false;
        }

        // 当禁止混料且禁止混批时，也不允许在同库位混放不同物料的批号（已在 AllowMixedMaterial 处理）
        return true;
    }

    private static bool SatisfiesAggregateMixingConstraints(
        IReadOnlyList<InvBalance>? existingBalances,
        long targetMaterialId,
        string targetLotNo,
        bool enforceNoMixedMaterial,
        bool enforceNoMixedLot)
    {
        var balances = existingBalances ?? [];
        if (enforceNoMixedMaterial && balances.Any(b => b.MaterialId != targetMaterialId))
        {
            return false;
        }

        if (enforceNoMixedLot
            && balances.Any(b => b.MaterialId == targetMaterialId
                                 && !string.Equals(b.LotNo, targetLotNo, StringComparison.Ordinal)))
        {
            return false;
        }

        return true;
    }

    private static bool IsSameZone(
        MdLocation target,
        MdLocation candidate,
        IReadOnlyDictionary<long, string> zoneCodeMap)
    {
        if (target.ZoneId.HasValue && candidate.ZoneId.HasValue)
        {
            return target.ZoneId.Value == candidate.ZoneId.Value;
        }

        var targetZone = !string.IsNullOrWhiteSpace(target.Zone)
            ? target.Zone.Trim()
            : target.ZoneId.HasValue && zoneCodeMap.TryGetValue(target.ZoneId.Value, out var tz) ? tz : null;
        var candidateZone = !string.IsNullOrWhiteSpace(candidate.Zone)
            ? candidate.Zone.Trim()
            : candidate.ZoneId.HasValue && zoneCodeMap.TryGetValue(candidate.ZoneId.Value, out var cz) ? cz : null;

        return !string.IsNullOrWhiteSpace(targetZone)
            && !string.IsNullOrWhiteSpace(candidateZone)
            && string.Equals(targetZone, candidateZone, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEmptyLocation(IReadOnlyList<InvBalance>? balances)
        => balances is null || balances.All(b => b.OnHand <= 0m);

    private static IReadOnlyList<MdLocation> OrderFallbackCandidates(
        MdLocation primary,
        IReadOnlyList<MdLocation> usableLocations,
        IReadOnlyDictionary<long, List<InvBalance>> balancesByLocation)
    {
        return new[] { primary }
            .Concat(usableLocations
                .Where(l => l.Id != primary.Id)
                .OrderBy(l => IsEmptyLocation(balancesByLocation.GetValueOrDefault(l.Id)) ? 0 : 1)
                .ThenBy(l => l.IsDefault ? 1 : 0)
                .ThenBy(l => l.Code, StringComparer.Ordinal))
            .Take(10)
            .ToList();
    }

    private static PutawayRecommendResultDto BuildRecommendResult(
        MdWarehouse warehouse,
        MdMaterial material,
        string lotNo,
        decimal qty,
        WmsPutawayRule? matchedRule,
        string matchType,
        MdLocation primary,
        IReadOnlyList<MdLocation> candidates,
        IReadOnlyDictionary<long, List<InvBalance>> balancesByLocation,
        IReadOnlyDictionary<long, string> zoneCodeMap)
    {
        string? ResolveZone(MdLocation loc)
            => !string.IsNullOrWhiteSpace(loc.Zone)
                ? loc.Zone
                : loc.ZoneId.HasValue && zoneCodeMap.TryGetValue(loc.ZoneId.Value, out var zc) ? zc : null;

        return new PutawayRecommendResultDto
        {
            WarehouseId = warehouse.Id,
            WarehouseCode = warehouse.Code,
            WarehouseName = warehouse.Name,
            MaterialId = material.Id,
            MaterialCode = material.Code,
            MaterialName = material.Name,
            LotNo = lotNo,
            Qty = qty,
            MatchedRuleId = matchedRule?.Id,
            MatchedRuleCode = matchedRule?.RuleCode,
            MatchedRuleName = matchedRule?.RuleName,
            MatchType = matchType,
            RecommendedLocationId = primary.Id,
            RecommendedLocationCode = primary.Code,
            RecommendedLocationName = primary.Name,
            RecommendedZone = ResolveZone(primary),
            Candidates = candidates.Take(10).Select(c =>
            {
                var curBalances = balancesByLocation.GetValueOrDefault(c.Id);
                var curQty = curBalances?.Sum(b => b.OnHand) ?? 0m;
                return new PutawayCandidateLocationDto
                {
                    LocationId = c.Id,
                    LocationCode = c.Code,
                    LocationName = c.Name,
                    Zone = ResolveZone(c),
                    CurrentQty = curQty,
                    IsEmpty = curQty <= 0m
                };
            }).ToList()
        };
    }

    private async Task<List<PutawayRuleDto>> MapRuleDtosAsync(
        IReadOnlyList<WmsPutawayRule> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var catIds = rows.Where(r => r.MaterialCategoryId is > 0).Select(r => r.MaterialCategoryId!.Value).Distinct().ToList();
        var matIds = rows.Where(r => r.MaterialId is > 0).Select(r => r.MaterialId!.Value).Distinct().ToList();
        var ctIds = rows.Where(r => r.ContainerTypeId is > 0).Select(r => r.ContainerTypeId!.Value).Distinct().ToList();
        var locIds = rows.Where(r => r.TargetLocationId is > 0).Select(r => r.TargetLocationId!.Value).Distinct().ToList();

        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id);
        var catMap = catIds.Count > 0
            ? (await db.Queryable<MdMaterialCategory>().Where(c => catIds.Contains(c.Id)).ToListAsync(ct)).ToDictionary(c => c.Id)
            : [];
        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id)
            : [];
        var ctMap = ctIds.Count > 0
            ? (await db.Queryable<MdContainerType>().Where(c => ctIds.Contains(c.Id)).ToListAsync(ct)).ToDictionary(c => c.Id)
            : [];
        var locMap = locIds.Count > 0
            ? (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id)
            : [];

        return rows.Select(r =>
        {
            whMap.TryGetValue(r.WarehouseId, out var wh);
            MdMaterialCategory? cat = null;
            if (r.MaterialCategoryId.HasValue) catMap.TryGetValue(r.MaterialCategoryId.Value, out cat);
            MdMaterial? mat = null;
            if (r.MaterialId.HasValue) matMap.TryGetValue(r.MaterialId.Value, out mat);
            MdContainerType? ctype = null;
            if (r.ContainerTypeId.HasValue) ctMap.TryGetValue(r.ContainerTypeId.Value, out ctype);
            MdLocation? loc = null;
            if (r.TargetLocationId.HasValue) locMap.TryGetValue(r.TargetLocationId.Value, out loc);

            return new PutawayRuleDto
            {
                Id = r.Id,
                RuleCode = r.RuleCode,
                RuleName = r.RuleName,
                Priority = r.Priority,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                MaterialCategoryId = r.MaterialCategoryId,
                MaterialCategoryName = cat?.Name,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                ContainerTypeId = r.ContainerTypeId,
                ContainerTypeName = ctype?.Name,
                TargetZone = r.TargetZone,
                TargetLocationId = r.TargetLocationId,
                TargetLocationCode = loc?.Code,
                TargetLocationName = loc?.Name,
                AllowMixedMaterial = r.AllowMixedMaterial,
                AllowMixedLot = r.AllowMixedLot,
                MaxCapacityQty = r.MaxCapacityQty,
                Enabled = r.Enabled,
                Remark = r.Remark,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }

    private async Task<List<PutawayLogDto>> MapLogDtosAsync(
        IReadOnlyList<WmsPutawayLog> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var locIds = rows.Select(r => r.ActualLocationId).Distinct().ToList();
        var ruleIds = rows.Where(r => r.MatchedRuleId is > 0).Select(r => r.MatchedRuleId!.Value).Distinct().ToList();
        var opIds = rows.Where(r => r.OperatorId > 0).Select(r => r.OperatorId).Distinct().ToList();

        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id);
        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id);
        var locMap = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id);
        var ruleMap = ruleIds.Count > 0
            ? (await db.Queryable<WmsPutawayRule>().Where(r => ruleIds.Contains(r.Id)).ToListAsync(ct)).ToDictionary(r => r.Id)
            : [];
        var userMap = opIds.Count > 0
            ? (await db.Queryable<SysUser>().Where(u => opIds.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id, u => u.Name)
            : [];

        return rows.Select(r =>
        {
            whMap.TryGetValue(r.WarehouseId, out var wh);
            matMap.TryGetValue(r.MaterialId, out var mat);
            locMap.TryGetValue(r.ActualLocationId, out var loc);
            WmsPutawayRule? rule = null;
            if (r.MatchedRuleId.HasValue) ruleMap.TryGetValue(r.MatchedRuleId.Value, out rule);

            return new PutawayLogDto
            {
                Id = r.Id,
                WarehouseId = r.WarehouseId,
                WarehouseName = wh?.Name ?? string.Empty,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                LotNo = r.LotNo,
                Qty = r.Qty,
                MatchedRuleId = r.MatchedRuleId,
                MatchedRuleCode = rule?.RuleCode,
                RecommendedLocationId = r.RecommendedLocationId,
                RecommendedLocationCode = r.RecommendedLocationCode,
                ActualLocationId = r.ActualLocationId,
                ActualLocationCode = r.ActualLocationCode,
                ActualLocationName = loc?.Name ?? r.ActualLocationCode,
                IsOverridden = r.IsOverridden,
                OverrideReason = r.OverrideReason,
                SourcePage = r.SourcePage,
                SourceNo = r.SourceNo,
                OperatorId = r.OperatorId,
                OperatorName = userMap.TryGetValue(r.OperatorId, out var opName) ? opName : null,
                OccurredAt = r.OccurredAt
            };
        }).ToList();
    }

    private bool TryGetRestrictedWarehouses(out IReadOnlyList<long> allowedWarehouseIds)
    {
        if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses)
        {
            allowedWarehouseIds = dataScopeContext.Current.AllowedWarehouseIds;
            return true;
        }

        allowedWarehouseIds = [];
        return false;
    }

    private void EnsureWarehouseAccess(long warehouseId)
    {
        if (TryGetRestrictedWarehouses(out _) && !dataScopeContext!.Current.HasWarehouseAccess(warehouseId))
        {
            throw new BizException("当前用户无权操作所选仓库的上架数据", 403, 403);
        }
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);
}
