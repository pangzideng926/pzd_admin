using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Services;

/// <summary>
/// 工艺路线版本审核、多版本有效期匹配与工序拓扑校验服务（S3 B3-02）。
/// </summary>
public sealed class RoutingService(
    ISqlSugarClient db,
    IMasterDataReferenceGuard referenceGuard,
    ICurrentUser? currentUser = null,
    ICurrentTenant? currentTenant = null,
    IDbLockManager? dbLockManager = null,
    TimeProvider? timeProvider = null) : IRoutingService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<RoutingDetailDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var routing = await db.Queryable<MdRouting>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("工艺路线不存在", 404, 404);

        return await BuildRoutingDetailAsync(routing, ct);
    }

    public async Task<RoutingDetailDto?> GetEffectiveRoutingAsync(
        long materialId,
        DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        if (materialId <= 0)
        {
            throw new BizException("物料 ID 无效", 422, 422);
        }

        var targetDate = (asOfDate ?? DateTime.UtcNow).Date;
        var candidates = await db.Queryable<MdRouting>()
            .Where(r => r.MaterialId == materialId
                        && r.DocStatus != MesMasterDocStatus.Disabled
                        && (r.DocStatus == MesMasterDocStatus.Audited || r.Status == MasterDataStatus.Enabled)
                        && (r.EffectiveFrom == null || r.EffectiveFrom <= targetDate)
                        && (r.EffectiveTo == null || r.EffectiveTo >= targetDate))
            .ToListAsync(ct);

        var matched = candidates
            .OrderByDescending(r => r.DocStatus == MesMasterDocStatus.Audited ? 1 : 0)
            .ThenByDescending(r => r.IsDefault ? 1 : 0)
            .ThenByDescending(r => r.Status == MasterDataStatus.Enabled ? 1 : 0)
            .ThenByDescending(r => r.EffectiveFrom ?? DateTime.MinValue)
            .ThenByDescending(r => r.Id)
            .FirstOrDefault();

        return matched is null ? null : await BuildRoutingDetailAsync(matched, ct);
    }

    public async Task<RoutingDetailDto> AuditAsync(long id, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            if (dbLockManager is not null)
            {
                await dbLockManager.LockRowsAsync(db, "md_routing", [id], ct);
            }

            var routing = await db.Queryable<MdRouting>()
                .Where(r => r.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("工艺路线不存在", 404, 404);

            if (routing.DocStatus == MesMasterDocStatus.Audited)
            {
                throw new BizException("工艺路线已审核，请勿重复审核", 422, 422);
            }

            if (routing.DocStatus == MesMasterDocStatus.Disabled)
            {
                throw new BizException("已失效的工艺路线不能审核，请创建新版本", 422, 422);
            }

            if (routing.EffectiveFrom.HasValue && routing.EffectiveTo.HasValue
                && routing.EffectiveTo.Value.Date < routing.EffectiveFrom.Value.Date)
            {
                throw new BizException("工艺路线失效日期不能早于生效日期", 422, 422);
            }

            if (routing.MaterialId is > 0)
            {
                var dupVersion = await db.Queryable<MdRouting>()
                    .Where(r => r.MaterialId == routing.MaterialId.Value
                                && r.RoutingVersion == routing.RoutingVersion
                                && r.Id != routing.Id)
                    .AnyAsync(ct);

                if (dupVersion)
                {
                    throw new BizException($"该物料已存在版本 '{routing.RoutingVersion}' 的工艺路线", 422, 422);
                }
            }

            var steps = await db.Queryable<MdRoutingStep>()
                .Where(s => s.HeaderId == routing.Id)
                .OrderBy(s => s.Seq, OrderByType.Asc)
                .ToListAsync(ct);

            if (steps.Count == 0)
            {
                throw new BizException("工艺路线至少需要包含一道工序才能审核", 422, 422);
            }

            ValidateStepsSequenceAndGraph(steps.Select(s => new RoutingStepGraphInput(
                s.Seq,
                s.OperationId,
                s.WorkCenterId,
                s.QcCheckpointType,
                s.PredecessorStepSeq,
                s.SuccessorStepSeq,
                s.StdMinutes,
                s.SetupMinutes,
                s.RunMinutes)).ToList());

            var prevVersion = routing.Version;
            var nextVersion = prevVersion + 1;
            var affected = await db.Updateable<MdRouting>()
                .SetColumns(r => r.DocStatus == MesMasterDocStatus.Audited)
                .SetColumns(r => r.Status == MasterDataStatus.Enabled)
                .SetColumns(r => r.AuditedBy == userId)
                .SetColumns(r => r.AuditedAt == now)
                .SetColumns(r => r.Version == nextVersion)
                .SetColumns(r => r.UpdatedBy == userId)
                .SetColumns(r => r.UpdatedAt == now)
                .Where(r => r.Id == id && r.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<RoutingDetailDto> UnauditAsync(long id, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            if (dbLockManager is not null)
            {
                await dbLockManager.LockRowsAsync(db, "md_routing", [id], ct);
            }

            var routing = await db.Queryable<MdRouting>()
                .Where(r => r.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("工艺路线不存在", 404, 404);

            if (routing.DocStatus != MesMasterDocStatus.Audited)
            {
                throw new BizException("仅已审核状态的工艺路线允许反审核", 422, 422);
            }

            await referenceGuard.EnsureCanDisableAsync("md_routing", id, ct);

            var prevVersion = routing.Version;
            var nextVersion = prevVersion + 1;
            var affected = await db.Updateable<MdRouting>()
                .SetColumns(r => r.DocStatus == MesMasterDocStatus.Draft)
                .SetColumns(r => r.AuditedBy == null)
                .SetColumns(r => r.AuditedAt == null)
                .SetColumns(r => r.Version == nextVersion)
                .SetColumns(r => r.UpdatedBy == userId)
                .SetColumns(r => r.UpdatedAt == now)
                .Where(r => r.Id == id && r.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<RoutingDetailDto> DisableAsync(long id, CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            if (dbLockManager is not null)
            {
                await dbLockManager.LockRowsAsync(db, "md_routing", [id], ct);
            }

            var routing = await db.Queryable<MdRouting>()
                .Where(r => r.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("工艺路线不存在", 404, 404);

            if (routing.DocStatus == MesMasterDocStatus.Disabled)
            {
                throw new BizException("工艺路线已停用/失效", 422, 422);
            }

            await referenceGuard.EnsureCanDisableAsync("md_routing", id, ct);

            var prevVersion = routing.Version;
            var nextVersion = prevVersion + 1;
            var affected = await db.Updateable<MdRouting>()
                .SetColumns(r => r.DocStatus == MesMasterDocStatus.Disabled)
                .SetColumns(r => r.Status == MasterDataStatus.Disabled)
                .SetColumns(r => r.Version == nextVersion)
                .SetColumns(r => r.UpdatedBy == userId)
                .SetColumns(r => r.UpdatedAt == now)
                .Where(r => r.Id == id && r.Version == prevVersion)
                .ExecuteCommandAsync(ct);

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }
        }, ct);

        return await GetByIdAsync(id, ct);
    }

    public async Task<RoutingDetailDto> CreateNewVersionAsync(
        long id,
        CreateRoutingNewVersionRequest? request = null,
        CancellationToken ct = default)
    {
        var userId = currentUser?.UserId ?? 0;
        var tenantId = ResolveTenantId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        long newRoutingId = 0;

        await ExecuteInTransactionAsync(async () =>
        {
            var source = await db.Queryable<MdRouting>()
                .Where(r => r.Id == id)
                .FirstAsync(ct)
                ?? throw new BizException("源工艺路线不存在", 404, 404);

            HashSet<string> existingVersions = source.MaterialId is > 0
                ? (await db.Queryable<MdRouting>()
                        .Where(r => r.MaterialId == source.MaterialId.Value)
                        .Select(r => r.RoutingVersion)
                        .ToListAsync(ct))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>([source.RoutingVersion], StringComparer.OrdinalIgnoreCase);

            var nextVersion = MasterDataVersionHelper.ResolveNextVersion(
                source.RoutingVersion,
                existingVersions,
                request?.NewVersion);

            if (string.IsNullOrWhiteSpace(nextVersion) || nextVersion.Length > 32)
            {
                throw new BizException("工艺路线版本号无效或超过 32 个字符", 422, 422);
            }

            if (source.MaterialId is > 0 && existingVersions.Contains(nextVersion))
            {
                throw new BizException($"该物料的工艺路线版本 '{nextVersion}' 已存在", 422, 422);
            }

            var existingCodes = (await db.Queryable<MdRouting>()
                    .Select(r => r.Code)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var nextCode = MasterDataVersionHelper.ResolveUniqueRoutingCode(
                source.Code,
                source.RoutingVersion,
                nextVersion,
                existingCodes,
                request?.Code);

            if (string.IsNullOrWhiteSpace(nextCode) || nextCode.Length > 64)
            {
                throw new BizException("工艺路线编码无效或超过 64 个字符", 422, 422);
            }

            if (existingCodes.Contains(nextCode))
            {
                throw new BizException($"工艺路线编码 '{nextCode}' 已存在", 422, 422);
            }

            var effectiveFrom = request?.EffectiveFrom?.Date ?? source.EffectiveFrom;
            var effectiveTo = request?.EffectiveTo?.Date ?? source.EffectiveTo;
            if (effectiveFrom.HasValue && effectiveTo.HasValue && effectiveTo.Value < effectiveFrom.Value)
            {
                throw new BizException("工艺路线失效日期不能早于生效日期", 422, 422);
            }

            var effectiveTenantId = source.TenantId > 0 ? source.TenantId : tenantId;
            var orgId = source.OrgId > 0 ? source.OrgId : (currentUser?.OrgId ?? 0);
            newRoutingId = SnowFlakeSingle.Instance.NextId();

            var newRouting = new MdRouting
            {
                Id = newRoutingId,
                TenantId = effectiveTenantId,
                OrgId = orgId,
                Code = nextCode,
                Name = source.Name,
                MaterialId = source.MaterialId,
                RoutingVersion = nextVersion,
                DocStatus = MesMasterDocStatus.Draft,
                EffectiveFrom = effectiveFrom,
                EffectiveTo = effectiveTo,
                IsDefault = request?.IsDefault ?? false,
                AuditedBy = null,
                AuditedAt = null,
                Status = MasterDataStatus.Disabled,
                Remark = request?.Remark?.Trim() ?? source.Remark,
                Version = 1,
                Progress = 0,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            };
            await db.Insertable(newRouting).ExecuteCommandAsync(ct);

            var sourceSteps = await db.Queryable<MdRoutingStep>()
                .Where(s => s.HeaderId == source.Id)
                .OrderBy(s => s.Sort, OrderByType.Asc)
                .OrderBy(s => s.Seq, OrderByType.Asc)
                .ToListAsync(ct);

            var newSteps = sourceSteps.Select(s => new MdRoutingStep
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = effectiveTenantId,
                OrgId = s.OrgId > 0 ? s.OrgId : orgId,
                HeaderId = newRoutingId,
                Sort = s.Sort,
                Seq = s.Seq,
                OperationId = s.OperationId,
                WorkCenterId = s.WorkCenterId,
                QcCheckpointType = s.QcCheckpointType,
                PredecessorStepSeq = s.PredecessorStepSeq,
                SuccessorStepSeq = s.SuccessorStepSeq,
                IsReport = s.IsReport,
                IsInspect = s.IsInspect,
                StdMinutes = s.StdMinutes,
                SetupMinutes = s.SetupMinutes,
                RunMinutes = s.RunMinutes,
                Remark = s.Remark,
                Version = 1,
                Progress = 0,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            }).ToList();

            if (newSteps.Count > 0)
            {
                await db.Insertable(newSteps).ExecuteCommandAsync(ct);
            }
        }, ct);

        return await GetByIdAsync(newRoutingId, ct);
    }

    public void ValidateStepsSequenceAndGraph(IReadOnlyList<RoutingStepGraphInput> steps)
        => ValidateStepsSequenceAndGraphStatic(steps);

    public static void ValidateStepsSequenceAndGraphStatic(IReadOnlyList<RoutingStepGraphInput> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0)
        {
            return;
        }

        var seqSet = new HashSet<int>();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Seq <= 0)
                throw new BizException($"工序步骤第 {i + 1} 行工序号必须大于 0", 422, 422);

            if (!seqSet.Add(step.Seq))
                throw new BizException($"工序步骤工序号 '{step.Seq}' 重复", 422, 422);

            if (step.OperationId <= 0)
                throw new BizException($"工序步骤第 {i + 1} 行必须选择有效工序", 422, 422);

            if (step.WorkCenterId is <= 0)
                throw new BizException($"工序步骤第 {i + 1} 行工作中心 ID 无效", 422, 422);

            if (step.StdMinutes < 0m || step.SetupMinutes < 0m || step.RunMinutes < 0m)
                throw new BizException($"工序步骤第 {i + 1} 行工时不能为负数", 422, 422);

            if (!string.IsNullOrWhiteSpace(step.QcCheckpointType) && !QcCheckpointTypes.IsValid(step.QcCheckpointType))
            {
                throw new BizException(
                    $"工序步骤第 {i + 1} 行检验点类型 '{step.QcCheckpointType}' 无效，必须为 none/first/patrol/final",
                    422,
                    422);
            }
        }

        var adjacency = new Dictionary<int, List<int>>();
        foreach (var step in steps)
        {
            if (step.PredecessorStepSeq.HasValue)
            {
                var pred = step.PredecessorStepSeq.Value;
                if (pred == step.Seq)
                    throw new BizException($"工序 {step.Seq} 的前道工序号不能指向自身", 422, 422);
                if (!seqSet.Contains(pred))
                    throw new BizException($"工序 {step.Seq} 的前道工序号 '{pred}' 不在本工艺路线的工序列表中", 422, 422);

                AddEdge(adjacency, pred, step.Seq);
            }

            if (step.SuccessorStepSeq.HasValue)
            {
                var succ = step.SuccessorStepSeq.Value;
                if (succ == step.Seq)
                    throw new BizException($"工序 {step.Seq} 的后道工序号不能指向自身", 422, 422);
                if (!seqSet.Contains(succ))
                    throw new BizException($"工序 {step.Seq} 的后道工序号 '{succ}' 不在本工艺路线的工序列表中", 422, 422);

                AddEdge(adjacency, step.Seq, succ);
            }
        }

        var visited = new HashSet<int>();
        var onStack = new HashSet<int>();
        var path = new List<int>();

        foreach (var seq in seqSet.OrderBy(x => x))
        {
            if (visited.Contains(seq))
                continue;

            var cycle = FindCycleDfs(seq, adjacency, path, onStack, visited);
            if (cycle is not null)
            {
                throw new BizException($"工艺路线工序前后关系存在循环引用：{string.Join(" -> ", cycle)}", 422, 422);
            }
        }
    }

    private static void AddEdge(Dictionary<int, List<int>> adjacency, int fromSeq, int toSeq)
    {
        if (!adjacency.TryGetValue(fromSeq, out var list))
        {
            list = [];
            adjacency[fromSeq] = list;
        }

        if (!list.Contains(toSeq))
        {
            list.Add(toSeq);
        }
    }

    private static List<int>? FindCycleDfs(
        int current,
        Dictionary<int, List<int>> adjacency,
        List<int> path,
        HashSet<int> onStack,
        HashSet<int> visited)
    {
        path.Add(current);
        onStack.Add(current);

        if (adjacency.TryGetValue(current, out var nextList))
        {
            foreach (var next in nextList)
            {
                if (onStack.Contains(next))
                {
                    var idx = path.IndexOf(next);
                    var cycle = path.GetRange(idx, path.Count - idx);
                    cycle.Add(next);
                    return cycle;
                }

                if (!visited.Contains(next))
                {
                    var subCycle = FindCycleDfs(next, adjacency, path, onStack, visited);
                    if (subCycle is not null)
                    {
                        return subCycle;
                    }
                }
            }
        }

        onStack.Remove(current);
        path.RemoveAt(path.Count - 1);
        visited.Add(current);
        return null;
    }

    private async Task<RoutingDetailDto> BuildRoutingDetailAsync(MdRouting routing, CancellationToken ct)
    {
        var steps = await db.Queryable<MdRoutingStep>()
            .Where(s => s.HeaderId == routing.Id)
            .OrderBy(s => s.Seq, OrderByType.Asc)
            .OrderBy(s => s.Sort, OrderByType.Asc)
            .ToListAsync(ct);

        MdMaterial? material = null;
        if (routing.MaterialId is > 0)
        {
            material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == routing.MaterialId.Value)
                .FirstAsync(ct);
        }

        var opIds = steps.Select(s => s.OperationId).Where(id => id > 0).Distinct().ToList();
        var opMap = opIds.Count > 0
            ? (await db.Queryable<MdOperation>().Where(o => opIds.Contains(o.Id)).ToListAsync(ct))
                .ToDictionary(o => o.Id)
            : new Dictionary<long, MdOperation>();

        var stepDtos = steps.Select(s =>
        {
            opMap.TryGetValue(s.OperationId, out var op);
            return new RoutingStepDto(
                Id: s.Id,
                Sort: s.Sort,
                Seq: s.Seq,
                OperationId: s.OperationId,
                OperationCode: op?.Code ?? string.Empty,
                OperationName: op?.Name ?? string.Empty,
                WorkCenterId: s.WorkCenterId,
                QcCheckpointType: s.QcCheckpointType,
                PredecessorStepSeq: s.PredecessorStepSeq,
                SuccessorStepSeq: s.SuccessorStepSeq,
                IsReport: s.IsReport,
                IsInspect: s.IsInspect,
                StdMinutes: s.StdMinutes,
                SetupMinutes: s.SetupMinutes,
                RunMinutes: s.RunMinutes,
                Remark: s.Remark);
        }).ToList();

        return new RoutingDetailDto(
            Id: routing.Id,
            Code: routing.Code,
            Name: routing.Name,
            MaterialId: routing.MaterialId,
            MaterialCode: material?.Code,
            MaterialName: material?.Name,
            RoutingVersion: routing.RoutingVersion,
            DocStatus: routing.DocStatus,
            EffectiveFrom: routing.EffectiveFrom,
            EffectiveTo: routing.EffectiveTo,
            IsDefault: routing.IsDefault,
            Status: routing.Status,
            AuditedBy: routing.AuditedBy,
            AuditedAt: routing.AuditedAt,
            Remark: routing.Remark,
            Version: routing.Version,
            Steps: stepDtos);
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
