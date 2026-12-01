using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Services;

/// <summary>
/// 容器管理服务接口（生成、查询、详情、装箱、拆箱、转箱及单据移动联动，Spec §10.5）。
/// </summary>
public interface IContainerService
{
    Task<PagedResult<BcContainerDto>> GetContainersAsync(ContainerPageQuery query, CancellationToken ct = default);
    Task<ContainerDetailDto> GetDetailAsync(string code, CancellationToken ct = default);
    Task<IReadOnlyList<BcContainerDto>> GenerateAsync(ContainerGenerateRequest request, CancellationToken ct = default);
    Task<ContainerDetailDto> PackAsync(string code, ContainerPackRequest request, CancellationToken ct = default);
    Task<ContainerDetailDto> UnpackAsync(string code, ContainerUnpackRequest request, CancellationToken ct = default);
    Task<ContainerTransferResultDto> TransferAsync(string code, ContainerTransferRequest request, CancellationToken ct = default);

    /// <summary>递归展开容器内的全部条码（包含所有嵌套子容器）。</summary>
    Task<IReadOnlyList<BcBarcode>> ExpandContainerBarcodesAsync(long tenantId, long containerId, CancellationToken ct = default);

    /// <summary>单据移动联动处理：全移时容器跟随至新仓位（或出库清空），部分移动时自动拆箱并记履历。</summary>
    Task ApplyDocumentMovementAsync(ContainerDocumentMovementRequest request, CancellationToken ct = default);
}

