using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.System.Tasks.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点服务实现（B2-03）：
/// 1) 物料 ABC 分类维护与按近 N 天出库流水帕累托自动分级；
/// 2) 循环盘点策略规则维护；
/// 3) 按周期自动生成 100% 兼容 <c>stk_plan</c> 的抽盘计划单（同日幂等）；
/// 4) 盘点差异超阈值复盘评估并联动 <c>SysTask</c> 任务中心生成复盘待办。
/// </summary>
public sealed class CycleCountService(
    ISqlSugarClient db,
    IDocumentCommands documentCommands,
    ITaskService taskService,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : ICycleCountService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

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
            throw new BizException("当前用户无权操作所选仓库的循环盘点数据", 403, 403);
        }
    }

    public async Task<PagedResult<MaterialAbcDto>> GetAbcListAsync(
        CycleCountAbcQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        if (query.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(query.WarehouseId.Value);
        }

        string? abcFilter = null;
        if (!string.IsNullOrWhiteSpace(query.AbcClass))
        {
            if (!CycleCountAbcClasses.IsValid(query.AbcClass))
            {
                throw new BizException("ABC 分类仅支持 A、B、C", 422, 422);
            }
            abcFilter = CycleCountAbcClasses.Normalize(query.AbcClass);
        }

        List<long>? keywordMatIds = null;
        var keyword = query.Keyword?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(keyword) || m.Name.Contains(keyword))
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (keywordMatIds.Count == 0)
            {
                return new PagedResult<MaterialAbcDto>
                {
                    Items = [],
                    Total = 0,
                    Page = query.Page,
                    PageSize = query.PageSize
                };
            }
        }

        var today = _timeProvider.GetUtcNow().UtcDateTime.Date;
        var sugarQuery = db.Queryable<WmsMaterialAbc>()
            .WhereIF(hasScope, a => a.WarehouseId == null || allowedWhIds.Contains(a.WarehouseId.Value))
            .WhereIF(query.WarehouseId is > 0, a => a.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(abcFilter is not null, a => a.AbcClass == abcFilter!)
            .WhereIF(query.DueOnly, a => a.NextCountDate == null || a.NextCountDate <= today)
            .WhereIF(keywordMatIds is not null, a => keywordMatIds!.Contains(a.MaterialId))
            .OrderBy(a => a.AbcClass)
            .OrderBy(a => a.NextCountDate)
            .OrderBy(a => a.MaterialId);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapAbcDtosAsync(rows, today, ct);

        return new PagedResult<MaterialAbcDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<MaterialAbcDto> UpsertAbcAsync(
        UpsertMaterialAbcRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.MaterialId <= 0)
        {
            throw new BizException("物料 ID 无效", 422, 422);
        }

        if (!CycleCountAbcClasses.IsValid(request.AbcClass))
        {
            throw new BizException("ABC 分类仅支持 A、B、C", 422, 422);
        }

        var mat = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        if (request.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(request.WarehouseId.Value);
            var whExists = await db.Queryable<MdWarehouse>()
                .AnyAsync(w => w.Id == request.WarehouseId.Value, ct);
            if (!whExists)
            {
                throw new BizException("指定仓库不存在", 404, 404);
            }
        }

        var abcClass = CycleCountAbcClasses.Normalize(request.AbcClass);
        var cycleDays = request.CycleDays ?? CycleCountAbcClasses.GetDefaultCycleDays(abcClass);
        if (cycleDays <= 0)
        {
            throw new BizException("盘点周期天数必须大于 0", 422, 422);
        }

        var thresholdQty = request.VarianceThresholdQty ?? 0m;
        var thresholdPct = request.VarianceThresholdPct ?? CycleCountAbcClasses.GetDefaultVarianceThresholdPct(abcClass);
        if (thresholdQty < 0m || thresholdPct < 0m)
        {
            throw new BizException("差异复盘阈值不能为负数", 422, 422);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var today = now.Date;

        var whId = request.WarehouseId is > 0 ? request.WarehouseId : null;
        var existing = await db.Queryable<WmsMaterialAbc>()
            .Where(a => a.MaterialId == mat.Id)
            .WhereIF(whId.HasValue, a => a.WarehouseId == whId!.Value)
            .WhereIF(!whId.HasValue, a => a.WarehouseId == null)
            .FirstAsync(ct);

        if (existing is null)
        {
            existing = new WmsMaterialAbc
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                WarehouseId = whId,
                MaterialId = mat.Id,
                AbcClass = abcClass,
                CycleDays = cycleDays,
                VarianceThresholdQty = thresholdQty,
                VarianceThresholdPct = thresholdPct,
                LastCountedAt = null,
                NextCountDate = request.NextCountDate?.Date ?? today,
                AutoClassified = false,
                Remark = request.Remark?.Trim(),
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(existing).ExecuteCommandAsync(ct);
        }
        else
        {
            existing.AbcClass = abcClass;
            existing.CycleDays = cycleDays;
            existing.VarianceThresholdQty = thresholdQty;
            existing.VarianceThresholdPct = thresholdPct;
            existing.NextCountDate = request.NextCountDate?.Date
                ?? (existing.LastCountedAt.HasValue
                    ? existing.LastCountedAt.Value.Date.AddDays(cycleDays)
                    : today);
            existing.AutoClassified = false;
            existing.Remark = request.Remark?.Trim();
            existing.UpdatedAt = now;

            await db.Updateable(existing)
                .UpdateColumns(a => new
                {
                    a.AbcClass,
                    a.CycleDays,
                    a.VarianceThresholdQty,
                    a.VarianceThresholdPct,
                    a.NextCountDate,
                    a.AutoClassified,
                    a.Remark,
                    a.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        return (await MapAbcDtosAsync([existing], today, ct))[0];
    }

    public async Task<RecalculateAbcResultDto> RecalculateAbcAsync(
        RecalculateAbcRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.LookbackDays <= 0)
        {
            throw new BizException("统计回溯天数必须大于 0", 422, 422);
        }

        if (request.ClassAThresholdPct <= 0m || request.ClassBThresholdPct <= request.ClassAThresholdPct || request.ClassBThresholdPct > 1m)
        {
            throw new BizException("帕累托分级占比阈值区间无效（需满足 0 < A < B <= 1）", 422, 422);
        }

        if (request.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(request.WarehouseId.Value);
        }

        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var today = now.Date;
        var since = now.AddDays(-request.LookbackDays);
        var targetWhId = request.WarehouseId is > 0 ? request.WarehouseId : null;

        var outboundLedgers = await db.Queryable<InvLedger>()
            .Where(l => l.Direction == InventoryDirections.Out && l.OccurredAt >= since)
            .WhereIF(targetWhId.HasValue, l => l.WarehouseId == targetWhId!.Value)
            .WhereIF(hasScope, l => allowedWhIds.Contains(l.WarehouseId))
            .ToListAsync(ct);

        var inStockBalances = await db.Queryable<InvBalance>()
            .Where(b => b.OnHand > 0m)
            .WhereIF(targetWhId.HasValue, b => b.WarehouseId == targetWhId!.Value)
            .WhereIF(hasScope, b => allowedWhIds.Contains(b.WarehouseId))
            .ToListAsync(ct);

        var existingAbcRows = await db.Queryable<WmsMaterialAbc>()
            .WhereIF(targetWhId.HasValue, a => a.WarehouseId == targetWhId!.Value)
            .WhereIF(!targetWhId.HasValue, a => a.WarehouseId == null)
            .ToListAsync(ct);

        var existingByMat = existingAbcRows
            .GroupBy(a => a.MaterialId)
            .ToDictionary(g => g.Key, g => g.First());

        var enabledRules = await db.Queryable<WmsCycleCountRule>()
            .Where(r => r.Enabled)
            .WhereIF(targetWhId.HasValue, r => r.WarehouseId == null || r.WarehouseId == targetWhId!.Value)
            .WhereIF(!targetWhId.HasValue, r => r.WarehouseId == null)
            .ToListAsync(ct);

        var useFrequency = string.Equals(request.Metric?.Trim(), "frequency", StringComparison.OrdinalIgnoreCase);

        var statsByMat = outboundLedgers
            .GroupBy(l => l.MaterialId)
            .ToDictionary(
                g => g.Key,
                g => (Qty: g.Sum(x => x.Qty), Freq: g.Count()));

        var allMaterialIds = statsByMat.Keys
            .Union(inStockBalances.Select(b => b.MaterialId))
            .Union(existingByMat.Keys)
            .Distinct()
            .ToList();

        if (allMaterialIds.Count == 0)
        {
            return new RecalculateAbcResultDto
            {
                TotalEvaluated = 0,
                CalculatedAt = now
            };
        }

        var scored = allMaterialIds
            .Select(matId =>
            {
                var (qty, freq) = statsByMat.TryGetValue(matId, out var s) ? s : (0m, 0);
                var score = useFrequency ? freq : qty;
                return (MaterialId: matId, Score: score, Freq: freq);
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Freq)
            .ThenBy(x => x.MaterialId)
            .ToList();

        var totalScore = scored.Sum(x => x.Score);
        var cumulative = 0m;

        var toInsert = new List<WmsMaterialAbc>();
        var toUpdate = new List<WmsMaterialAbc>();
        int countA = 0, countB = 0, countC = 0, skippedManual = 0;

        foreach (var item in scored)
        {
            string abcClass;
            if (item.Score <= 0m || totalScore <= 0m)
            {
                abcClass = CycleCountAbcClasses.C;
            }
            else
            {
                var prevRatio = cumulative / totalScore;
                if (prevRatio < request.ClassAThresholdPct)
                {
                    abcClass = CycleCountAbcClasses.A;
                }
                else if (prevRatio < request.ClassBThresholdPct)
                {
                    abcClass = CycleCountAbcClasses.B;
                }
                else
                {
                    abcClass = CycleCountAbcClasses.C;
                }
                cumulative += item.Score;
            }

            if (abcClass == CycleCountAbcClasses.A) countA++;
            else if (abcClass == CycleCountAbcClasses.B) countB++;
            else countC++;

            var matchedRule = ResolveBestRule(enabledRules, targetWhId, abcClass);
            var cycleDays = matchedRule?.CycleDays ?? CycleCountAbcClasses.GetDefaultCycleDays(abcClass);
            var thresholdQty = matchedRule?.VarianceThresholdQty ?? 0m;
            var thresholdPct = matchedRule?.VarianceThresholdPct ?? CycleCountAbcClasses.GetDefaultVarianceThresholdPct(abcClass);

            if (existingByMat.TryGetValue(item.MaterialId, out var existing))
            {
                if (!existing.AutoClassified && !request.OverwriteManual)
                {
                    skippedManual++;
                    continue;
                }

                existing.AbcClass = abcClass;
                existing.CycleDays = cycleDays;
                existing.VarianceThresholdQty = thresholdQty;
                existing.VarianceThresholdPct = thresholdPct;
                existing.AutoClassified = true;
                existing.NextCountDate = existing.LastCountedAt.HasValue
                    ? existing.LastCountedAt.Value.Date.AddDays(cycleDays)
                    : today;
                existing.UpdatedAt = now;
                toUpdate.Add(existing);
            }
            else
            {
                toInsert.Add(new WmsMaterialAbc
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    WarehouseId = targetWhId,
                    MaterialId = item.MaterialId,
                    AbcClass = abcClass,
                    CycleDays = cycleDays,
                    VarianceThresholdQty = thresholdQty,
                    VarianceThresholdPct = thresholdPct,
                    LastCountedAt = null,
                    NextCountDate = today,
                    AutoClassified = true,
                    Remark = $"帕累托自动分类（回溯 {request.LookbackDays} 天）",
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }

        if (toUpdate.Count > 0)
        {
            await db.Updateable(toUpdate)
                .UpdateColumns(a => new
                {
                    a.AbcClass,
                    a.CycleDays,
                    a.VarianceThresholdQty,
                    a.VarianceThresholdPct,
                    a.AutoClassified,
                    a.NextCountDate,
                    a.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }

        return new RecalculateAbcResultDto
        {
            TotalEvaluated = scored.Count,
            ClassACount = countA,
            ClassBCount = countB,
            ClassCCount = countC,
            SkippedManualCount = skippedManual,
            CalculatedAt = now
        };
    }

    public async Task<IReadOnlyList<CycleCountRuleDto>> GetRulesAsync(
        long? warehouseId = null,
        CancellationToken ct = default)
    {
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        if (warehouseId is > 0)
        {
            EnsureWarehouseAccess(warehouseId.Value);
        }

        var rows = await db.Queryable<WmsCycleCountRule>()
            .WhereIF(hasScope, r => r.WarehouseId == null || allowedWhIds.Contains(r.WarehouseId.Value))
            .WhereIF(warehouseId is > 0, r => r.WarehouseId == warehouseId!.Value)
            .OrderBy(r => r.AbcClass)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        var whIds = rows.Where(r => r.WarehouseId.HasValue).Select(r => r.WarehouseId!.Value).Distinct().ToList();
        var warehouses = whIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        return rows.Select(r =>
        {
            MdWarehouse? wh = null;
            if (r.WarehouseId.HasValue)
            {
                warehouses.TryGetValue(r.WarehouseId.Value, out wh);
            }
            return new CycleCountRuleDto
            {
                Id = r.Id,
                RuleName = r.RuleName,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code,
                WarehouseName = wh?.Name,
                AbcClass = r.AbcClass,
                CycleDays = r.CycleDays,
                MaxItemsPerPlan = r.MaxItemsPerPlan,
                VarianceThresholdQty = r.VarianceThresholdQty,
                VarianceThresholdPct = r.VarianceThresholdPct,
                Enabled = r.Enabled,
                LastRunAt = r.LastRunAt,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }

    public async Task<CycleCountRuleDto> SaveRuleAsync(
        SaveCycleCountRuleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.RuleName))
        {
            throw new BizException("策略规则名称不能为空", 422, 422);
        }

        if (!CycleCountAbcClasses.IsValid(request.AbcClass))
        {
            throw new BizException("ABC 分类仅支持 A、B、C", 422, 422);
        }

        if (request.CycleDays <= 0 || request.MaxItemsPerPlan <= 0)
        {
            throw new BizException("盘点周期天数与单次最大抽盘条数必须大于 0", 422, 422);
        }

        if (request.VarianceThresholdQty < 0m || request.VarianceThresholdPct < 0m)
        {
            throw new BizException("差异复盘阈值不能为负数", 422, 422);
        }

        var whId = request.WarehouseId is > 0 ? request.WarehouseId : null;
        if (whId.HasValue)
        {
            EnsureWarehouseAccess(whId.Value);
            var whExists = await db.Queryable<MdWarehouse>().AnyAsync(w => w.Id == whId.Value, ct);
            if (!whExists)
            {
                throw new BizException("指定仓库不存在", 404, 404);
            }
        }

        var abcClass = CycleCountAbcClasses.Normalize(request.AbcClass);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        WmsCycleCountRule entity;
        if (request.Id is > 0)
        {
            entity = await db.Queryable<WmsCycleCountRule>()
                .Where(r => r.Id == request.Id.Value)
                .FirstAsync(ct)
                ?? throw new BizException("循环盘点策略规则不存在", 404, 404);

            if (entity.WarehouseId is > 0)
            {
                EnsureWarehouseAccess(entity.WarehouseId.Value);
            }

            entity.RuleName = request.RuleName.Trim();
            entity.WarehouseId = whId;
            entity.AbcClass = abcClass;
            entity.CycleDays = request.CycleDays;
            entity.MaxItemsPerPlan = request.MaxItemsPerPlan;
            entity.VarianceThresholdQty = request.VarianceThresholdQty;
            entity.VarianceThresholdPct = request.VarianceThresholdPct;
            entity.Enabled = request.Enabled;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(r => new
                {
                    r.RuleName,
                    r.WarehouseId,
                    r.AbcClass,
                    r.CycleDays,
                    r.MaxItemsPerPlan,
                    r.VarianceThresholdQty,
                    r.VarianceThresholdPct,
                    r.Enabled,
                    r.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }
        else
        {
            entity = new WmsCycleCountRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                RuleName = request.RuleName.Trim(),
                WarehouseId = whId,
                AbcClass = abcClass,
                CycleDays = request.CycleDays,
                MaxItemsPerPlan = request.MaxItemsPerPlan,
                VarianceThresholdQty = request.VarianceThresholdQty,
                VarianceThresholdPct = request.VarianceThresholdPct,
                Enabled = request.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(entity).ExecuteCommandAsync(ct);
        }

        MdWarehouse? wh = whId.HasValue
            ? await db.Queryable<MdWarehouse>().Where(w => w.Id == whId.Value).FirstAsync(ct)
            : null;

        return new CycleCountRuleDto
        {
            Id = entity.Id,
            RuleName = entity.RuleName,
            WarehouseId = entity.WarehouseId,
            WarehouseCode = wh?.Code,
            WarehouseName = wh?.Name,
            AbcClass = entity.AbcClass,
            CycleDays = entity.CycleDays,
            MaxItemsPerPlan = entity.MaxItemsPerPlan,
            VarianceThresholdQty = entity.VarianceThresholdQty,
            VarianceThresholdPct = entity.VarianceThresholdPct,
            Enabled = entity.Enabled,
            LastRunAt = entity.LastRunAt,
            UpdatedAt = entity.UpdatedAt
        };
    }

    public async Task DeleteRuleAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<WmsCycleCountRule>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("循环盘点策略规则不存在", 404, 404);

        if (entity.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(entity.WarehouseId.Value);
        }

        entity.IsDeleted = true;
        entity.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        await db.Updateable(entity).UpdateColumns(r => new { r.IsDeleted, r.UpdatedAt }).ExecuteCommandAsync(ct);
    }

    public async Task<GenerateDueCycleCountResultDto> GenerateDuePlansAsync(
        GenerateDueCycleCountRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? abcFilter = null;
        if (!string.IsNullOrWhiteSpace(request.AbcClass))
        {
            if (!CycleCountAbcClasses.IsValid(request.AbcClass))
            {
                throw new BizException("ABC 分类仅支持 A、B、C", 422, 422);
            }
            abcFilter = CycleCountAbcClasses.Normalize(request.AbcClass);
        }

        WmsCycleCountRule? explicitRule = null;
        if (request.RuleId is > 0)
        {
            explicitRule = await db.Queryable<WmsCycleCountRule>()
                .Where(r => r.Id == request.RuleId.Value)
                .FirstAsync(ct)
                ?? throw new BizException("指定的循环盘点规则不存在", 404, 404);

            abcFilter ??= explicitRule.AbcClass;
        }

        var effectiveWhFilter = request.WarehouseId is > 0
            ? request.WarehouseId
            : explicitRule?.WarehouseId;

        if (effectiveWhFilter is > 0)
        {
            EnsureWarehouseAccess(effectiveWhFilter.Value);
        }

        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var today = (request.AsOfDate ?? now).Date;
        var runDateStr = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var userId = currentUser.UserId ?? 0;

        List<long> targetWarehouseIds;
        if (effectiveWhFilter is > 0)
        {
            targetWarehouseIds = [effectiveWhFilter.Value];
        }
        else
        {
            targetWarehouseIds = await db.Queryable<InvBalance>()
                .Where(b => b.OnHand > 0m)
                .WhereIF(hasScope, b => allowedWhIds.Contains(b.WarehouseId))
                .GroupBy(b => b.WarehouseId)
                .Select(b => b.WarehouseId)
                .ToListAsync(ct);
        }

        if (targetWarehouseIds.Count == 0)
        {
            return new GenerateDueCycleCountResultDto { RunDate = today };
        }

        var warehouses = (await db.Queryable<MdWarehouse>()
                .Where(w => targetWarehouseIds.Contains(w.Id) && w.Status == MasterDataStatus.Enabled)
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var allAbcRows = await db.Queryable<WmsMaterialAbc>().ToListAsync(ct);
        var allRules = await db.Queryable<WmsCycleCountRule>().Where(r => r.Enabled).ToListAsync(ct);

        var plans = new List<GeneratedCyclePlanInfoDto>();
        var generatedCount = 0;
        var skippedIdempotentCount = 0;
        var totalItemCount = 0;
        var abcKey = abcFilter ?? "ALL";

        foreach (var whId in targetWarehouseIds)
        {
            if (!warehouses.TryGetValue(whId, out var warehouse))
            {
                continue;
            }

            // 同日同仓同分类防重复生单幂等检查
            var existingLog = await db.Queryable<WmsCycleCountRunLog>()
                .Where(l => l.WarehouseId == whId && l.RunDate == runDateStr && l.AbcClass == abcKey)
                .WhereIF(explicitRule is not null, l => l.RuleId == explicitRule!.Id)
                .OrderByDescending(l => l.Id)
                .FirstAsync(ct);

            if (existingLog is not null)
            {
                var planStillExists = await db.Queryable<WmsStkPlanHeader>()
                    .AnyAsync(p => p.Id == existingLog.GeneratedPlanId, ct);
                if (planStillExists)
                {
                    skippedIdempotentCount++;
                    plans.Add(new GeneratedCyclePlanInfoDto
                    {
                        WarehouseId = whId,
                        WarehouseName = warehouse.Name,
                        PlanId = existingLog.GeneratedPlanId,
                        PlanNo = existingLog.GeneratedPlanNo,
                        AbcClass = abcKey,
                        ItemCount = existingLog.ItemCount,
                        AlreadyGeneratedToday = true
                    });
                    continue;
                }
            }

            var balances = await db.Queryable<InvBalance>()
                .Where(b => b.WarehouseId == whId && b.OnHand > 0m)
                .OrderBy(b => b.MaterialId)
                .OrderBy(b => b.LocationId)
                .OrderBy(b => b.LotNo)
                .OrderBy(b => b.Id)
                .ToListAsync(ct);

            if (balances.Count == 0)
            {
                continue;
            }

            var matIds = balances.Select(b => b.MaterialId).Distinct().ToList();
            var materials = (await db.Queryable<MdMaterial>()
                    .Where(m => matIds.Contains(m.Id) && m.Status == MasterDataStatus.Enabled)
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

            var validLocationIds = (await db.Queryable<MdLocation>()
                    .Where(l => l.WarehouseId == whId && l.Status == MasterDataStatus.Enabled)
                    .Select(l => l.Id)
                    .ToListAsync(ct))
                .ToHashSet();

            var abcByMat = BuildAbcLookupForWarehouse(allAbcRows, whId);

            var candidates = new List<(InvBalance Balance, MdMaterial Material, WmsMaterialAbc? Abc, string AbcClass, int CycleDays, DateTime PriorityDate)>();
            foreach (var bal in balances)
            {
                if (!materials.TryGetValue(bal.MaterialId, out var mat) || !validLocationIds.Contains(bal.LocationId))
                {
                    continue;
                }

                abcByMat.TryGetValue(bal.MaterialId, out var abc);
                var matAbcClass = abc?.AbcClass ?? CycleCountAbcClasses.C;

                if (abcFilter is not null && !string.Equals(matAbcClass, abcFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var isDue = abc is null || abc.NextCountDate is null || abc.NextCountDate.Value.Date <= today;
                if (!isDue)
                {
                    continue;
                }

                var rule = explicitRule ?? ResolveBestRule(allRules, whId, matAbcClass);
                var cycleDays = abc?.CycleDays ?? rule?.CycleDays ?? CycleCountAbcClasses.GetDefaultCycleDays(matAbcClass);
                var priorityDate = abc?.NextCountDate?.Date ?? DateTime.MinValue;
                candidates.Add((bal, mat, abc, matAbcClass, cycleDays, priorityDate));
            }

            if (candidates.Count == 0)
            {
                continue;
            }

            var maxItems = request.MaxItemsPerPlan
                ?? explicitRule?.MaxItemsPerPlan
                ?? (abcFilter is not null ? ResolveBestRule(allRules, whId, abcFilter)?.MaxItemsPerPlan : null)
                ?? 50;
            if (maxItems <= 0)
            {
                maxItems = 50;
            }

            var selected = candidates
                .OrderBy(c => c.PriorityDate)
                .ThenBy(c => c.AbcClass)
                .ThenBy(c => c.Balance.MaterialId)
                .ThenBy(c => c.Balance.LocationId)
                .ThenBy(c => c.Balance.LotNo)
                .Take(maxItems)
                .ToList();

            var distinctLocIds = selected
                .Select(s => s.Balance.LocationId)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            var doc = new DocumentAggregate
            {
                WarehouseId = whId,
                Remark = $"循环盘点自动生成（日期：{runDateStr}，分类：{abcKey}）",
                ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["scope"] = StocktakeScopes.Partial,
                    ["freeze_enabled"] = request.FreezeEnabled,
                    ["plan_date"] = today,
                    ["location_ids_json"] = JsonSerializer.Serialize(distinctLocIds)
                }
            };

            var sort = 1;
            foreach (var item in selected)
            {
                var line = new DocumentLine
                {
                    Sort = sort++,
                    MaterialId = item.Balance.MaterialId,
                    UomId = item.Material.StockUomId > 0 ? item.Material.StockUomId : null,
                    Qty = item.Balance.OnHand,
                    WarehouseId = item.Balance.WarehouseId,
                    LocationId = item.Balance.LocationId,
                    LotNo = item.Balance.LotNo,
                    Remark = $"ABC:{item.AbcClass} 周期:{item.CycleDays}天"
                };
                line.ExtraFields["book_qty"] = item.Balance.OnHand;
                line.ExtraFields["diff_qty"] = 0m;
                doc.AddLine(line);
            }

            var idempKey = $"cycle-count:{whId}:{runDateStr}:{abcKey}:{explicitRule?.Id ?? 0}";
            var saveResult = await documentCommands.SaveAsync(new DocumentSaveRequest
            {
                DocType = StocktakeDocTypes.Plan,
                Document = doc,
                IdempotencyKey = idempKey
            }, ct);

            var planId = saveResult.Document.Id;
            var planNo = saveResult.Document.DocNo;

            if (request.AutoAudit)
            {
                await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                {
                    DocType = StocktakeDocTypes.Plan,
                    DocumentId = planId,
                    Action = DocAction.Confirm,
                    IdempotencyKey = $"{idempKey}:confirm"
                }, ct);

                await documentCommands.ExecuteActionAsync(new DocumentActionRequest
                {
                    DocType = StocktakeDocTypes.Plan,
                    DocumentId = planId,
                    Action = DocAction.Audit,
                    IdempotencyKey = $"{idempKey}:audit"
                }, ct);
            }

            // 更新已纳入盘点的物料上次盘点日期与下次到期日
            var updatedMatIds = new HashSet<long>();
            foreach (var item in selected)
            {
                if (!updatedMatIds.Add(item.Balance.MaterialId))
                {
                    continue;
                }

                var nextDate = today.AddDays(item.CycleDays);
                if (item.Abc is not null)
                {
                    item.Abc.LastCountedAt = now;
                    item.Abc.NextCountDate = nextDate;
                    item.Abc.UpdatedAt = now;
                    await db.Updateable(item.Abc)
                        .UpdateColumns(a => new { a.LastCountedAt, a.NextCountDate, a.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
                else
                {
                    var newAbc = new WmsMaterialAbc
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        WarehouseId = whId,
                        MaterialId = item.Balance.MaterialId,
                        AbcClass = item.AbcClass,
                        CycleDays = item.CycleDays,
                        VarianceThresholdQty = 0m,
                        VarianceThresholdPct = CycleCountAbcClasses.GetDefaultVarianceThresholdPct(item.AbcClass),
                        LastCountedAt = now,
                        NextCountDate = nextDate,
                        AutoClassified = true,
                        Remark = "循环盘点首次生单初始化",
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    await db.Insertable(newAbc).ExecuteCommandAsync(ct);
                }
            }

            if (explicitRule is not null)
            {
                explicitRule.LastRunAt = now;
                explicitRule.UpdatedAt = now;
                await db.Updateable(explicitRule)
                    .UpdateColumns(r => new { r.LastRunAt, r.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            var runLog = new WmsCycleCountRunLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                RuleId = explicitRule?.Id,
                WarehouseId = whId,
                AbcClass = abcKey,
                GeneratedPlanId = planId,
                GeneratedPlanNo = planNo,
                ItemCount = selected.Count,
                RunAt = now,
                RunDate = runDateStr,
                TriggeredBy = userId,
                Remark = $"自动生成标准盘点计划单 {planNo}",
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(runLog).ExecuteCommandAsync(ct);

            generatedCount++;
            totalItemCount += selected.Count;
            plans.Add(new GeneratedCyclePlanInfoDto
            {
                WarehouseId = whId,
                WarehouseName = warehouse.Name,
                PlanId = planId,
                PlanNo = planNo,
                AbcClass = abcKey,
                ItemCount = selected.Count,
                AlreadyGeneratedToday = false
            });
        }

        return new GenerateDueCycleCountResultDto
        {
            RunDate = today,
            GeneratedCount = generatedCount,
            SkippedIdempotentCount = skippedIdempotentCount,
            TotalItemCount = totalItemCount,
            Plans = plans
        };
    }

    public async Task<PagedResult<CycleCountRunLogDto>> GetRunLogsAsync(
        CycleCountRunLogQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        if (query.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(query.WarehouseId.Value);
        }

        var abcFilter = string.IsNullOrWhiteSpace(query.AbcClass) ? null : query.AbcClass.Trim().ToUpperInvariant();
        var sugarQuery = db.Queryable<WmsCycleCountRunLog>()
            .WhereIF(hasScope, l => allowedWhIds.Contains(l.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, l => l.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(abcFilter is not null, l => l.AbcClass == abcFilter!)
            .OrderByDescending(l => l.RunAt)
            .OrderByDescending(l => l.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var userIds = rows.Where(r => r.TriggeredBy > 0).Select(r => r.TriggeredBy).Distinct().ToList();

        var warehouses = whIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var userNames = userIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<SysUser>().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.Name }).ToListAsync(ct))
                .ToDictionary(u => u.Id, u => u.Name);

        var items = rows.Select(r =>
        {
            warehouses.TryGetValue(r.WarehouseId, out var wh);
            userNames.TryGetValue(r.TriggeredBy, out var userName);
            return new CycleCountRunLogDto
            {
                Id = r.Id,
                RuleId = r.RuleId,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                AbcClass = r.AbcClass,
                GeneratedPlanId = r.GeneratedPlanId,
                GeneratedPlanNo = r.GeneratedPlanNo,
                ItemCount = r.ItemCount,
                RunAt = r.RunAt,
                RunDate = r.RunDate,
                TriggeredBy = r.TriggeredBy,
                TriggeredByName = userName,
                Remark = r.Remark
            };
        }).ToList();

        return new PagedResult<CycleCountRunLogDto>
        {
            Items = items,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<CycleCountVarianceEvalResultDto> EvaluateVarianceAsync(
        long planId,
        EvaluateVarianceRequest? request = null,
        CancellationToken ct = default)
    {
        if (planId <= 0)
        {
            throw new BizException("盘点计划单 ID 无效", 422, 422);
        }

        var plan = await db.Queryable<WmsStkPlanHeader>()
            .Where(h => h.Id == planId)
            .FirstAsync(ct)
            ?? throw new BizException($"盘点计划单 {planId} 不存在", 404, 404);

        var warehouseId = plan.WarehouseId ?? 0;
        if (warehouseId > 0)
        {
            EnsureWarehouseAccess(warehouseId);
        }

        var lines = await db.Queryable<WmsStkPlanLine>()
            .Where(l => l.HeaderId == plan.Id)
            .OrderBy(l => l.Sort)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var matIds = lines.Select(l => l.MaterialId).Distinct().ToList();
        var locIds = lines.Where(l => l.LocationId is > 0).Select(l => l.LocationId!.Value).Distinct().ToList();

        var materials = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var locations = locIds.Count == 0
            ? new Dictionary<long, MdLocation>()
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct))
                .ToDictionary(l => l.Id);

        var abcRows = matIds.Count == 0
            ? []
            : await db.Queryable<WmsMaterialAbc>().Where(a => matIds.Contains(a.MaterialId)).ToListAsync(ct);
        var abcByMat = BuildAbcLookupForWarehouse(abcRows, warehouseId);
        var enabledRules = await db.Queryable<WmsCycleCountRule>().Where(r => r.Enabled).ToListAsync(ct);

        var evalLines = new List<CycleCountVarianceLineEvalDto>(lines.Count);
        var exceededLineIds = new List<long>();

        foreach (var line in lines)
        {
            materials.TryGetValue(line.MaterialId, out var mat);
            MdLocation? loc = null;
            if (line.LocationId is > 0)
            {
                locations.TryGetValue(line.LocationId.Value, out loc);
            }

            abcByMat.TryGetValue(line.MaterialId, out var abc);
            var abcClass = abc?.AbcClass ?? CycleCountAbcClasses.C;
            var rule = ResolveBestRule(enabledRules, warehouseId, abcClass);

            var thresholdQty = abc?.VarianceThresholdQty ?? rule?.VarianceThresholdQty ?? 0m;
            var thresholdPct = abc?.VarianceThresholdPct ?? rule?.VarianceThresholdPct ?? CycleCountAbcClasses.GetDefaultVarianceThresholdPct(abcClass);

            var countedQty = line.FinalCountQty ?? line.RecountQty ?? line.FirstCountQty ?? line.BookQty;
            var diffQty = countedQty - line.BookQty;
            var absDiff = Math.Abs(diffQty);
            var diffPct = line.BookQty > 0m
                ? Math.Round(absDiff / line.BookQty, 6, MidpointRounding.AwayFromZero)
                : (absDiff > 0m ? 1m : 0m);

            var exceedsQty = thresholdQty > 0m && absDiff > thresholdQty;
            var exceedsPct = thresholdPct > 0m && diffPct > thresholdPct;
            var needsRecount = absDiff > 0m && (exceedsQty || exceedsPct);

            string? reason = null;
            if (needsRecount)
            {
                exceededLineIds.Add(line.Id);
                var reasons = new List<string>();
                if (exceedsQty) reasons.Add($"差异数量 {absDiff:0.##} > 阈值 {thresholdQty:0.##}");
                if (exceedsPct) reasons.Add($"差异比例 {diffPct:P2} > 阈值 {thresholdPct:P2}");
                reason = string.Join("；", reasons);
            }

            evalLines.Add(new CycleCountVarianceLineEvalDto
            {
                LineId = line.Id,
                MaterialId = line.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                LocationId = line.LocationId,
                LocationCode = loc?.Code,
                LotNo = line.LotNo ?? string.Empty,
                AbcClass = abcClass,
                BookQty = line.BookQty,
                CountedQty = countedQty,
                DiffQty = diffQty,
                DiffPct = diffPct,
                VarianceThresholdQty = thresholdQty,
                VarianceThresholdPct = thresholdPct,
                NeedsRecount = needsRecount,
                Reason = reason
            });
        }

        long? createdTaskId = null;
        if (exceededLineIds.Count > 0)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;

            // 若已有盘点差异单，同步回写其复盘标记
            var diffHeader = await db.Queryable<WmsStkDiffHeader>()
                .Where(d => d.StocktakeId == plan.Id)
                .FirstAsync(ct);

            if (diffHeader is not null)
            {
                await db.Updateable<WmsStkDiffHeader>()
                    .SetColumns(d => new WmsStkDiffHeader { HasRecountRequired = true, UpdatedAt = now })
                    .Where(d => d.Id == diffHeader.Id)
                    .ExecuteCommandAsync(ct);

                await db.Updateable<WmsStkDiffLine>()
                    .SetColumns(l => new WmsStkDiffLine { RecountRequired = true, UpdatedAt = now })
                    .Where(l => l.HeaderId == diffHeader.Id && l.SourceLineId != null && exceededLineIds.Contains(l.SourceLineId.Value))
                    .ExecuteCommandAsync(ct);
            }

            // 幂等检查：避免同一盘点计划重复创建复盘待办
            var existingTask = await db.Queryable<SysTask>()
                .Where(t => t.SourceType == CycleCountTaskTypes.VarianceRecount
                         && t.SourceId == plan.Id
                         && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.InProgress))
                .OrderByDescending(t => t.Id)
                .FirstAsync(ct);

            if (existingTask is not null)
            {
                createdTaskId = existingTask.Id;
            }
            else
            {
                var assigneeId = await ResolveAssigneeUserIdAsync(request?.AssigneeUserId, ct);
                if (assigneeId > 0)
                {
                    var exceededDetails = evalLines
                        .Where(l => l.NeedsRecount)
                        .Select(l => $"{l.MaterialCode}({l.AbcClass}类): {l.Reason}")
                        .Take(10);

                    var task = await taskService.CreateAsync(new TaskCreateRequest
                    {
                        Type = CycleCountTaskTypes.VarianceRecount,
                        Title = $"循环盘点差异超阈值复盘：{plan.DocNo}",
                        Content = $"盘点单 {plan.DocNo} 有 {exceededLineIds.Count} 行差异超过 ABC 复盘阈值：{string.Join("；", exceededDetails)}",
                        LinkPage = StocktakeDocTypes.Plan,
                        LinkId = plan.Id,
                        AssigneeType = TaskAssigneeTypes.User,
                        AssigneeId = assigneeId,
                        SourceType = CycleCountTaskTypes.VarianceRecount,
                        SourceId = plan.Id,
                        ReporterId = currentUser.UserId is > 0 ? currentUser.UserId : assigneeId,
                        RequireReporterConfirm = false
                    }, ct);

                    createdTaskId = task.Id;
                }
            }
        }

        return new CycleCountVarianceEvalResultDto
        {
            PlanId = plan.Id,
            PlanNo = plan.DocNo,
            WarehouseId = warehouseId,
            TotalLines = evalLines.Count,
            ExceededCount = exceededLineIds.Count,
            RecountRequired = exceededLineIds.Count > 0,
            CreatedTaskId = createdTaskId,
            Lines = evalLines
        };
    }

    private async Task<long> ResolveAssigneeUserIdAsync(long? preferredUserId, CancellationToken ct)
    {
        var tenantId = currentTenant.TenantId ?? 0;
        if (preferredUserId is > 0)
        {
            var exists = await db.Queryable<SysUser>()
                .AnyAsync(u => u.Id == preferredUserId.Value && u.TenantId == tenantId && !u.IsDeleted && u.Status == 1, ct);
            if (exists)
            {
                return preferredUserId.Value;
            }
        }

        if (currentUser.UserId is > 0)
        {
            var exists = await db.Queryable<SysUser>()
                .AnyAsync(u => u.Id == currentUser.UserId.Value && u.TenantId == tenantId && !u.IsDeleted && u.Status == 1, ct);
            if (exists)
            {
                return currentUser.UserId.Value;
            }
        }

        var fallback = await db.Queryable<SysUser>()
            .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1)
            .OrderByDescending(u => u.IsTenantAdmin)
            .OrderBy(u => u.Id)
            .Select(u => u.Id)
            .FirstAsync(ct);

        return fallback;
    }

    private static Dictionary<long, WmsMaterialAbc> BuildAbcLookupForWarehouse(
        IReadOnlyList<WmsMaterialAbc> rows,
        long warehouseId)
    {
        var result = new Dictionary<long, WmsMaterialAbc>();
        foreach (var group in rows.GroupBy(r => r.MaterialId))
        {
            var whSpecific = warehouseId > 0
                ? group.FirstOrDefault(r => r.WarehouseId == warehouseId)
                : null;
            var chosen = whSpecific ?? group.FirstOrDefault(r => r.WarehouseId == null);
            if (chosen is not null)
            {
                result[group.Key] = chosen;
            }
        }
        return result;
    }

    private static WmsCycleCountRule? ResolveBestRule(
        IReadOnlyList<WmsCycleCountRule> enabledRules,
        long? warehouseId,
        string abcClass)
    {
        if (warehouseId is > 0)
        {
            var whRule = enabledRules.FirstOrDefault(r =>
                r.WarehouseId == warehouseId.Value
                && string.Equals(r.AbcClass, abcClass, StringComparison.OrdinalIgnoreCase));
            if (whRule is not null)
            {
                return whRule;
            }
        }

        return enabledRules.FirstOrDefault(r =>
            r.WarehouseId == null
            && string.Equals(r.AbcClass, abcClass, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<List<MaterialAbcDto>> MapAbcDtosAsync(
        IReadOnlyList<WmsMaterialAbc> rows,
        DateTime today,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var whIds = rows.Where(r => r.WarehouseId.HasValue).Select(r => r.WarehouseId!.Value).Distinct().ToList();

        var materials = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var warehouses = whIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id);

        return rows.Select(r =>
        {
            materials.TryGetValue(r.MaterialId, out var mat);
            MdWarehouse? wh = null;
            if (r.WarehouseId.HasValue)
            {
                warehouses.TryGetValue(r.WarehouseId.Value, out wh);
            }

            return new MaterialAbcDto
            {
                Id = r.Id,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code,
                WarehouseName = wh?.Name,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                MaterialSpec = mat?.Spec,
                AbcClass = r.AbcClass,
                CycleDays = r.CycleDays,
                VarianceThresholdQty = r.VarianceThresholdQty,
                VarianceThresholdPct = r.VarianceThresholdPct,
                LastCountedAt = r.LastCountedAt,
                NextCountDate = r.NextCountDate,
                IsDue = r.NextCountDate is null || r.NextCountDate.Value.Date <= today,
                AutoClassified = r.AutoClassified,
                Remark = r.Remark,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }
}
