using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Services;

/// <summary>
/// 最小最大补货规则、低库存自动生单与补货移库执行服务实现（S2 B2-02）。
/// </summary>
public sealed class ReplenishmentService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    IFifoService fifoService,
    IInventoryPostingKernel postingKernel,
    ISerialNumberGenerator serialNumberGenerator,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IReplenishmentService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<ReplenishRuleDto>> GetRulesAsync(
        ReplenishRulePageQuery query,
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

        List<long>? kwMatIds = null;
        if (!string.IsNullOrEmpty(kw))
        {
            kwMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(kw) || m.Name.Contains(kw))
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (kwMatIds.Count == 0)
            {
                return new PagedResult<ReplenishRuleDto>
                {
                    Items = [],
                    Total = 0,
                    Page = page,
                    PageSize = pageSize
                };
            }
        }

        var q = db.Queryable<WmsReplenishRule>()
            .WhereIF(hasScope, r => allowedWhIds.Contains(r.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, r => r.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.Enabled.HasValue, r => r.Enabled == query.Enabled!.Value)
            .WhereIF(kwMatIds is not null, r => kwMatIds!.Contains(r.MaterialId))
            .OrderByDescending(r => r.UpdatedAt)
            .OrderBy(r => r.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(page, pageSize, total, ct);
        var dtos = await MapRuleDtosAsync(rows, ct);

        return new PagedResult<ReplenishRuleDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<ReplenishRuleDto> SaveRuleAsync(
        SaveReplenishRuleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.WarehouseId <= 0 || request.MaterialId <= 0 || request.PickLocationId <= 0)
        {
            throw new BizException("必须指定仓库、物料和拣货位", 422, 422);
        }
        if (request.MinQty < 0m || request.MaxQty <= 0m || request.MaxQty < request.MinQty)
        {
            throw new BizException("补货上下限无效：需满足 0 <= 下限 <= 上限 且 上限 > 0", 422, 422);
        }
        if (request.ReplenishUnitQty is <= 0m)
        {
            throw new BizException("补货倍数必须大于 0", 422, 422);
        }
        if (request.SourceLocationId is > 0 && request.SourceLocationId.Value == request.PickLocationId)
        {
            throw new BizException("存储位与拣货位不能相同", 422, 422);
        }

        EnsureWarehouseAccess(request.WarehouseId);

        _ = await db.Queryable<MdWarehouse>().Where(w => w.Id == request.WarehouseId).FirstAsync(ct)
            ?? throw new BizException("指定仓库不存在", 404, 404);

        _ = await db.Queryable<MdMaterial>().Where(m => m.Id == request.MaterialId).FirstAsync(ct)
            ?? throw new BizException("指定物料不存在", 404, 404);

        var pickLoc = await db.Queryable<MdLocation>().Where(l => l.Id == request.PickLocationId).FirstAsync(ct)
            ?? throw new BizException("指定拣货位不存在", 404, 404);
        if (pickLoc.WarehouseId != request.WarehouseId)
        {
            throw new BizException("拣货位不属于所选仓库", 422, 422);
        }

        if (request.SourceLocationId is > 0)
        {
            var srcLoc = await db.Queryable<MdLocation>().Where(l => l.Id == request.SourceLocationId.Value).FirstAsync(ct)
                ?? throw new BizException("指定存储位不存在", 404, 404);
            if (srcLoc.WarehouseId != request.WarehouseId)
            {
                throw new BizException("存储位不属于所选仓库", 422, 422);
            }
        }

        var (tenantId, userId) = ResolveActor();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var sourceLocId = request.SourceLocationId is > 0 ? request.SourceLocationId : null;
        var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

        WmsReplenishRule entity;
        if (request.Id is > 0)
        {
            entity = await db.Queryable<WmsReplenishRule>()
                .Where(r => r.Id == request.Id.Value)
                .FirstAsync(ct)
                ?? throw new BizException("补货规则不存在", 404, 404);

            EnsureWarehouseAccess(entity.WarehouseId);

            var duplicate = await db.Queryable<WmsReplenishRule>()
                .AnyAsync(r => r.WarehouseId == request.WarehouseId
                               && r.MaterialId == request.MaterialId
                               && r.PickLocationId == request.PickLocationId
                               && r.Id != entity.Id, ct);
            if (duplicate)
            {
                throw new BizException("同仓库同物料同拣货位已存在补货规则", 422, 422);
            }

            entity.WarehouseId = request.WarehouseId;
            entity.MaterialId = request.MaterialId;
            entity.PickLocationId = request.PickLocationId;
            entity.SourceLocationId = sourceLocId;
            entity.MinQty = request.MinQty;
            entity.MaxQty = request.MaxQty;
            entity.ReplenishUnitQty = request.ReplenishUnitQty;
            entity.Enabled = request.Enabled;
            entity.Remark = remark;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(r => new
                {
                    r.WarehouseId,
                    r.MaterialId,
                    r.PickLocationId,
                    r.SourceLocationId,
                    r.MinQty,
                    r.MaxQty,
                    r.ReplenishUnitQty,
                    r.Enabled,
                    r.Remark,
                    r.UpdatedBy,
                    r.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }
        else
        {
            var duplicate = await db.Queryable<WmsReplenishRule>()
                .AnyAsync(r => r.WarehouseId == request.WarehouseId
                               && r.MaterialId == request.MaterialId
                               && r.PickLocationId == request.PickLocationId, ct);
            if (duplicate)
            {
                throw new BizException("同仓库同物料同拣货位已存在补货规则", 422, 422);
            }

            entity = new WmsReplenishRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                WarehouseId = request.WarehouseId,
                MaterialId = request.MaterialId,
                PickLocationId = request.PickLocationId,
                SourceLocationId = sourceLocId,
                MinQty = request.MinQty,
                MaxQty = request.MaxQty,
                ReplenishUnitQty = request.ReplenishUnitQty,
                Enabled = request.Enabled,
                Remark = remark
            };

            await db.Insertable(entity).ExecuteCommandAsync(ct);
        }

        return (await MapRuleDtosAsync([entity], ct))[0];
    }

    public async Task DeleteRuleAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<WmsReplenishRule>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("补货规则不存在", 404, 404);

        EnsureWarehouseAccess(entity.WarehouseId);

        var (_, userId) = ResolveActor();
        entity.IsDeleted = true;
        entity.UpdatedBy = userId;
        entity.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        await db.Updateable(entity)
            .UpdateColumns(r => new { r.IsDeleted, r.UpdatedBy, r.UpdatedAt })
            .ExecuteCommandAsync(ct);
    }

    public async Task<ScanReplenishResultDto> ScanAndGenerateTasksAsync(
        ScanReplenishRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hasScope = TryGetRestrictedWarehouses(out var allowedWhIds);

        if (request.WarehouseId is > 0)
        {
            EnsureWarehouseAccess(request.WarehouseId.Value);
        }

        var (tenantId, userId) = ResolveActor();
        var generatedTasks = new List<WmsReplenishTask>();
        var evaluated = 0;
        var skippedExisting = 0;
        var skippedSufficient = 0;
        var skippedNoSource = 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var rules = await db.Queryable<WmsReplenishRule>()
                .Where(r => r.Enabled)
                .WhereIF(hasScope, r => allowedWhIds.Contains(r.WarehouseId))
                .WhereIF(request.WarehouseId is > 0, r => r.WarehouseId == request.WarehouseId!.Value)
                .WhereIF(request.RuleId is > 0, r => r.Id == request.RuleId!.Value)
                .OrderBy(r => r.WarehouseId)
                .OrderBy(r => r.Id)
                .ToListAsync(ct);

            evaluated = rules.Count;
            if (rules.Count == 0)
            {
                return;
            }

            var ruleIds = rules.Select(r => r.Id).ToList();
            var activeRuleIds = (await db.Queryable<WmsReplenishTask>()
                    .Where(t => ruleIds.Contains(t.RuleId)
                                && (t.Status == ReplenishTaskStatuses.Open || t.Status == ReplenishTaskStatuses.InProgress))
                    .Select(t => t.RuleId)
                    .ToListAsync(ct))
                .ToHashSet();

            // 同仓同物料的所有拣货位集合，未指定存储位时优先排除这些拣货位
            var pickLocsByWhMat = (await db.Queryable<WmsReplenishRule>()
                    .Where(r => r.Enabled)
                    .ToListAsync(ct))
                .GroupBy(r => (r.WarehouseId, r.MaterialId))
                .ToDictionary(g => g.Key, g => g.Select(x => x.PickLocationId).ToHashSet());

            var now = _timeProvider.GetUtcNow().UtcDateTime;

            foreach (var rule in rules)
            {
                if (activeRuleIds.Contains(rule.Id))
                {
                    skippedExisting++;
                    continue;
                }

                var pickBalances = await db.Queryable<InvBalance>()
                    .Where(b => b.WarehouseId == rule.WarehouseId
                                && b.MaterialId == rule.MaterialId
                                && b.LocationId == rule.PickLocationId)
                    .ToListAsync(ct);

                var currentPickAvailable = pickBalances.Sum(b => b.NeedsCheck ? 0m : Math.Max(0m, b.Available));
                if (currentPickAvailable >= rule.MinQty)
                {
                    skippedSufficient++;
                    continue;
                }

                var targetGap = rule.MaxQty - currentPickAvailable;
                if (targetGap <= 0m)
                {
                    skippedSufficient++;
                    continue;
                }

                var fifo = await fifoService.RecommendAsync(new FifoRecommendQuery
                {
                    MaterialId = rule.MaterialId,
                    WarehouseId = rule.WarehouseId,
                    LocationId = rule.SourceLocationId,
                    IncludeBarcodes = false
                }, ct);

                var allPickLocs = pickLocsByWhMat.GetValueOrDefault((rule.WarehouseId, rule.MaterialId))
                                  ?? [rule.PickLocationId];

                var sourceCandidates = fifo.Candidates
                    .Where(c => c.LocationId != rule.PickLocationId && c.Available > 0m)
                    .ToList();

                if (!rule.SourceLocationId.HasValue)
                {
                    var nonPickCandidates = sourceCandidates
                        .Where(c => !allPickLocs.Contains(c.LocationId))
                        .ToList();
                    if (nonPickCandidates.Count > 0)
                    {
                        sourceCandidates = nonPickCandidates;
                    }
                }

                if (sourceCandidates.Count == 0)
                {
                    skippedNoSource++;
                    continue;
                }

                var bestSource = sourceCandidates[0];
                var planQty = ComputePlanQty(targetGap, bestSource.Available, rule.ReplenishUnitQty);
                if (planQty <= 0m)
                {
                    skippedNoSource++;
                    continue;
                }

                var taskNo = await serialNumberGenerator.NextAsync(
                    tenantId,
                    PutawayReplenishNumberRules.ReplenishTask,
                    (code, token) => db.Queryable<WmsReplenishTask>().AnyAsync(t => t.TaskNo == code, token),
                    PutawayReplenishNumberRules.DefaultReplenishTaskPattern,
                    ct);

                var task = new WmsReplenishTask
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    TaskNo = taskNo,
                    RuleId = rule.Id,
                    WarehouseId = rule.WarehouseId,
                    MaterialId = rule.MaterialId,
                    FromLocationId = bestSource.LocationId,
                    ToLocationId = rule.PickLocationId,
                    LotNo = InventoryLotHelper.NormalizeLotNo(bestSource.LotNo),
                    PlanQty = planQty,
                    ActualQty = 0m,
                    Status = ReplenishTaskStatuses.Open,
                    Remark = $"拣货位可用 {currentPickAvailable:0.######} < 下限 {rule.MinQty:0.######}，触发补货至上限 {rule.MaxQty:0.######}"
                };

                await db.Insertable(task).ExecuteCommandAsync(ct);
                generatedTasks.Add(task);
                activeRuleIds.Add(rule.Id);
            }
        }, ct);

        var dtos = await MapTaskDtosAsync(generatedTasks, ct);
        return new ScanReplenishResultDto
        {
            EvaluatedRules = evaluated,
            GeneratedCount = dtos.Count,
            SkippedExistingTaskCount = skippedExisting,
            SkippedSufficientStockCount = skippedSufficient,
            SkippedNoSourceStockCount = skippedNoSource,
            Tasks = dtos
        };
    }

    public async Task<PagedResult<ReplenishTaskDto>> GetTasksAsync(
        ReplenishTaskPageQuery query,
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

        List<string>? statusList = null;
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            statusList = query.Status
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(ReplenishTaskStatuses.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        List<long>? kwMatIds = null;
        if (!string.IsNullOrEmpty(kw))
        {
            kwMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.Code.Contains(kw) || m.Name.Contains(kw))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var q = db.Queryable<WmsReplenishTask>()
            .WhereIF(hasScope, t => allowedWhIds.Contains(t.WarehouseId))
            .WhereIF(query.WarehouseId is > 0, t => t.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(statusList is { Count: > 0 }, t => statusList!.Contains(t.Status))
            .WhereIF(!string.IsNullOrEmpty(kw), t =>
                t.TaskNo.Contains(kw!)
                || (kwMatIds != null && kwMatIds.Contains(t.MaterialId)))
            .OrderByDescending(t => t.CreatedAt)
            .OrderByDescending(t => t.Id);

        RefAsync<int> total = 0;
        var rows = await q.ToPageListAsync(page, pageSize, total, ct);
        var dtos = await MapTaskDtosAsync(rows, ct);

        return new PagedResult<ReplenishTaskDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<ReplenishTaskDto> GetTaskByIdAsync(long id, CancellationToken ct = default)
    {
        var task = await db.Queryable<WmsReplenishTask>()
            .Where(t => t.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException($"补货任务单 {id} 不存在", 404, 404);

        EnsureWarehouseAccess(task.WarehouseId);
        return (await MapTaskDtosAsync([task], ct))[0];
    }

    public async Task<ReplenishTaskDto> ExecuteTaskAsync(
        long id,
        ExecuteReplenishTaskRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PutawayReplenishTables.ReplenishTask, [id], ct);
            var task = await db.Queryable<WmsReplenishTask>()
                .Where(t => t.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException($"补货任务单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(task.WarehouseId);

            if (string.Equals(task.Status, ReplenishTaskStatuses.Completed, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("补货任务已完成，请勿重复执行", 422, 422);
            }
            if (string.Equals(task.Status, ReplenishTaskStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("补货任务已取消，禁止执行", 422, 422);
            }

            var locs = (await db.Queryable<MdLocation>()
                    .Where(l => l.Id == task.FromLocationId || l.Id == task.ToLocationId)
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

            locs.TryGetValue(task.FromLocationId, out var fromLoc);
            locs.TryGetValue(task.ToLocationId, out var toLoc);

            if (request.FromLocationId is > 0 && request.FromLocationId.Value != task.FromLocationId)
            {
                throw new BizException($"源存储位不匹配：应为 {fromLoc?.Code ?? task.FromLocationId.ToString()}", 422, 422);
            }
            if (!string.IsNullOrWhiteSpace(request.FromLocationCode)
                && fromLoc is not null
                && !string.Equals(request.FromLocationCode.Trim(), fromLoc.Code, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"源存储位不匹配：应扫「{fromLoc.Code}」，实扫「{request.FromLocationCode.Trim()}」", 422, 422);
            }

            if (request.ToLocationId is > 0 && request.ToLocationId.Value != task.ToLocationId)
            {
                throw new BizException($"目标拣货位不匹配：应为 {toLoc?.Code ?? task.ToLocationId.ToString()}", 422, 422);
            }
            if (!string.IsNullOrWhiteSpace(request.ToLocationCode)
                && toLoc is not null
                && !string.Equals(request.ToLocationCode.Trim(), toLoc.Code, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"目标拣货位不匹配：应扫「{toLoc.Code}」，实扫「{request.ToLocationCode.Trim()}」", 422, 422);
            }

            if (!string.IsNullOrWhiteSpace(request.LotNo)
                && !string.IsNullOrEmpty(task.LotNo)
                && !string.Equals(InventoryLotHelper.NormalizeLotNo(request.LotNo), task.LotNo, StringComparison.Ordinal))
            {
                throw new BizException($"批号不匹配：任务指定批号「{task.LotNo}」", 422, 422);
            }

            var actualQty = request.Qty ?? task.PlanQty;
            if (actualQty <= 0m)
            {
                throw new BizException("补货数量必须大于 0", 422, 422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var idempKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
                ? $"replenish:{task.Id}:exec:{Guid.NewGuid():N}"
                : $"replenish:{task.Id}:exec:{request.IdempotencyKey.Trim()}";

            var posting = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = idempKey,
                SourcePage = PutawayReplenishTables.ReplenishTask,
                SourceId = task.Id,
                SourceNo = task.TaskNo,
                Action = "execute",
                OccurredAt = now,
                Remark = string.IsNullOrWhiteSpace(request.Remark)
                    ? $"补货任务 {task.TaskNo} 移库过账"
                    : request.Remark.Trim(),
                Commands =
                [
                    PostingCommand.Move(
                        new InventoryDimensionKey(task.MaterialId, task.WarehouseId, task.FromLocationId, task.LotNo),
                        new InventoryDimensionKey(task.MaterialId, task.WarehouseId, task.ToLocationId, task.LotNo),
                        actualQty,
                        InventoryChangeTypes.MoveOut,
                        barcodes: request.Barcodes,
                        targetChangeType: InventoryChangeTypes.MoveIn,
                        remark: $"补货任务 {task.TaskNo}：{fromLoc?.Code} -> {toLoc?.Code}")
                ]
            }, ct);

            task.ActualQty = actualQty;
            task.Status = ReplenishTaskStatuses.Completed;
            task.MovePostingId = posting.PostingId;
            task.CompletedBy = userId;
            task.CompletedAt = now;
            if (!string.IsNullOrWhiteSpace(request.Remark))
            {
                task.Remark = string.IsNullOrWhiteSpace(task.Remark)
                    ? request.Remark.Trim()
                    : $"{task.Remark}；{request.Remark.Trim()}";
            }
            task.UpdatedBy = userId;
            task.UpdatedAt = now;

            await db.Updateable(task)
                .UpdateColumns(t => new
                {
                    t.ActualQty,
                    t.Status,
                    t.MovePostingId,
                    t.CompletedBy,
                    t.CompletedAt,
                    t.Remark,
                    t.UpdatedBy,
                    t.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetTaskByIdAsync(id, ct);
    }

    public async Task<ReplenishTaskDto> CancelTaskAsync(
        long id,
        CancelReplenishTaskRequest? request = null,
        CancellationToken ct = default)
    {
        var (_, userId) = ResolveActor();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, PutawayReplenishTables.ReplenishTask, [id], ct);
            var task = await db.Queryable<WmsReplenishTask>()
                .Where(t => t.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException($"补货任务单 {id} 不存在", 404, 404);

            EnsureWarehouseAccess(task.WarehouseId);

            if (string.Equals(task.Status, ReplenishTaskStatuses.Completed, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("补货任务已过账完成，不允许取消", 422, 422);
            }
            if (string.Equals(task.Status, ReplenishTaskStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("补货任务已取消，请勿重复操作", 422, 422);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            task.Status = ReplenishTaskStatuses.Cancelled;
            if (!string.IsNullOrWhiteSpace(request?.Reason))
            {
                task.Remark = string.IsNullOrWhiteSpace(task.Remark)
                    ? $"取消：{request.Reason.Trim()}"
                    : $"{task.Remark}；取消：{request.Reason.Trim()}";
            }
            task.UpdatedBy = userId;
            task.UpdatedAt = now;

            await db.Updateable(task)
                .UpdateColumns(t => new { t.Status, t.Remark, t.UpdatedBy, t.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetTaskByIdAsync(id, ct);
    }

    private static decimal ComputePlanQty(decimal targetGap, decimal sourceAvailable, decimal? replenishUnitQty)
    {
        var raw = Math.Min(targetGap, sourceAvailable);
        if (raw <= 0m)
        {
            return 0m;
        }

        if (replenishUnitQty is not > 0m)
        {
            return raw;
        }

        var unit = replenishUnitQty.Value;
        var ceilQty = Math.Ceiling(raw / unit) * unit;
        if (ceilQty <= sourceAvailable)
        {
            return ceilQty;
        }

        var floorQty = Math.Floor(sourceAvailable / unit) * unit;
        return floorQty > 0m ? floorQty : raw;
    }

    private async Task<List<ReplenishRuleDto>> MapRuleDtosAsync(
        IReadOnlyList<WmsReplenishRule> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var locIds = rows.Select(r => r.PickLocationId)
            .Concat(rows.Where(r => r.SourceLocationId is > 0).Select(r => r.SourceLocationId!.Value))
            .Distinct()
            .ToList();

        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id);
        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id);
        var locMap = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id);

        var pickBalances = await db.Queryable<InvBalance>()
            .Where(b => whIds.Contains(b.WarehouseId) && matIds.Contains(b.MaterialId) && locIds.Contains(b.LocationId))
            .ToListAsync(ct);

        var availMap = pickBalances
            .GroupBy(b => (b.WarehouseId, b.MaterialId, b.LocationId))
            .ToDictionary(
                g => g.Key,
                g => g.Sum(b => b.NeedsCheck ? 0m : Math.Max(0m, b.Available)));

        return rows.Select(r =>
        {
            whMap.TryGetValue(r.WarehouseId, out var wh);
            matMap.TryGetValue(r.MaterialId, out var mat);
            locMap.TryGetValue(r.PickLocationId, out var pickLoc);
            MdLocation? srcLoc = null;
            if (r.SourceLocationId.HasValue) locMap.TryGetValue(r.SourceLocationId.Value, out srcLoc);

            return new ReplenishRuleDto
            {
                Id = r.Id,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                PickLocationId = r.PickLocationId,
                PickLocationCode = pickLoc?.Code ?? string.Empty,
                PickLocationName = pickLoc?.Name ?? string.Empty,
                SourceLocationId = r.SourceLocationId,
                SourceLocationCode = srcLoc?.Code,
                SourceLocationName = srcLoc?.Name,
                MinQty = r.MinQty,
                MaxQty = r.MaxQty,
                ReplenishUnitQty = r.ReplenishUnitQty,
                CurrentPickAvailable = availMap.GetValueOrDefault((r.WarehouseId, r.MaterialId, r.PickLocationId), 0m),
                Enabled = r.Enabled,
                Remark = r.Remark,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }

    private async Task<List<ReplenishTaskDto>> MapTaskDtosAsync(
        IReadOnlyList<WmsReplenishTask> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var locIds = rows.SelectMany(r => new[] { r.FromLocationId, r.ToLocationId }).Distinct().ToList();
        var userIds = rows.Where(r => r.CompletedBy is > 0).Select(r => r.CompletedBy!.Value).Distinct().ToList();

        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id);
        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id);
        var locMap = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id);
        var userMap = userIds.Count > 0
            ? (await db.Queryable<SysUser>().Where(u => userIds.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id, u => u.Name)
            : [];

        return rows.Select(r =>
        {
            whMap.TryGetValue(r.WarehouseId, out var wh);
            matMap.TryGetValue(r.MaterialId, out var mat);
            locMap.TryGetValue(r.FromLocationId, out var fromLoc);
            locMap.TryGetValue(r.ToLocationId, out var toLoc);

            return new ReplenishTaskDto
            {
                Id = r.Id,
                TaskNo = r.TaskNo,
                RuleId = r.RuleId,
                WarehouseId = r.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                FromLocationId = r.FromLocationId,
                FromLocationCode = fromLoc?.Code ?? string.Empty,
                FromLocationName = fromLoc?.Name ?? string.Empty,
                ToLocationId = r.ToLocationId,
                ToLocationCode = toLoc?.Code ?? string.Empty,
                ToLocationName = toLoc?.Name ?? string.Empty,
                LotNo = r.LotNo,
                PlanQty = r.PlanQty,
                ActualQty = r.ActualQty,
                Status = r.Status,
                MovePostingId = r.MovePostingId,
                CompletedBy = r.CompletedBy,
                CompletedByName = r.CompletedBy.HasValue && userMap.TryGetValue(r.CompletedBy.Value, out var uname) ? uname : null,
                CompletedAt = r.CompletedAt,
                Remark = r.Remark,
                CreatedAt = r.CreatedAt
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
            throw new BizException("当前用户无权操作所选仓库的补货数据", 403, 403);
        }
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);
}