/// <summary>
/// 容器管理服务实现。
/// </summary>
public sealed class ContainerService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ISerialNumberGenerator serialGenerator,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IParamResolver? paramResolver = null,
    TimeProvider? timeProvider = null) : IContainerService
{
    private const int MaxGenerateCount = 200;
    private const int MaxNestingDepth = 3;
    private const string AllowMixedParamKey = "barcode.container_allow_mixed";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<BcContainerDto>> GetContainersAsync(
        ContainerPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var code = query.Code?.Trim();
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        var keyword = query.Keyword?.Trim();

        List<long>? allowNestTypeIds = null;
        if (query.AllowNest.HasValue)
        {
            allowNestTypeIds = await db.Queryable<MdContainerType>()
                .Where(t => t.AllowNested == query.AllowNest.Value)
                .Select(t => t.Id)
                .ToListAsync(ct);

            if (allowNestTypeIds.Count == 0)
            {
                return new PagedResult<BcContainerDto>
                {
                    Items = [],
                    Total = 0,
                    Page = query.Page,
                    PageSize = query.PageSize
                };
            }
        }

        List<long>? keywordTypeIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            keywordTypeIds = await db.Queryable<MdContainerType>()
                .Where(t => t.Code.Contains(keyword) || t.Name.Contains(keyword))
                .Select(t => t.Id)
                .ToListAsync(ct);
        }

        var sugarQuery = db.Queryable<BcContainer>()
            .WhereIF(!string.IsNullOrEmpty(code), c => c.Code.Contains(code!))
            .WhereIF(query.ContainerTypeId.HasValue, c => c.ContainerTypeId == query.ContainerTypeId!.Value)
            .WhereIF(!string.IsNullOrEmpty(status), c => c.Status == status!)
            .WhereIF(query.WarehouseId.HasValue, c => c.WarehouseId == query.WarehouseId!.Value)
            .WhereIF(query.LocationId.HasValue, c => c.LocationId == query.LocationId!.Value)
            .WhereIF(query.ParentContainerId.HasValue, c => c.ParentContainerId == query.ParentContainerId!.Value)
            .WhereIF(allowNestTypeIds is not null, c => allowNestTypeIds!.Contains(c.ContainerTypeId))
            .WhereIF(!string.IsNullOrEmpty(keyword), c =>
                c.Code.Contains(keyword!)
                || (keywordTypeIds != null && keywordTypeIds.Contains(c.ContainerTypeId)))
            .OrderByDescending(c => c.CreatedAt)
            .OrderByDescending(c => c.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await MapContainersAsync(items, ct);

        return new PagedResult<BcContainerDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<ContainerDetailDto> GetDetailAsync(string code, CancellationToken ct = default)
    {
        var normalizedCode = RequireCode(code);
        var container = await db.Queryable<BcContainer>()
            .Where(c => c.Code == normalizedCode)
            .FirstAsync(ct)
            ?? throw new BizException($"容器 '{normalizedCode}' 不存在", 404, 404);

        return await BuildContainerDetailAsync(container, ct);
    }

    public async Task<IReadOnlyList<BcContainerDto>> GenerateAsync(
        ContainerGenerateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Count is < 1 or > MaxGenerateCount)
        {
            throw new BizException($"单次生成容器数量必须在 1 到 {MaxGenerateCount} 之间", 422, 422);
        }

        var containerType = await db.Queryable<MdContainerType>()
            .Where(t => t.Id == request.ContainerTypeId)
            .FirstAsync(ct)
            ?? throw new BizException("容器类型不存在", 404, 404);

        if (containerType.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"容器类型「{containerType.Name}」已停用，不能生成容器码", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

            var codes = await serialGenerator.NextBatchAsync(
                tenantId,
                BarcodeSerialRuleCodes.ContainerBarcode,
                request.Count,
                BarcodeSerialRuleCodes.DefaultContainerPattern,
                ct);

            var barcodes = new List<BcBarcode>(request.Count);
            var logs = new List<BcBarcodeLog>(request.Count);
            var containers = new List<BcContainer>(request.Count);

            foreach (var code in codes)
            {
                var barcodeId = SnowFlakeSingle.Instance.NextId();
                var containerId = SnowFlakeSingle.Instance.NextId();

                barcodes.Add(new BcBarcode
                {
                    Id = barcodeId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    Code = code,
                    Kind = BarcodeKinds.Container,
                    MaterialId = null,
                    LotNo = null,
                    Qty = 0m,
                    UomId = null,
                    FlowStatus = BarcodeFlowStatuses.Created,
                    ValidStatus = BarcodeValidStatuses.Normal,
                    QualityStatus = BarcodeQualityStatuses.Qualified,
                    WarehouseId = null,
                    LocationId = null,
                    ContainerId = null,
                    PrintCount = 0
                });

                logs.Add(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcodeId,
                    Action = BarcodeActions.Generate,
                    QtyBefore = 0m,
                    QtyDelta = 0m,
                    QtyAfter = 0m,
                    ToQualityStatus = BarcodeQualityStatuses.Qualified,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = remark
                });

                containers.Add(new BcContainer
                {
                    Id = containerId,
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = barcodeId,
                    Code = code,
                    ContainerTypeId = containerType.Id,
                    Status = ContainerStatuses.Empty,
                    ParentContainerId = null,
                    WarehouseId = null,
                    LocationId = null
                });
            }

            foreach (var chunk in barcodes.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            foreach (var chunk in logs.Chunk(30))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            foreach (var chunk in containers.Chunk(50))
            {
                await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
            }

            return await MapContainersAsync(containers, ct);
        }, ct);
    }

    public async Task<ContainerDetailDto> PackAsync(
        string code,
        ContainerPackRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedCode = RequireCode(code);
        var targetCodes = NormalizeTargetCodes(request.TargetCodes);
        if (targetCodes.Count == 0)
        {
            throw new BizException("请提供至少一个待装箱条码或子容器编码", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        var preReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<ContainerDetailDto>(
            db, tenantId, userId, BarcodePageCodes.Container, "pack", request.IdempotencyKey, null, _timeProvider.GetUtcNow().UtcDateTime, ct);
        if (preReplay is not null)
        {
            return preReplay;
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<ContainerDetailDto>(
                db, tenantId, userId, BarcodePageCodes.Container, "pack", request.IdempotencyKey, null, _timeProvider.GetUtcNow().UtcDateTime, ct);
            if (lockedReplay is not null)
            {
                return lockedReplay;
            }

            var container = await RequireAndLockContainerByCodeAsync(normalizedCode, ct);
            var containerBarcode = await RequireAndLockBarcodeByIdAsync(container.BarcodeId, ct);
            var containerType = await EnsureContainerOperationalAsync(container, containerBarcode, "装箱", ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

            var targets = await ResolveAndLockPackTargetsAsync(targetCodes, ct);

            await ValidateAndExecutePackAsync(
                tenantId,
                userId,
                now,
                traceId,
                container,
                containerType,
                targets.Barcodes,
                targets.ChildContainers,
                logBarcodeAction: BarcodeActions.Pack,
                logContainerAction: ContainerLogActions.Pack,
                targetContainerIdForLog: null,
                remark,
                ct);

            var detail = await BuildContainerDetailAsync(container, ct);
            await BarcodeServiceHelper.SaveIdempotentSnapshotAsync(
                db, tenantId, userId, BarcodePageCodes.Container, "pack", request.IdempotencyKey, null, detail, now, ct);

            return detail;
        }, ct);
    }

    public async Task<ContainerDetailDto> UnpackAsync(
        string code,
        ContainerUnpackRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedCode = RequireCode(code);
        var targetCodes = NormalizeTargetCodes(request.TargetCodes);
        if (!request.UnpackAll && targetCodes.Count == 0)
        {
            throw new BizException("请指定待拆箱的条码或子容器编码，或勾选全部拆箱", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        var preReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<ContainerDetailDto>(
            db, tenantId, userId, BarcodePageCodes.Container, "unpack", request.IdempotencyKey, null, _timeProvider.GetUtcNow().UtcDateTime, ct);
        if (preReplay is not null)
        {
            return preReplay;
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<ContainerDetailDto>(
                db, tenantId, userId, BarcodePageCodes.Container, "unpack", request.IdempotencyKey, null, _timeProvider.GetUtcNow().UtcDateTime, ct);
            if (lockedReplay is not null)
            {
                return lockedReplay;
            }

            var container = await RequireAndLockContainerByCodeAsync(normalizedCode, ct);
            var containerBarcode = await RequireAndLockBarcodeByIdAsync(container.BarcodeId, ct);
            await EnsureContainerOperationalAsync(container, containerBarcode, "拆箱", ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

            var (barcodesToUnpack, childContainersToUnpack) = await ResolveDirectContentsForRemovalAsync(
                container,
                request.UnpackAll,
                targetCodes,
                "拆箱",
                ct);

            await EnsureBarcodesNotHeldAsync(barcodesToUnpack, ct);
            await EnsureContainersNotHeldAsync(childContainersToUnpack, ct);

            await ExecuteUnpackFromContainerAsync(
                tenantId,
                userId,
                now,
                traceId,
                container,
                barcodesToUnpack,
                childContainersToUnpack,
                logBarcodeUnpack: true,
                logContainerAction: ContainerLogActions.Unpack,
                targetContainerIdForLog: null,
                toWarehouseIdOverride: null,
                toLocationIdOverride: null,
                remark,
                ct);

            await RefreshContainerAndAncestorsStateAsync(container.Id, userId, now, ct);

            container = await db.Queryable<BcContainer>().Where(c => c.Id == container.Id).FirstAsync(ct)!;
            var detail = await BuildContainerDetailAsync(container, ct);
            await BarcodeServiceHelper.SaveIdempotentSnapshotAsync(
                db, tenantId, userId, BarcodePageCodes.Container, "unpack", request.IdempotencyKey, null, detail, now, ct);

            return detail;
        }, ct);
    }

    public async Task<ContainerTransferResultDto> TransferAsync(
        string code,
        ContainerTransferRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fromCode = RequireCode(code);
        var toCode = RequireCode(request.ToContainerCode, "目标容器编码不能为空");
        if (string.Equals(fromCode, toCode, StringComparison.Ordinal))
        {
            throw new BizException("源容器与目标容器不能相同", 422, 422);
        }

        var targetCodes = NormalizeTargetCodes(request.TargetCodes);
        if (!request.TransferAll && targetCodes.Count == 0)
        {
            throw new BizException("请指定待转箱的条码或子容器编码，或勾选全部转箱", 422, 422);
        }

        var (tenantId, userId) = ResolveActor();

        var preReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<ContainerTransferResultDto>(
            db, tenantId, userId, BarcodePageCodes.Container, "transfer", request.IdempotencyKey, null, _timeProvider.GetUtcNow().UtcDateTime, ct);
        if (preReplay is not null)
        {
            return preReplay;
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await BarcodeServiceHelper.TryReplayIdempotentAsync<ContainerTransferResultDto>(
                db, tenantId, userId, BarcodePageCodes.Container, "transfer", request.IdempotencyKey, null, _timeProvider.GetUtcNow().UtcDateTime, ct);
            if (lockedReplay is not null)
            {
                return lockedReplay;
            }

            var fromContainerRaw = await db.Queryable<BcContainer>()
                .Where(c => c.Code == fromCode)
                .FirstAsync(ct)
                ?? throw new BizException($"源容器 '{fromCode}' 不存在", 404, 404);

            var toContainerRaw = await db.Queryable<BcContainer>()
                .Where(c => c.Code == toCode)
                .FirstAsync(ct)
                ?? throw new BizException($"目标容器 '{toCode}' 不存在", 404, 404);

            // 按主键升序加锁，防止双向转箱死锁
            var lockContainerIds = new[] { fromContainerRaw.Id, toContainerRaw.Id }.OrderBy(id => id).ToArray();
            var lockBarcodeIds = new[] { fromContainerRaw.BarcodeId, toContainerRaw.BarcodeId }.OrderBy(id => id).ToArray();
            await dbLockManager.LockRowsAsync(db, "bc_container", lockContainerIds, ct);
            await dbLockManager.LockRowsAsync(db, "bc_barcode", lockBarcodeIds, ct);

            var fromContainer = await db.Queryable<BcContainer>().Where(c => c.Id == fromContainerRaw.Id).FirstAsync(ct)!;
            var toContainer = await db.Queryable<BcContainer>().Where(c => c.Id == toContainerRaw.Id).FirstAsync(ct)!;
            var fromBarcode = await RequireAndLockBarcodeByIdAsync(fromContainer.BarcodeId, ct);
            var toBarcode = await RequireAndLockBarcodeByIdAsync(toContainer.BarcodeId, ct);

            await EnsureContainerOperationalAsync(fromContainer, fromBarcode, "转箱", ct);
            var toType = await EnsureContainerOperationalAsync(toContainer, toBarcode, "转箱", ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var traceId = TraceContext.CurrentTraceId;
            var remark = string.IsNullOrWhiteSpace(request.Remark) ? null : request.Remark.Trim();

            var (barcodesToMove, childContainersToMove) = await ResolveDirectContentsForRemovalAsync(
                fromContainer,
                request.TransferAll,
                targetCodes,
                "转箱",
                ct);

            await EnsureBarcodesNotHeldAsync(barcodesToMove, ct);
            await EnsureContainersNotHeldAsync(childContainersToMove, ct);

            // 先从源容器拆出（写 transfer_out 容器日志与 unpack 条码履历，保留各自仓位用于目标容器校验）
            await ExecuteUnpackFromContainerAsync(
                tenantId,
                userId,
                now,
                traceId,
                fromContainer,
                barcodesToMove,
                childContainersToMove,
                logBarcodeUnpack: true,
                logContainerAction: ContainerLogActions.TransferOut,
                targetContainerIdForLog: toContainer.Id,
                toWarehouseIdOverride: toContainer.WarehouseId,
                toLocationIdOverride: toContainer.LocationId,
                remark,
                ct);

            await RefreshContainerAndAncestorsStateAsync(fromContainer.Id, userId, now, ct);
            fromContainer = await db.Queryable<BcContainer>().Where(c => c.Id == fromContainer.Id).FirstAsync(ct)!;

            // 再执行全套装箱校验并装入目标容器（写 transfer_in 容器日志与 pack 条码履历）
            await ValidateAndExecutePackAsync(
                tenantId,
                userId,
                now,
                traceId,
                toContainer,
                toType,
                barcodesToMove,
                childContainersToMove,
                logBarcodeAction: BarcodeActions.Pack,
                logContainerAction: ContainerLogActions.TransferIn,
                targetContainerIdForLog: fromContainer.Id,
                remark,
                ct);

            var mapped = await MapContainersAsync([fromContainer, toContainer], ct);
            var result = new ContainerTransferResultDto
            {
                FromContainer = mapped[0],
                ToContainer = mapped[1]
            };

            await BarcodeServiceHelper.SaveIdempotentSnapshotAsync(
                db, tenantId, userId, BarcodePageCodes.Container, "transfer", request.IdempotencyKey, null, result, now, ct);

            return result;
        }, ct);
    }

    public async Task<IReadOnlyList<BcBarcode>> ExpandContainerBarcodesAsync(
        long tenantId,
        long containerId,
        CancellationToken ct = default)
    {
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var containerIds = await CollectSubtreeContainerIdsAsync(tenantId, containerId, ct);
            if (containerIds.Count == 0)
            {
                return [];
            }

            return await db.Queryable<BcBarcode>()
                .Where(b => b.TenantId == tenantId
                         && b.ContainerId.HasValue
                         && containerIds.Contains(b.ContainerId.Value))
                .OrderBy(b => b.Id)
                .ToListAsync(ct);
        }
    }

    public async Task ApplyDocumentMovementAsync(
        ContainerDocumentMovementRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MovedBarcodeIds is null || request.MovedBarcodeIds.Count == 0)
        {
            return;
        }

        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var rootContainer = await db.Queryable<BcContainer>()
                    .Where(c => c.TenantId == request.TenantId && c.Id == request.ContainerId)
                    .FirstAsync(ct)
                    ?? throw new BizException($"容器 {request.ContainerId} 不存在", 404, 404);

                var subtreeIds = await CollectSubtreeContainerIdsAsync(request.TenantId, rootContainer.Id, ct);
                await dbLockManager.LockRowsAsync(db, "bc_container", subtreeIds, ct);

                var subtreeContainers = (await db.Queryable<BcContainer>()
                        .Where(c => c.TenantId == request.TenantId && subtreeIds.Contains(c.Id))
                        .OrderBy(c => c.Id)
                        .ToListAsync(ct))
                    .ToDictionary(c => c.Id);

                var expandedBarcodes = await db.Queryable<BcBarcode>()
                    .Where(b => b.TenantId == request.TenantId
                             && b.ContainerId.HasValue
                             && subtreeIds.Contains(b.ContainerId.Value))
                    .OrderBy(b => b.Id)
                    .ToListAsync(ct);

                if (expandedBarcodes.Count == 0)
                {
                    return;
                }

                var movedSet = request.MovedBarcodeIds.Where(id => id > 0).ToHashSet();
                var movedBarcodes = expandedBarcodes.Where(b => movedSet.Contains(b.Id)).ToList();
                if (movedBarcodes.Count == 0)
                {
                    return;
                }

                var now = _timeProvider.GetUtcNow().UtcDateTime;
                var traceId = TraceContext.CurrentTraceId;
                var isFullMove = movedBarcodes.Count == expandedBarcodes.Count;

                if (isFullMove && request.ToWarehouseId.HasValue)
                {
                    // 全移到新仓位：容器及非空子容器整体跟随到新仓位
                    var oldWh = rootContainer.WarehouseId;
                    var oldLoc = rootContainer.LocationId;

                    foreach (var c in subtreeContainers.Values)
                    {
                        if (c.Id == rootContainer.Id || c.Status == ContainerStatuses.InUse)
                        {
                            c.WarehouseId = request.ToWarehouseId;
                            c.LocationId = request.ToLocationId;
                            c.UpdatedBy = userId;
                            c.UpdatedAt = now;
                            await db.Updateable(c)
                                .UpdateColumns(x => new { x.WarehouseId, x.LocationId, x.UpdatedBy, x.UpdatedAt })
                                .ExecuteCommandAsync(ct);
                        }
                    }

                    await db.Insertable(new BcContainerLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = request.TenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        ContainerId = rootContainer.Id,
                        Action = ContainerLogActions.TransferIn,
                        TargetType = ContainerTargetTypes.Container,
                        TargetId = rootContainer.Id,
                        TargetCode = rootContainer.Code,
                        Qty = movedBarcodes.Sum(b => b.Qty),
                        FromWarehouseId = oldWh,
                        FromLocationId = oldLoc,
                        ToWarehouseId = request.ToWarehouseId,
                        ToLocationId = request.ToLocationId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = string.IsNullOrWhiteSpace(request.Remark) ? request.DocNo : request.Remark.Trim()
                    }).ExecuteCommandAsync(ct);

                    return;
                }

                // 部分移动，或全移出仓（出库/调出无新仓位）：被移动条码从所在容器自动拆出并记履历
                await dbLockManager.LockRowsAsync(db, "bc_barcode", movedBarcodes.Select(b => b.Id), ct);

                var barcodeLogs = new List<BcBarcodeLog>(movedBarcodes.Count);
                var containerLogs = new List<BcContainerLog>(movedBarcodes.Count);
                var affectedContainerIds = new HashSet<long> { rootContainer.Id };

                foreach (var b in movedBarcodes)
                {
                    if (!b.ContainerId.HasValue)
                    {
                        continue;
                    }

                    var srcContainerId = b.ContainerId.Value;
                    affectedContainerIds.Add(srcContainerId);
                    subtreeContainers.TryGetValue(srcContainerId, out var srcContainer);

                    b.ContainerId = null;
                    b.UpdatedBy = userId;
                    b.UpdatedAt = now;

                    await db.Updateable(b)
                        .UpdateColumns(x => new { x.ContainerId, x.UpdatedBy, x.UpdatedAt })
                        .ExecuteCommandAsync(ct);

                    barcodeLogs.Add(new BcBarcodeLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = request.TenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        BarcodeId = b.Id,
                        Action = BarcodeActions.Unpack,
                        DocPage = request.DocPage,
                        DocId = request.DocId,
                        DocNo = request.DocNo,
                        QtyBefore = b.Qty,
                        QtyDelta = 0m,
                        QtyAfter = b.Qty,
                        FromWarehouseId = srcContainer?.WarehouseId ?? b.WarehouseId,
                        FromLocationId = srcContainer?.LocationId ?? b.LocationId,
                        ToWarehouseId = request.ToWarehouseId ?? b.WarehouseId,
                        ToLocationId = request.ToLocationId ?? b.LocationId,
                        FromContainerId = srcContainerId,
                        ToContainerId = null,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = request.Remark
                    });

                    containerLogs.Add(new BcContainerLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = request.TenantId,
                        CreatedBy = userId,
                        CreatedAt = now,
                        UpdatedBy = userId,
                        UpdatedAt = now,
                        IsDeleted = false,
                        ContainerId = srcContainerId,
                        Action = ContainerLogActions.Unpack,
                        TargetType = ContainerTargetTypes.Barcode,
                        TargetId = b.Id,
                        TargetCode = b.Code,
                        Qty = b.Qty,
                        FromWarehouseId = srcContainer?.WarehouseId ?? b.WarehouseId,
                        FromLocationId = srcContainer?.LocationId ?? b.LocationId,
                        ToWarehouseId = request.ToWarehouseId,
                        ToLocationId = request.ToLocationId,
                        OperatorId = userId,
                        OccurredAt = now,
                        TraceId = traceId,
                        Remark = string.IsNullOrWhiteSpace(request.Remark) ? request.DocNo : request.Remark.Trim()
                    });
                }

                foreach (var chunk in barcodeLogs.Chunk(30))
                {
                    await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
                }

                foreach (var chunk in containerLogs.Chunk(30))
                {
                    await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
                }

                foreach (var cid in affectedContainerIds)
                {
                    await RefreshContainerAndAncestorsStateAsync(cid, userId, now, ct, request.TenantId);
                }
            }
        }, ct);
    }

    // ==================== 内部核心校验与执行逻辑 ====================

    private async Task ValidateAndExecutePackAsync(
        long tenantId,
        long userId,
        DateTime now,
        string? traceId,
        BcContainer container,
        MdContainerType containerType,
        IReadOnlyList<BcBarcode> directBarcodes,
        IReadOnlyList<BcContainer> childContainers,
        string logBarcodeAction,
        string logContainerAction,
        long? targetContainerIdForLog,
        string? remark,
        CancellationToken ct)
    {
        // 1. 解析主容器当前祖先链（防环 & 深度上限）
        var ancestors = await LoadAncestorChainAsync(tenantId, container, ct);
        var ancestorIds = ancestors.Select(a => a.Id).ToHashSet();
        var ancestorDepth = ancestors.Count; // 含 container 自身，根为 1

        // 2. 加载主容器当前直接内容物与递归内容物
        var existingDirectBarcodes = await db.Queryable<BcBarcode>()
            .Where(b => b.ContainerId == container.Id)
            .ToListAsync(ct);

        var existingDirectChildren = await db.Queryable<BcContainer>()
            .Where(c => c.ParentContainerId == container.Id)
            .ToListAsync(ct);

        var existingExpandedBarcodes = await ExpandContainerBarcodesAsync(tenantId, container.Id, ct);

        // 3. 逐项校验直接条码目标
        var allIncomingExpandedBarcodes = new List<BcBarcode>(directBarcodes);
        var materialIds = new HashSet<long>();
        foreach (var b in directBarcodes)
        {
            await ValidateBarcodeForPackAsync(b, ct);
            materialIds.Add(b.MaterialId!.Value);
        }

        // 4. 逐项校验子容器目标（嵌套开关、防环、<=3 层、子容器及其内容物状态）
        var childExpandedMap = new Dictionary<long, IReadOnlyList<BcBarcode>>(childContainers.Count);
        foreach (var child in childContainers)
        {
            if (child.Id == container.Id)
            {
                throw new BizException($"不能将容器「{child.Code}」装入自身", 422, 422);
            }

            if (!containerType.AllowNested)
            {
                throw new BizException($"容器类型「{containerType.Name}」不允许嵌套子容器", 422, 422);
            }

            if (ancestorIds.Contains(child.Id))
            {
                throw new BizException($"容器「{child.Code}」已是当前容器的上级容器，不能形成循环嵌套", 422, 422);
            }

            if (child.ParentContainerId.HasValue)
            {
                throw new BizException($"子容器「{child.Code}」已在其他容器内，请先拆箱或使用转箱", 422, 422);
            }

            var childBarcode = await RequireAndLockBarcodeByIdAsync(child.BarcodeId, ct);
            await EnsureContainerOperationalAsync(child, childBarcode, "作为子容器装箱", ct);

            var childSubtreeDepth = await ComputeSubtreeDepthAsync(tenantId, child.Id, ct);
            if (ancestorDepth + childSubtreeDepth > MaxNestingDepth)
            {
                throw new BizException($"容器嵌套层级不能超过 {MaxNestingDepth} 层", 422, 422);
            }

            var childExpanded = await ExpandContainerBarcodesAsync(tenantId, child.Id, ct);
            foreach (var cb in childExpanded)
            {
                await ValidateBarcodeStateForContainerContentAsync(cb, ct);
                materialIds.Add(cb.MaterialId!.Value);
            }

            childExpandedMap[child.Id] = childExpanded;
            allIncomingExpandedBarcodes.AddRange(childExpanded);
        }

        // 5. 校验仓位一致性（主容器 + 祖先链 + 全部新内容物）
        var (effectiveWhId, effectiveLocId) = ResolveAndValidateWarehouseLocation(
            container,
            ancestors,
            directBarcodes,
            childContainers,
            childExpandedMap);

        // 6. 校验容量（按 MdContainerType.CapacityMode：barcode_count / qty）
        ValidateCapacity(
            container,
            containerType,
            existingDirectBarcodes.Count + existingDirectChildren.Count,
            directBarcodes.Count + childContainers.Count,
            existingExpandedBarcodes.Sum(b => b.Qty),
            allIncomingExpandedBarcodes.Sum(b => b.Qty));

        // 7. 校验混装规则（按参数 barcode.container_allow_mixed：仓库 > 全局）
        foreach (var existing in existingExpandedBarcodes)
        {
            if (existing.MaterialId.HasValue)
            {
                materialIds.Add(existing.MaterialId.Value);
            }
        }

        // 若当前容器位于父容器下，需同步合并同根容器下的物料集合并检查祖先链混装与数量容量
        if (container.ParentContainerId.HasValue && ancestors.Count > 1)
        {
            var rootAncestor = ancestors[^1];
            var rootExpanded = await ExpandContainerBarcodesAsync(tenantId, rootAncestor.Id, ct);
            foreach (var rb in rootExpanded)
            {
                if (rb.MaterialId.HasValue)
                {
                    materialIds.Add(rb.MaterialId.Value);
                }
            }

            await ValidateAncestorQtyCapacitiesAsync(tenantId, ancestors, allIncomingExpandedBarcodes.Sum(b => b.Qty), ct);
        }

        if (materialIds.Count > 1)
        {
            var allowMixed = await ResolveAllowMixedAsync(effectiveWhId, ct);
            if (!allowMixed)
            {
                throw new BizException("当前仓库参数不允许容器混装不同物料", 422, 422);
            }
        }

        // 8. 落库更新容器、条码及双向日志
        var barcodeLogs = new List<BcBarcodeLog>(directBarcodes.Count);
        var containerLogs = new List<BcContainerLog>(directBarcodes.Count + childContainers.Count);

        foreach (var b in directBarcodes)
        {
            var oldContainerId = b.ContainerId;
            b.ContainerId = container.Id;
            b.UpdatedBy = userId;
            b.UpdatedAt = now;

            await db.Updateable(b)
                .UpdateColumns(x => new { x.ContainerId, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            barcodeLogs.Add(new BcBarcodeLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                BarcodeId = b.Id,
                Action = logBarcodeAction,
                QtyBefore = b.Qty,
                QtyDelta = 0m,
                QtyAfter = b.Qty,
                FromWarehouseId = b.WarehouseId,
                FromLocationId = b.LocationId,
                ToWarehouseId = b.WarehouseId,
                ToLocationId = b.LocationId,
                FromContainerId = oldContainerId,
                ToContainerId = container.Id,
                OperatorId = userId,
                OccurredAt = now,
                TraceId = traceId,
                Remark = remark
            });

            containerLogs.Add(new BcContainerLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                ContainerId = container.Id,
                Action = logContainerAction,
                TargetType = ContainerTargetTypes.Barcode,
                TargetId = b.Id,
                TargetCode = b.Code,
                Qty = b.Qty,
                TargetContainerId = targetContainerIdForLog,
                FromWarehouseId = b.WarehouseId,
                FromLocationId = b.LocationId,
                ToWarehouseId = effectiveWhId,
                ToLocationId = effectiveLocId,
                OperatorId = userId,
                OccurredAt = now,
                TraceId = traceId,
                Remark = remark
            });
        }

        foreach (var child in childContainers)
        {
            child.ParentContainerId = container.Id;
            child.UpdatedBy = userId;
            child.UpdatedAt = now;

            await db.Updateable(child)
                .UpdateColumns(x => new { x.ParentContainerId, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            var childQty = childExpandedMap.TryGetValue(child.Id, out var list) ? list.Sum(x => x.Qty) : 0m;
            containerLogs.Add(new BcContainerLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                ContainerId = container.Id,
                Action = logContainerAction,
                TargetType = ContainerTargetTypes.Container,
                TargetId = child.Id,
                TargetCode = child.Code,
                Qty = childQty,
                TargetContainerId = targetContainerIdForLog ?? child.Id,
                FromWarehouseId = child.WarehouseId,
                FromLocationId = child.LocationId,
                ToWarehouseId = effectiveWhId ?? child.WarehouseId,
                ToLocationId = effectiveLocId ?? child.LocationId,
                OperatorId = userId,
                OccurredAt = now,
                TraceId = traceId,
                Remark = remark
            });
        }

        container.Status = ContainerStatuses.InUse;
        if (effectiveWhId.HasValue)
        {
            container.WarehouseId = effectiveWhId;
            container.LocationId = effectiveLocId;
        }
        container.UpdatedBy = userId;
        container.UpdatedAt = now;

        await db.Updateable(container)
            .UpdateColumns(x => new { x.Status, x.WarehouseId, x.LocationId, x.UpdatedBy, x.UpdatedAt })
            .ExecuteCommandAsync(ct);

        // 若存在上级容器且之前无仓位（先放入了空子容器），向上同步仓位
        if (effectiveWhId.HasValue && ancestors.Count > 1)
        {
            foreach (var anc in ancestors.Skip(1))
            {
                if (!anc.WarehouseId.HasValue)
                {
                    anc.Status = ContainerStatuses.InUse;
                    anc.WarehouseId = effectiveWhId;
                    anc.LocationId = effectiveLocId;
                    anc.UpdatedBy = userId;
                    anc.UpdatedAt = now;
                    await db.Updateable(anc)
                        .UpdateColumns(x => new { x.Status, x.WarehouseId, x.LocationId, x.UpdatedBy, x.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
            }
        }

        foreach (var chunk in barcodeLogs.Chunk(30))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        foreach (var chunk in containerLogs.Chunk(30))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }
    }

    private async Task ExecuteUnpackFromContainerAsync(
        long tenantId,
        long userId,
        DateTime now,
        string? traceId,
        BcContainer container,
        IReadOnlyList<BcBarcode> barcodesToUnpack,
        IReadOnlyList<BcContainer> childContainersToUnpack,
        bool logBarcodeUnpack,
        string logContainerAction,
        long? targetContainerIdForLog,
        long? toWarehouseIdOverride,
        long? toLocationIdOverride,
        string? remark,
        CancellationToken ct)
    {
        var barcodeLogs = new List<BcBarcodeLog>(barcodesToUnpack.Count);
        var containerLogs = new List<BcContainerLog>(barcodesToUnpack.Count + childContainersToUnpack.Count);

        foreach (var b in barcodesToUnpack)
        {
            b.ContainerId = null;
            b.UpdatedBy = userId;
            b.UpdatedAt = now;

            await db.Updateable(b)
                .UpdateColumns(x => new { x.ContainerId, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            if (logBarcodeUnpack)
            {
                barcodeLogs.Add(new BcBarcodeLog
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    BarcodeId = b.Id,
                    Action = BarcodeActions.Unpack,
                    QtyBefore = b.Qty,
                    QtyDelta = 0m,
                    QtyAfter = b.Qty,
                    FromWarehouseId = b.WarehouseId,
                    FromLocationId = b.LocationId,
                    ToWarehouseId = b.WarehouseId,
                    ToLocationId = b.LocationId,
                    FromContainerId = container.Id,
                    ToContainerId = null,
                    OperatorId = userId,
                    OccurredAt = now,
                    TraceId = traceId,
                    Remark = remark
                });
            }

            containerLogs.Add(new BcContainerLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                ContainerId = container.Id,
                Action = logContainerAction,
                TargetType = ContainerTargetTypes.Barcode,
                TargetId = b.Id,
                TargetCode = b.Code,
                Qty = b.Qty,
                TargetContainerId = targetContainerIdForLog,
                FromWarehouseId = container.WarehouseId,
                FromLocationId = container.LocationId,
                ToWarehouseId = toWarehouseIdOverride ?? b.WarehouseId,
                ToLocationId = toLocationIdOverride ?? b.LocationId,
                OperatorId = userId,
                OccurredAt = now,
                TraceId = traceId,
                Remark = remark
            });
        }

        foreach (var child in childContainersToUnpack)
        {
            var childExpanded = await ExpandContainerBarcodesAsync(tenantId, child.Id, ct);
            var childQty = childExpanded.Sum(x => x.Qty);

            child.ParentContainerId = null;
            child.UpdatedBy = userId;
            child.UpdatedAt = now;

            await db.Updateable(child)
                .UpdateColumns(x => new { x.ParentContainerId, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            containerLogs.Add(new BcContainerLog
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                ContainerId = container.Id,
                Action = logContainerAction,
                TargetType = ContainerTargetTypes.Container,
                TargetId = child.Id,
                TargetCode = child.Code,
                Qty = childQty,
                TargetContainerId = targetContainerIdForLog ?? child.Id,
                FromWarehouseId = container.WarehouseId,
                FromLocationId = container.LocationId,
                ToWarehouseId = toWarehouseIdOverride ?? child.WarehouseId,
                ToLocationId = toLocationIdOverride ?? child.LocationId,
                OperatorId = userId,
                OccurredAt = now,
                TraceId = traceId,
                Remark = remark
            });
        }

        foreach (var chunk in barcodeLogs.Chunk(30))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        foreach (var chunk in containerLogs.Chunk(30))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }
    }

    private async Task RefreshContainerAndAncestorsStateAsync(
        long startContainerId,
        long userId,
        DateTime now,
        CancellationToken ct,
        long? explicitTenantId = null)
    {
        var tenantId = explicitTenantId ?? (currentTenant.TenantId ?? currentUser.TenantId ?? 0);
        var visited = new HashSet<long>();
        long? cursorId = startContainerId;

        while (cursorId.HasValue && cursorId.Value > 0 && visited.Add(cursorId.Value))
        {
            var current = await db.Queryable<BcContainer>()
                .Where(c => c.Id == cursorId.Value)
                .FirstAsync(ct);
            if (current is null)
            {
                break;
            }

            if (current.Status != ContainerStatuses.Disabled)
            {
                var hasDirectBarcodes = await db.Queryable<BcBarcode>()
                    .Where(b => b.ContainerId == current.Id)
                    .AnyAsync(ct);
                var hasDirectChildren = await db.Queryable<BcContainer>()
                    .Where(c => c.ParentContainerId == current.Id)
                    .AnyAsync(ct);

                var expandedCount = (await ExpandContainerBarcodesAsync(tenantId, current.Id, ct)).Count;

                if (!hasDirectBarcodes && !hasDirectChildren)
                {
                    current.Status = ContainerStatuses.Empty;
                    current.WarehouseId = null;
                    current.LocationId = null;
                }
                else
                {
                    current.Status = ContainerStatuses.InUse;
                    if (expandedCount == 0)
                    {
                        current.WarehouseId = null;
                        current.LocationId = null;
                    }
                }

                current.UpdatedBy = userId;
                current.UpdatedAt = now;
                await db.Updateable(current)
                    .UpdateColumns(x => new { x.Status, x.WarehouseId, x.LocationId, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            cursorId = current.ParentContainerId;
        }
    }

    private async Task<MdContainerType> EnsureContainerOperationalAsync(
        BcContainer container,
        BcBarcode containerBarcode,
        string opLabel,
        CancellationToken ct)
    {
        if (string.Equals(container.Status, ContainerStatuses.Disabled, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException($"容器「{container.Code}」已停用，不能{opLabel}", 422, 422);
        }

        if (!string.Equals(containerBarcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException($"容器条码「{container.Code}」已作废，不能{opLabel}", 422, 422);
        }

        await EnsureContainersNotHeldAsync([container], ct);

        var containerType = await db.Queryable<MdContainerType>()
            .Where(t => t.Id == container.ContainerTypeId)
            .FirstAsync(ct)
            ?? throw new BizException($"容器「{container.Code}」关联的容器类型不存在", 422, 422);

        if (containerType.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"容器类型「{containerType.Name}」已停用，不能{opLabel}", 422, 422);
        }

        return containerType;
    }

    private async Task ValidateBarcodeForPackAsync(BcBarcode barcode, CancellationToken ct)
    {
        if (barcode.ContainerId.HasValue)
        {
            throw new BizException($"条码「{barcode.Code}」已在其他容器内，请先拆箱或使用转箱", 422, 422);
        }

        await ValidateBarcodeStateForContainerContentAsync(barcode, ct);
    }

    private async Task ValidateBarcodeStateForContainerContentAsync(BcBarcode barcode, CancellationToken ct)
    {
        if (!string.Equals(barcode.ValidStatus, BarcodeValidStatuses.Normal, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException($"条码「{barcode.Code}」已作废，不能装箱", 422, 422);
        }

        await EnsureBarcodesNotHeldAsync([barcode], ct);

        var flow = BarcodeFlowStatuses.Normalize(barcode.FlowStatus);
        if (flow is not (BarcodeFlowStatuses.Received or BarcodeFlowStatuses.InStock))
        {
            throw new BizException($"条码「{barcode.Code}」当前流转状态为 '{flow}'，仅暂收或在库状态允许装箱", 422, 422);
        }

        if (!barcode.MaterialId.HasValue || barcode.MaterialId.Value <= 0)
        {
            throw new BizException($"条码「{barcode.Code}」缺少物料信息，不能装箱", 422, 422);
        }

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == barcode.MaterialId.Value)
            .FirstAsync(ct)
            ?? throw new BizException($"条码「{barcode.Code}」关联物料不存在", 422, 422);

        if (string.Equals(MaterialControlTypes.Normalize(material.ControlType), MaterialControlTypes.Item, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException($"品号管控物料「{material.Name}」没有条码，不能装箱", 422, 422);
        }

        if (!barcode.WarehouseId.HasValue || !barcode.LocationId.HasValue)
        {
            throw new BizException($"条码「{barcode.Code}」缺少仓位信息，不能装箱", 422, 422);
        }
    }

    private static (long? WarehouseId, long? LocationId) ResolveAndValidateWarehouseLocation(
        BcContainer container,
        IReadOnlyList<BcContainer> ancestors,
        IReadOnlyList<BcBarcode> directBarcodes,
        IReadOnlyList<BcContainer> childContainers,
        IReadOnlyDictionary<long, IReadOnlyList<BcBarcode>> childExpandedMap)
    {
        long? expectedWh = container.WarehouseId;
        long? expectedLoc = container.LocationId;

        if (!expectedWh.HasValue)
        {
            var ancestorWithWh = ancestors.FirstOrDefault(a => a.WarehouseId.HasValue);
            if (ancestorWithWh is not null)
            {
                expectedWh = ancestorWithWh.WarehouseId;
                expectedLoc = ancestorWithWh.LocationId;
            }
        }

        foreach (var b in directBarcodes)
        {
            if (!b.WarehouseId.HasValue || !b.LocationId.HasValue)
            {
                throw new BizException($"条码「{b.Code}」缺少仓位信息，不能装箱", 422, 422);
            }

            if (!expectedWh.HasValue)
            {
                expectedWh = b.WarehouseId;
                expectedLoc = b.LocationId;
            }
            else if (b.WarehouseId != expectedWh || b.LocationId != expectedLoc)
            {
                throw new BizException($"条码「{b.Code}」所在仓位与容器不一致，不能混装入同一容器", 422, 422);
            }
        }

        foreach (var child in childContainers)
        {
            var childExpanded = childExpandedMap.TryGetValue(child.Id, out var list) ? list : [];
            if (childExpanded.Count == 0 && !child.WarehouseId.HasValue)
            {
                // 空子容器无仓位限制
                continue;
            }

            var childWh = child.WarehouseId ?? childExpanded.FirstOrDefault()?.WarehouseId;
            var childLoc = child.LocationId ?? childExpanded.FirstOrDefault()?.LocationId;
            if (!childWh.HasValue || !childLoc.HasValue)
            {
                throw new BizException($"非空子容器「{child.Code}」缺少仓位信息，不能装箱", 422, 422);
            }

            foreach (var cb in childExpanded)
            {
                if (cb.WarehouseId != childWh || cb.LocationId != childLoc)
                {
                    throw new BizException($"子容器「{child.Code}」内存在仓位不一致的条码", 422, 422);
                }
            }

            if (!expectedWh.HasValue)
            {
                expectedWh = childWh;
                expectedLoc = childLoc;
            }
            else if (childWh != expectedWh || childLoc != expectedLoc)
            {
                throw new BizException($"子容器「{child.Code}」所在仓位与目标容器不一致", 422, 422);
            }
        }

        return (expectedWh, expectedLoc);
    }

    private static void ValidateCapacity(
        BcContainer container,
        MdContainerType containerType,
        int existingDirectCount,
        int incomingDirectCount,
        decimal existingTotalQty,
        decimal incomingTotalQty)
    {
        var mode = (containerType.CapacityMode ?? ContainerCapacityModes.BarcodeCount).Trim().ToLowerInvariant();
        if (string.Equals(mode, ContainerCapacityModes.Qty, StringComparison.Ordinal))
        {
            var nextQty = existingTotalQty + incomingTotalQty;
            if (nextQty > containerType.Capacity)
            {
                throw new BizException(
                    $"容器「{container.Code}」超出数量容量上限（当前+本次 {nextQty:0.######} > 上限 {containerType.Capacity:0.######}）",
                    422,
                    422);
            }
            return;
        }

        var nextCount = existingDirectCount + incomingDirectCount;
        if (nextCount > containerType.Capacity)
        {
            throw new BizException(
                $"容器「{container.Code}」超出条码件数容量上限（当前+本次 {nextCount} > 上限 {containerType.Capacity:0.######}）",
                422,
                422);
        }
    }

    private async Task ValidateAncestorQtyCapacitiesAsync(
        long tenantId,
        IReadOnlyList<BcContainer> ancestors,
        decimal addedQty,
        CancellationToken ct)
    {
        if (addedQty <= 0m || ancestors.Count <= 1)
        {
            return;
        }

        var ancestorTypeIds = ancestors.Skip(1).Select(a => a.ContainerTypeId).Distinct().ToList();
        var typeMap = (await db.Queryable<MdContainerType>()
                .Where(t => ancestorTypeIds.Contains(t.Id))
                .ToListAsync(ct))
            .ToDictionary(t => t.Id);

        foreach (var anc in ancestors.Skip(1))
        {
            if (!typeMap.TryGetValue(anc.ContainerTypeId, out var ancType))
            {
                continue;
            }

            if (string.Equals(ancType.CapacityMode, ContainerCapacityModes.Qty, StringComparison.OrdinalIgnoreCase))
            {
                var ancQty = (await ExpandContainerBarcodesAsync(tenantId, anc.Id, ct)).Sum(b => b.Qty);
                if (ancQty + addedQty > ancType.Capacity)
                {
                    throw new BizException(
                        $"上级容器「{anc.Code}」超出数量容量上限（当前+本次 {ancQty + addedQty:0.######} > 上限 {ancType.Capacity:0.######}）",
                        422,
                        422);
                }
            }
        }
    }

    private async Task<bool> ResolveAllowMixedAsync(long? warehouseId, CancellationToken ct)
    {
        if (paramResolver is null)
        {
            return false;
        }

        try
        {
            var ctx = warehouseId.HasValue
                ? new ParamResolveContext(WarehouseId: warehouseId.Value)
                : ParamResolveContext.Empty;
            return await paramResolver.GetAsync<bool>(AllowMixedParamKey, ctx, ct);
        }
        catch (BizException ex) when (ex.HttpStatusCode == 404)
        {
            // 测试环境尚未同步参数定义时回退到默认值 false
            return false;
        }
    }

    private async Task<(List<BcBarcode> Barcodes, List<BcContainer> ChildContainers)> ResolveAndLockPackTargetsAsync(
        IReadOnlyList<string> targetCodes,
        CancellationToken ct)
    {
        var barcodes = await db.Queryable<BcBarcode>()
            .Where(b => targetCodes.Contains(b.Code))
            .ToListAsync(ct);

        var foundMap = barcodes.ToDictionary(b => b.Code, StringComparer.Ordinal);
        var missing = targetCodes.FirstOrDefault(c => !foundMap.ContainsKey(c));
        if (missing is not null)
        {
            throw new BizException($"条码或容器 '{missing}' 不存在", 404, 404);
        }

        await dbLockManager.LockRowsAsync(db, "bc_barcode", barcodes.Select(b => b.Id), ct);

        barcodes = await db.Queryable<BcBarcode>()
            .Where(b => targetCodes.Contains(b.Code))
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        var containerBarcodes = barcodes
            .Where(b => string.Equals(b.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var itemBarcodes = barcodes
            .Where(b => !string.Equals(b.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var childContainers = new List<BcContainer>();
        if (containerBarcodes.Count > 0)
        {
            var cCodes = containerBarcodes.Select(b => b.Code).ToList();
            var rawContainers = await db.Queryable<BcContainer>()
                .Where(c => cCodes.Contains(c.Code))
                .OrderBy(c => c.Id)
                .ToListAsync(ct);

            if (rawContainers.Count != cCodes.Count)
            {
                var foundC = rawContainers.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
                var missingC = cCodes.First(c => !foundC.Contains(c));
                throw new BizException($"容器档案 '{missingC}' 不存在", 404, 404);
            }

            await dbLockManager.LockRowsAsync(db, "bc_container", rawContainers.Select(c => c.Id), ct);
            childContainers = await db.Queryable<BcContainer>()
                .Where(c => cCodes.Contains(c.Code))
                .OrderBy(c => c.Id)
                .ToListAsync(ct);
        }

        return (itemBarcodes, childContainers);
    }

    private async Task<(List<BcBarcode> Barcodes, List<BcContainer> ChildContainers)> ResolveDirectContentsForRemovalAsync(
        BcContainer container,
        bool selectAll,
        IReadOnlyList<string> targetCodes,
        string opLabel,
        CancellationToken ct)
    {
        var directBarcodes = await db.Queryable<BcBarcode>()
            .Where(b => b.ContainerId == container.Id)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        var directChildren = await db.Queryable<BcContainer>()
            .Where(c => c.ParentContainerId == container.Id)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);

        if (selectAll)
        {
            if (directBarcodes.Count == 0 && directChildren.Count == 0)
            {
                throw new BizException($"容器「{container.Code}」为空，没有可{opLabel}的内容物", 422, 422);
            }

            await dbLockManager.LockRowsAsync(db, "bc_barcode", directBarcodes.Select(b => b.Id), ct);
            await dbLockManager.LockRowsAsync(db, "bc_container", directChildren.Select(c => c.Id), ct);
            return (directBarcodes, directChildren);
        }

        var barcodeByCode = directBarcodes.ToDictionary(b => b.Code, StringComparer.Ordinal);
        var childByCode = directChildren.ToDictionary(c => c.Code, StringComparer.Ordinal);

        var selectedBarcodes = new List<BcBarcode>();
        var selectedChildren = new List<BcContainer>();

        foreach (var targetCode in targetCodes)
        {
            if (barcodeByCode.TryGetValue(targetCode, out var b))
            {
                selectedBarcodes.Add(b);
            }
            else if (childByCode.TryGetValue(targetCode, out var c))
            {
                selectedChildren.Add(c);
            }
            else
            {
                throw new BizException($"条码或子容器「{targetCode}」不在容器「{container.Code}」内", 422, 422);
            }
        }

        await dbLockManager.LockRowsAsync(db, "bc_barcode", selectedBarcodes.Select(b => b.Id), ct);
        await dbLockManager.LockRowsAsync(db, "bc_container", selectedChildren.Select(c => c.Id), ct);

        return (selectedBarcodes, selectedChildren);
    }

    private async Task<List<BcContainer>> LoadAncestorChainAsync(
        long tenantId,
        BcContainer container,
        CancellationToken ct)
    {
        var chain = new List<BcContainer> { container };
        var visited = new HashSet<long> { container.Id };
        var parentId = container.ParentContainerId;

        while (parentId.HasValue && parentId.Value > 0 && visited.Add(parentId.Value))
        {
            var parent = await db.Queryable<BcContainer>()
                .Where(c => c.TenantId == tenantId && c.Id == parentId.Value)
                .FirstAsync(ct);
            if (parent is null)
            {
                break;
            }

            chain.Add(parent);
            parentId = parent.ParentContainerId;
        }

        return chain;
    }

    private async Task<int> ComputeSubtreeDepthAsync(
        long tenantId,
        long rootContainerId,
        CancellationToken ct)
    {
        var visited = new HashSet<long> { rootContainerId };
        var frontier = new List<long> { rootContainerId };
        var depth = 0;

        while (frontier.Count > 0)
        {
            depth++;
            var children = await db.Queryable<BcContainer>()
                .Where(c => c.TenantId == tenantId
                         && c.ParentContainerId.HasValue
                         && frontier.Contains(c.ParentContainerId.Value))
                .Select(c => c.Id)
                .ToListAsync(ct);

            frontier = children.Where(id => visited.Add(id)).ToList();
        }

        return depth;
    }

    private async Task<List<long>> CollectSubtreeContainerIdsAsync(
        long tenantId,
        long rootContainerId,
        CancellationToken ct)
    {
        var result = new List<long>();
        var visited = new HashSet<long>();
        var frontier = new List<long>();

        var rootExists = await db.Queryable<BcContainer>()
            .Where(c => c.TenantId == tenantId && c.Id == rootContainerId)
            .AnyAsync(ct);
        if (!rootExists)
        {
            return result;
        }

        visited.Add(rootContainerId);
        result.Add(rootContainerId);
        frontier.Add(rootContainerId);

        while (frontier.Count > 0)
        {
            var childIds = await db.Queryable<BcContainer>()
                .Where(c => c.TenantId == tenantId
                         && c.ParentContainerId.HasValue
                         && frontier.Contains(c.ParentContainerId.Value))
                .Select(c => c.Id)
                .ToListAsync(ct);

            frontier = [];
            foreach (var id in childIds)
            {
                if (visited.Add(id))
                {
                    result.Add(id);
                    frontier.Add(id);
                }
            }
        }

        return result;
    }

    private async Task EnsureBarcodesNotHeldAsync(IReadOnlyCollection<BcBarcode> barcodes, CancellationToken ct)
    {
        if (barcodes.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            return;
        }

        var ids = barcodes.Select(b => b.Id).Distinct().ToList();
        var hold = await db.Queryable<LcHold>()
            .Where(h => h.PageCode == BarcodePageCodes.HoldPageCode
                     && ids.Contains(h.RecordId)
                     && h.IsActive)
            .FirstAsync(ct);

        if (hold is not null)
        {
            var heldCode = barcodes.FirstOrDefault(b => b.Id == hold.RecordId)?.Code ?? hold.RecordId.ToString();
            throw new BizException($"条码「{heldCode}」已挂起，不允许执行当前容器操作（原因：{hold.Reason}）", 422, 422);
        }
    }

    private async Task EnsureContainersNotHeldAsync(IReadOnlyCollection<BcContainer> containers, CancellationToken ct)
    {
        if (containers.Count == 0 || !db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            return;
        }

        var containerIds = containers.Select(c => c.Id).Distinct().ToList();
        var barcodeIds = containers.Select(c => c.BarcodeId).Distinct().ToList();

        var hold = await db.Queryable<LcHold>()
            .Where(h => h.IsActive
                     && ((h.PageCode == BarcodePageCodes.HoldPageCode && barcodeIds.Contains(h.RecordId))
                         || (h.PageCode == BarcodePageCodes.Container && containerIds.Contains(h.RecordId))))
            .FirstAsync(ct);

        if (hold is not null)
        {
            var heldCode = containers.FirstOrDefault(c =>
                (hold.PageCode == BarcodePageCodes.HoldPageCode && c.BarcodeId == hold.RecordId)
                || (hold.PageCode == BarcodePageCodes.Container && c.Id == hold.RecordId))?.Code
                ?? hold.RecordId.ToString();
            throw new BizException($"容器「{heldCode}」已挂起，不允许执行当前操作（原因：{hold.Reason}）", 422, 422);
        }
    }

    private async Task<BcContainer> RequireAndLockContainerByCodeAsync(string normalizedCode, CancellationToken ct)
    {
        var container = await db.Queryable<BcContainer>()
            .Where(c => c.Code == normalizedCode)
            .FirstAsync(ct)
            ?? throw new BizException($"容器 '{normalizedCode}' 不存在", 404, 404);

        await dbLockManager.LockRowsAsync(db, "bc_container", [container.Id], ct);

        return await db.Queryable<BcContainer>()
            .Where(c => c.Id == container.Id)
            .FirstAsync(ct)
            ?? throw new BizException($"容器 '{normalizedCode}' 不存在", 404, 404);
    }

    private async Task<BcBarcode> RequireAndLockBarcodeByIdAsync(long barcodeId, CancellationToken ct)
    {
        await dbLockManager.LockRowsAsync(db, "bc_barcode", [barcodeId], ct);

        return await db.Queryable<BcBarcode>()
            .Where(b => b.Id == barcodeId)
            .FirstAsync(ct)
            ?? throw new BizException($"容器条码 {barcodeId} 不存在", 404, 404);
    }

    private async Task<ContainerDetailDto> BuildContainerDetailAsync(BcContainer container, CancellationToken ct)
    {
        var tenantId = container.TenantId > 0 ? container.TenantId : (currentTenant.TenantId ?? currentUser.TenantId ?? 0);

        var directBarcodes = await db.Queryable<BcBarcode>()
            .Where(b => b.ContainerId == container.Id)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        var directChildren = await db.Queryable<BcContainer>()
            .Where(c => c.ParentContainerId == container.Id)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);

        var expandedEntities = await ExpandContainerBarcodesAsync(tenantId, container.Id, ct);

        var logs = await db.Queryable<BcContainerLog>()
            .Where(l => l.ContainerId == container.Id)
            .OrderByDescending(l => l.OccurredAt)
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        var containerDtos = await MapContainersAsync([container, .. directChildren], ct);
        var mappedItems = await BarcodeServiceHelper.MapBarcodesAsync(db, directBarcodes, ct);
        var mappedExpanded = await BarcodeServiceHelper.MapBarcodesAsync(db, expandedEntities, ct);

        var operatorIds = logs.Select(l => l.OperatorId).Where(id => id > 0).Distinct().ToList();
        var userNames = await BarcodeServiceHelper.LoadUserNamesAsync(db, operatorIds, ct);

        var targetContainerIds = logs
            .Where(l => l.TargetContainerId.HasValue)
            .Select(l => l.TargetContainerId!.Value)
            .Distinct()
            .ToList();
        var targetContainerMap = targetContainerIds.Count == 0
            ? []
            : (await db.Queryable<BcContainer>()
                    .Where(c => targetContainerIds.Contains(c.Id))
                    .Select(c => new { c.Id, c.Code })
                    .ToListAsync(ct))
                .ToDictionary(c => c.Id, c => c.Code);

        var logDtos = logs.Select(l =>
        {
            userNames.TryGetValue(l.OperatorId, out var opName);
            string? targetContainerCode = null;
            if (l.TargetContainerId.HasValue)
            {
                targetContainerMap.TryGetValue(l.TargetContainerId.Value, out targetContainerCode);
            }

            return new BcContainerLogDto
            {
                Id = l.Id,
                ContainerId = l.ContainerId,
                Action = l.Action,
                TargetType = l.TargetType,
                TargetId = l.TargetId,
                TargetCode = l.TargetCode,
                Qty = l.Qty,
                TargetContainerId = l.TargetContainerId,
                TargetContainerCode = targetContainerCode,
                FromWarehouseId = l.FromWarehouseId,
                FromLocationId = l.FromLocationId,
                ToWarehouseId = l.ToWarehouseId,
                ToLocationId = l.ToLocationId,
                OperatorId = l.OperatorId,
                OperatorName = opName,
                OccurredAt = l.OccurredAt,
                TraceId = l.TraceId,
                Remark = l.Remark
            };
        }).ToList();

        return new ContainerDetailDto
        {
            Container = containerDtos[0],
            Items = mappedItems,
            ChildContainers = containerDtos.Skip(1).ToList(),
            ExpandedBarcodes = mappedExpanded,
            Logs = logDtos
        };
    }

    private async Task<IReadOnlyList<BcContainerDto>> MapContainersAsync(
        IReadOnlyList<BcContainer> containers,
        CancellationToken ct)
    {
        if (containers.Count == 0)
        {
            return [];
        }

        var containerIds = containers.Select(c => c.Id).Distinct().ToList();
        var barcodeIds = containers.Select(c => c.BarcodeId).Distinct().ToList();
        var typeIds = containers.Select(c => c.ContainerTypeId).Distinct().ToList();
        var parentIds = containers.Where(c => c.ParentContainerId.HasValue).Select(c => c.ParentContainerId!.Value).Distinct().ToList();
        var whIds = containers.Where(c => c.WarehouseId.HasValue).Select(c => c.WarehouseId!.Value).Distinct().ToList();
        var locIds = containers.Where(c => c.LocationId.HasValue).Select(c => c.LocationId!.Value).Distinct().ToList();

        var types = typeIds.Count == 0
            ? []
            : (await db.Queryable<MdContainerType>()
                    .Where(t => typeIds.Contains(t.Id))
                    .ToListAsync(ct))
                .ToDictionary(t => t.Id);

        var parents = parentIds.Count == 0
            ? []
            : (await db.Queryable<BcContainer>()
                    .Where(c => parentIds.Contains(c.Id))
                    .Select(c => new { c.Id, c.Code })
                    .ToListAsync(ct))
                .ToDictionary(c => c.Id, c => c.Code);

        var warehouses = whIds.Count == 0
            ? []
            : (await db.Queryable<MdWarehouse>()
                    .Where(w => whIds.Contains(w.Id))
                    .Select(w => new { w.Id, w.Code, w.Name })
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var locations = locIds.Count == 0
            ? []
            : (await db.Queryable<MdLocation>()
                    .Where(l => locIds.Contains(l.Id))
                    .Select(l => new { l.Id, l.Code, l.Name })
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

        var holdsByContainer = new Dictionary<long, string>();
        if (db.DbMaintenance.IsAnyTable("lc_hold", false))
        {
            var holds = await db.Queryable<LcHold>()
                .Where(h => h.IsActive
                         && ((h.PageCode == BarcodePageCodes.HoldPageCode && barcodeIds.Contains(h.RecordId))
                             || (h.PageCode == BarcodePageCodes.Container && containerIds.Contains(h.RecordId))))
                .ToListAsync(ct);

            foreach (var c in containers)
            {
                var matchedHold = holds.FirstOrDefault(h =>
                    (h.PageCode == BarcodePageCodes.HoldPageCode && h.RecordId == c.BarcodeId)
                    || (h.PageCode == BarcodePageCodes.Container && h.RecordId == c.Id));
                if (matchedHold is not null)
                {
                    holdsByContainer[c.Id] = matchedHold.Reason;
                }
            }
        }

        // 计算直接件数、递归条码数与递归总数量
        var allSubtreeIdsByRoot = new Dictionary<long, List<long>>(containers.Count);
        var unionSubtreeIds = new HashSet<long>(containerIds);
        foreach (var c in containers)
        {
            var tenantId = c.TenantId > 0 ? c.TenantId : (currentTenant.TenantId ?? currentUser.TenantId ?? 0);
            var subIds = await CollectSubtreeContainerIdsAsync(tenantId, c.Id, ct);
            allSubtreeIdsByRoot[c.Id] = subIds;
            foreach (var sid in subIds)
            {
                unionSubtreeIds.Add(sid);
            }
        }

        var directChildCounts = (await db.Queryable<BcContainer>()
                .Where(c => c.ParentContainerId.HasValue && containerIds.Contains(c.ParentContainerId.Value))
                .Select(c => c.ParentContainerId!.Value)
                .ToListAsync(ct))
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        var subtreeBarcodes = unionSubtreeIds.Count == 0
            ? []
            : await db.Queryable<BcBarcode>()
                .Where(b => b.ContainerId.HasValue && unionSubtreeIds.Contains(b.ContainerId.Value))
                .Select(b => new { ContainerId = b.ContainerId!.Value, b.Qty })
                .ToListAsync(ct);

        var statsByContainerId = subtreeBarcodes
            .GroupBy(x => x.ContainerId)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Qty: g.Sum(x => x.Qty)));

        return containers.Select(c =>
        {
            types.TryGetValue(c.ContainerTypeId, out var cType);
            parents.TryGetValue(c.ParentContainerId ?? 0, out var parentCode);
            var wh = c.WarehouseId.HasValue && warehouses.TryGetValue(c.WarehouseId.Value, out var w) ? w : null;
            var loc = c.LocationId.HasValue && locations.TryGetValue(c.LocationId.Value, out var l) ? l : null;

            var directBarcodeCount = statsByContainerId.TryGetValue(c.Id, out var ownStats) ? ownStats.Count : 0;
            var directChildCount = directChildCounts.TryGetValue(c.Id, out var cc) ? cc : 0;

            var totalBarcodeCount = 0;
            var totalQty = 0m;
            if (allSubtreeIdsByRoot.TryGetValue(c.Id, out var subIds))
            {
                foreach (var sid in subIds)
                {
                    if (statsByContainerId.TryGetValue(sid, out var st))
                    {
                        totalBarcodeCount += st.Count;
                        totalQty += st.Qty;
                    }
                }
            }

            var isHeld = holdsByContainer.TryGetValue(c.Id, out var holdReason);

            return new BcContainerDto
            {
                Id = c.Id,
                BarcodeId = c.BarcodeId,
                Code = c.Code,
                ContainerTypeId = c.ContainerTypeId,
                ContainerTypeCode = cType?.Code,
                ContainerTypeName = cType?.Name,
                Kind = cType?.Kind ?? ContainerKinds.Other,
                CapacityMode = cType?.CapacityMode ?? ContainerCapacityModes.BarcodeCount,
                Capacity = cType?.Capacity ?? 0m,
                AllowNest = cType?.AllowNested ?? false,
                Status = c.Status,
                ParentContainerId = c.ParentContainerId,
                ParentContainerCode = parentCode,
                WarehouseId = c.WarehouseId,
                WarehouseCode = wh?.Code,
                WarehouseName = wh?.Name,
                LocationId = c.LocationId,
                LocationCode = loc?.Code,
                LocationName = loc?.Name,
                DirectItemCount = directBarcodeCount + directChildCount,
                TotalBarcodeCount = totalBarcodeCount,
                TotalQty = totalQty,
                IsHeld = isHeld,
                HoldReason = isHeld ? holdReason : null,
                CreatedAt = c.CreatedAt,
                UpdatedAt = c.UpdatedAt
            };
        }).ToList();
    }

    private (long TenantId, long UserId) ResolveActor()
        => (currentTenant.TenantId ?? currentUser.TenantId ?? 0, currentUser.UserId ?? 0);

    private static string RequireCode(string? code, string message = "容器编码不能为空")
        => string.IsNullOrWhiteSpace(code)
            ? throw new BizException(message, 400, 400)
            : code.Trim();

    private static List<string> NormalizeTargetCodes(IEnumerable<string>? codes)
    {
        if (codes is null)
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in codes)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var trimmed = raw.Trim();
            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}
