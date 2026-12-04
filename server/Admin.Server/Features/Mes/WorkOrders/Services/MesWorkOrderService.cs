using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Services;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.WorkOrders.Services;

/// <summary>
/// MES 生产工单管理、BOM/工艺路线快照固化、齐套检查、状态流转与工序/用料回写服务实现。
/// 所有入口受 <see cref="MesFeatureGuard"/> 保护。
/// </summary>
public sealed class MesWorkOrderService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IBomService bomService,
    IRoutingService routingService,
    ISerialNumberGenerator serialNumberGenerator,
    TimeProvider? timeProvider = null) : IMesWorkOrderService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public async Task<PagedResult<WorkOrderListItemDto>> GetWorkOrdersAsync(WorkOrderQuery query, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesWorkOrder>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            var matchedMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && (m.Code.Contains(kw) || m.Name.Contains(kw)))
                .Select(m => m.Id)
                .ToListAsync(ct);

            q = matchedMatIds.Count > 0
                ? q.Where(x => x.WoNo.Contains(kw) || (x.SourceNo != null && x.SourceNo.Contains(kw)) || matchedMatIds.Contains(x.MaterialId))
                : q.Where(x => x.WoNo.Contains(kw) || (x.SourceNo != null && x.SourceNo.Contains(kw)));
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!MesWorkOrderStatuses.IsValid(query.Status))
            {
                throw new BizException($"无效的工单状态 '{query.Status}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var status = MesWorkOrderStatuses.Normalize(query.Status);
            q = q.Where(x => x.Status == status);
        }

        if (query.MaterialId is > 0)
        {
            var mid = query.MaterialId.Value;
            q = q.Where(x => x.MaterialId == mid);
        }

        if (query.WorkCenterId is > 0)
        {
            var wcId = query.WorkCenterId.Value;
            q = q.Where(x => x.WorkCenterId == wcId);
        }

        if (!string.IsNullOrWhiteSpace(query.SourcePage))
        {
            var sp = query.SourcePage.Trim();
            q = q.Where(x => x.SourcePage == sp);
        }

        if (query.SourceId is > 0)
        {
            var sid = query.SourceId.Value;
            q = q.Where(x => x.SourceId == sid);
        }

        RefAsync<int> total = 0;
        var rows = await q
            .OrderBy(x => x.Priority)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapListItemDtosAsync(tenantId, rows, ct);
        return new PagedResult<WorkOrderListItemDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<WorkOrderDetailDto> GetWorkOrderByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        return await BuildDetailDtoAsync(tenantId, wo, ct);
    }

    public async Task<WorkOrderDetailDto> CreateWorkOrderAsync(CreateWorkOrderRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        return await CreateWorkOrderCoreAsync(
            tenantId,
            request,
            sourcePage: null,
            sourceId: null,
            sourceLineId: null,
            sourceNo: null,
            createDocLink: false,
            ct);
    }

    public async Task<WorkOrderDetailDto> CreateFromSalesOrderAsync(
        CreateWorkOrderFromSalesOrderRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.SalesOrderId <= 0 || request.SalesOrderLineId <= 0)
        {
            throw new BizException("销售订单与订单行 ID 不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var header = await db.Queryable<WmsSalOrderHeader>()
            .Where(h => h.Id == request.SalesOrderId && h.TenantId == tenantId && !h.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("销售订单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (header.DocStatus != DocStatuses.Audited)
        {
            throw new BizException("只有已审核的销售订单才能下推生产工单", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var line = await db.Queryable<WmsSalOrderLine>()
            .Where(l => l.Id == request.SalesOrderLineId && l.HeaderId == header.Id && l.TenantId == tenantId && !l.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("销售订单明细行不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var existingPlanned = await db.Queryable<MesWorkOrder>()
            .Where(w => w.TenantId == tenantId
                        && !w.IsDeleted
                        && w.SourcePage == SalesDocTypes.Order
                        && w.SourceId == header.Id
                        && w.SourceLineId == line.Id
                        && w.Status != MesWorkOrderStatuses.Cancelled)
            .Select(w => w.PlanQty)
            .ToListAsync(ct);

        var alreadyPlanned = existingPlanned.Sum();
        var remainingQty = Math.Max(0m, line.Qty - alreadyPlanned);
        if (remainingQty <= 0m)
        {
            throw new BizException("该销售订单行已全部下推工单，无剩余可排产数量", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var planQty = request.PlanQty ?? remainingQty;
        if (planQty <= 0m)
        {
            throw new BizException("下推计划数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (planQty > remainingQty)
        {
            throw new BizException(
                $"下推数量 {planQty:0.####} 超出销售订单行剩余可排产数量 {remainingQty:0.####}",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var createReq = new CreateWorkOrderRequest
        {
            OrgId = header.OrgId > 0 ? header.OrgId : null,
            MaterialId = line.MaterialId,
            UomId = line.UomId is > 0 ? line.UomId : null,
            PlanQty = planQty,
            BomId = request.BomId,
            RoutingId = request.RoutingId,
            WorkCenterId = request.WorkCenterId,
            LineSideWarehouseId = request.LineSideWarehouseId,
            Priority = request.Priority,
            PlanStartDate = request.PlanStartDate,
            PlanEndDate = request.PlanEndDate ?? line.DeliveryDate ?? header.DeliveryDate,
            Remark = request.Remark ?? $"由销售订单 {header.DocNo} 下推生成"
        };

        return await CreateWorkOrderCoreAsync(
            tenantId,
            createReq,
            sourcePage: SalesDocTypes.Order,
            sourceId: header.Id,
            sourceLineId: line.Id,
            sourceNo: header.DocNo,
            createDocLink: true,
            ct);
    }

    public async Task<WorkOrderDetailDto> UpdateWorkOrderAsync(
        long id,
        UpdateWorkOrderRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Draft)
        {
            throw new BizException("仅草稿状态的工单允许编辑", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.PlanQty <= 0m)
        {
            throw new BizException("计划数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var priority = ResolvePriority(request.Priority ?? wo.Priority);
        ValidatePlanDates(request.PlanStartDate, request.PlanEndDate);

        var (workCenterId, lineSideWarehouseId) = await ResolveWorkCenterAndWarehouseAsync(
            tenantId,
            request.WorkCenterId,
            request.LineSideWarehouseId,
            ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var (bom, routing) = await ResolveBomAndRoutingAsync(
            wo.MaterialId,
            request.BomId,
            request.RoutingId,
            request.PlanStartDate ?? now,
            requireAtLeastOne: false,
            ct);

        var materials = BuildMaterialSnapshots(tenantId, wo.Id, request.PlanQty, bom, now, userId);
        var operations = BuildOperationSnapshots(tenantId, wo.Id, request.PlanQty, workCenterId, routing, now, userId);

        wo.PlanQty = Math.Round(request.PlanQty, 6, MidpointRounding.AwayFromZero);
        wo.BomId = bom?.Id;
        wo.BomVersion = bom?.BomVersion;
        wo.RoutingId = routing?.Id;
        wo.RoutingVersion = routing?.RoutingVersion;
        wo.WorkCenterId = workCenterId;
        wo.LineSideWarehouseId = lineSideWarehouseId;
        wo.Priority = priority;
        wo.PlanStartDate = request.PlanStartDate?.Date;
        wo.PlanEndDate = request.PlanEndDate?.Date;
        wo.Remark = NormalizeOptional(request.Remark);
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(wo)
                .UpdateColumns(x => new
                {
                    x.PlanQty,
                    x.BomId,
                    x.BomVersion,
                    x.RoutingId,
                    x.RoutingVersion,
                    x.WorkCenterId,
                    x.LineSideWarehouseId,
                    x.Priority,
                    x.PlanStartDate,
                    x.PlanEndDate,
                    x.Remark,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await db.Deleteable<MesWorkOrderMaterial>()
                .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id)
                .ExecuteCommandAsync(ct);

            await db.Deleteable<MesWorkOrderOperation>()
                .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id)
                .ExecuteCommandAsync(ct);

            if (materials.Count > 0)
            {
                await db.Insertable(materials).ExecuteCommandAsync(ct);
            }

            if (operations.Count > 0)
            {
                await db.Insertable(operations).ExecuteCommandAsync(ct);
            }

            if (wo.SourcePage == SalesDocTypes.Order && wo.SourceLineId is > 0 && db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => new LcDocLink { Qty = Math.Round(wo.PlanQty, 4, MidpointRounding.AwayFromZero), UpdatedAt = now })
                    .Where(l => l.TenantId == tenantId && l.ToPage == "mes_work_order" && l.ToId == wo.Id && l.IsActive && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task DeleteWorkOrderAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Draft && wo.Status != MesWorkOrderStatuses.Cancelled)
        {
            throw new BizException("仅草稿或已取消状态的工单允许删除", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var userId = currentUser.UserId ?? 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.SoftDeleteByIdAsync<MesWorkOrder>(wo.Id, userId);

            await db.Updateable<MesWorkOrderMaterial>()
                .SetColumns(m => new MesWorkOrderMaterial { IsDeleted = true, UpdatedBy = userId, UpdatedAt = now })
                .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<MesWorkOrderOperation>()
                .SetColumns(o => new MesWorkOrderOperation { IsDeleted = true, UpdatedBy = userId, UpdatedAt = now })
                .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
                .ExecuteCommandAsync(ct);

            await DeactivateDocLinksAsync(tenantId, wo.Id, now, ct);
        });
    }

    public async Task<WorkOrderDetailDto> ReleaseAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Draft)
        {
            throw new BizException($"当前工单状态为 {wo.Status}，仅草稿（Draft）状态允许下达", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var existingMaterials = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var existingOps = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderBy(o => o.StepSeq)
            .ToListAsync(ct);

        List<MesWorkOrderMaterial>? newMaterials = null;
        List<MesWorkOrderOperation>? newOps = null;
        long? bomId = wo.BomId;
        string? bomVersion = wo.BomVersion;
        long? routingId = wo.RoutingId;
        string? routingVersion = wo.RoutingVersion;

        if (existingMaterials.Count == 0 || existingOps.Count == 0)
        {
            var (resolvedBom, resolvedRouting) = await ResolveBomAndRoutingAsync(
                wo.MaterialId,
                existingMaterials.Count == 0 ? wo.BomId : null,
                existingOps.Count == 0 ? wo.RoutingId : null,
                wo.PlanStartDate ?? now,
                requireAtLeastOne: false,
                ct);

            if (existingMaterials.Count == 0 && resolvedBom is not null)
            {
                bomId = resolvedBom.Id;
                bomVersion = resolvedBom.BomVersion;
                newMaterials = BuildMaterialSnapshots(tenantId, wo.Id, wo.PlanQty, resolvedBom, now, userId);
            }

            if (existingOps.Count == 0 && resolvedRouting is not null)
            {
                routingId = resolvedRouting.Id;
                routingVersion = resolvedRouting.RoutingVersion;
                newOps = BuildOperationSnapshots(tenantId, wo.Id, wo.PlanQty, wo.WorkCenterId, resolvedRouting, now, userId);
            }
        }

        var totalMaterials = existingMaterials.Count + (newMaterials?.Count ?? 0);
        var totalOps = existingOps.Count + (newOps?.Count ?? 0);
        if (totalMaterials == 0 && totalOps == 0)
        {
            throw new BizException(
                "工单下达前必须至少固化 BOM 用料快照或工艺路线工序快照",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        wo.BomId = bomId;
        wo.BomVersion = bomVersion;
        wo.RoutingId = routingId;
        wo.RoutingVersion = routingVersion;
        wo.Status = MesWorkOrderStatuses.Released;
        wo.ReleasedBy = userId;
        wo.ReleasedAt = now;
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(wo)
                .UpdateColumns(x => new
                {
                    x.BomId,
                    x.BomVersion,
                    x.RoutingId,
                    x.RoutingVersion,
                    x.Status,
                    x.ReleasedBy,
                    x.ReleasedAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            if (newMaterials is { Count: > 0 })
            {
                await db.Insertable(newMaterials).ExecuteCommandAsync(ct);
            }

            if (newOps is { Count: > 0 })
            {
                await db.Insertable(newOps).ExecuteCommandAsync(ct);
            }
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderDetailDto> PauseAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Released && wo.Status != MesWorkOrderStatuses.InProgress)
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，仅已下达（Released）或生产中（InProgress）状态允许暂停",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        wo.Status = MesWorkOrderStatuses.Paused;
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(wo)
                .UpdateColumns(x => new { x.Status, x.Version, x.UpdatedBy, x.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await db.Updateable<MesWorkOrderOperation>()
                .SetColumns(o => new MesWorkOrderOperation { Status = MesWorkOrderOperationStatuses.Paused, UpdatedBy = userId, UpdatedAt = now })
                .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted && o.Status == MesWorkOrderOperationStatuses.InProgress)
                .ExecuteCommandAsync(ct);
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderDetailDto> ResumeAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Paused)
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，仅已暂停（Paused）状态允许恢复",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .ToListAsync(ct);

        var mats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .ToListAsync(ct);

        var hasStarted = wo.ActualStartAt.HasValue
            || ops.Any(o => o.InQty > 0m || o.GoodQty > 0m || o.NgQty > 0m || o.ScrapQty > 0m || o.Status is MesWorkOrderOperationStatuses.InProgress or MesWorkOrderOperationStatuses.Paused or MesWorkOrderOperationStatuses.Completed)
            || mats.Any(m => m.IssuedQty > 0m || m.BackflushQty > 0m);

        wo.Status = hasStarted ? MesWorkOrderStatuses.InProgress : MesWorkOrderStatuses.Released;
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(wo)
                .UpdateColumns(x => new { x.Status, x.Version, x.UpdatedBy, x.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await db.Updateable<MesWorkOrderOperation>()
                .SetColumns(o => new MesWorkOrderOperation { Status = MesWorkOrderOperationStatuses.InProgress, UpdatedBy = userId, UpdatedAt = now })
                .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted && o.Status == MesWorkOrderOperationStatuses.Paused)
                .ExecuteCommandAsync(ct);
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderDetailDto> CloseAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Paused or MesWorkOrderStatuses.Completed))
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，不允许直接关闭",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        wo.Status = MesWorkOrderStatuses.Closed;
        wo.ClosedBy = userId;
        wo.ClosedAt = now;
        wo.ActualEndAt ??= now;
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await db.Updateable(wo)
            .UpdateColumns(x => new
            {
                x.Status,
                x.ClosedBy,
                x.ClosedAt,
                x.ActualEndAt,
                x.Version,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderDetailDto> ReopenAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Closed)
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，仅已关闭（Closed）状态的工单允许重开",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        if (wo.PlanQty > 0m && wo.CompletedQty >= wo.PlanQty)
        {
            wo.Status = MesWorkOrderStatuses.Completed;
            wo.ActualEndAt ??= now;
        }
        else
        {
            var ops = await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
                .ToListAsync(ct);

            var mats = await db.Queryable<MesWorkOrderMaterial>()
                .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
                .ToListAsync(ct);

            var hasProgress = wo.GoodQty > 0m
                || wo.CompletedQty > 0m
                || ops.Any(o => o.InQty > 0m || o.GoodQty > 0m || o.NgQty > 0m || o.ScrapQty > 0m
                                || o.Status is MesWorkOrderOperationStatuses.InProgress or MesWorkOrderOperationStatuses.Paused or MesWorkOrderOperationStatuses.Completed)
                || mats.Any(m => m.IssuedQty > 0m || m.BackflushQty > 0m);

            wo.Status = hasProgress ? MesWorkOrderStatuses.InProgress : MesWorkOrderStatuses.Released;
            wo.ActualEndAt = null;
        }

        wo.ClosedBy = null;
        wo.ClosedAt = null;
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await db.Updateable(wo)
            .UpdateColumns(x => new
            {
                x.Status,
                x.ClosedBy,
                x.ClosedAt,
                x.ActualEndAt,
                x.Version,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderDetailDto> CancelAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (wo.Status != MesWorkOrderStatuses.Draft && wo.Status != MesWorkOrderStatuses.Released)
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，仅草稿（Draft）或未执行的已下达（Released）工单允许取消",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var mats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .ToListAsync(ct);

        if (mats.Any(m => m.IssuedQty > 0m || m.BackflushQty > 0m || m.ReturnedQty > 0m))
        {
            throw new BizException(
                "工单已发生领料或倒扣记录，禁止直接取消，请先退料或走关闭流程",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .ToListAsync(ct);

        if (wo.CompletedQty > 0m || wo.GoodQty > 0m || wo.NgQty > 0m || wo.ScrapQty > 0m
            || ops.Any(o => o.InQty > 0m || o.GoodQty > 0m || o.NgQty > 0m || o.ScrapQty > 0m))
        {
            throw new BizException(
                "工单已发生报工记录，禁止取消，请先冲回或走关闭流程",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        wo.Status = MesWorkOrderStatuses.Cancelled;
        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(wo)
                .UpdateColumns(x => new { x.Status, x.Version, x.UpdatedBy, x.UpdatedAt })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);

            await DeactivateDocLinksAsync(tenantId, wo.Id, now, ct);
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderKitCheckDto> CheckKitAsync(long id, long? warehouseId = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, id, ct);
        if (warehouseId is > 0)
        {
            var whExists = await db.Queryable<MdWarehouse>()
                .AnyAsync(w => w.Id == warehouseId.Value && w.TenantId == tenantId && !w.IsDeleted, ct);
            if (!whExists)
            {
                throw new BizException("指定的检查仓库不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
            }
        }

        var mats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);

        var matIds = mats.Select(m => m.MaterialId).Distinct().ToList();
        var uomIds = mats.Select(m => m.UomId).Where(u => u > 0).Distinct().ToList();

        var materialMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
                .ToDictionary(m => m.Id)
            : new Dictionary<long, MdMaterial>();

        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        var availableByMat = new Dictionary<long, decimal>();
        if (matIds.Count > 0)
        {
            var balQuery = db.Queryable<InvBalance>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && matIds.Contains(b.MaterialId));

            if (warehouseId is > 0)
            {
                var whId = warehouseId.Value;
                balQuery = balQuery.Where(b => b.WarehouseId == whId);
            }

            var balances = await balQuery.ToListAsync(ct);
            foreach (var grp in balances.GroupBy(b => b.MaterialId))
            {
                var available = Math.Max(0m, grp.Sum(b => b.OnHand - b.Locked - b.Reserved));
                availableByMat[grp.Key] = available;
            }
        }

        // 若同一工单存在多行相同子件物料，按行号顺序逐行分配可用量，避免多行重复乐观高估可用量
        var remainingPool = new Dictionary<long, decimal>(availableByMat);
        var checkLines = new List<KitCheckLineDto>(mats.Count);

        foreach (var line in mats)
        {
            var stillRequired = Math.Max(0m, line.RequiredQty - line.IssuedQty + line.ReturnedQty);
            var available = remainingPool.TryGetValue(line.MaterialId, out var poolVal) ? poolVal : 0m;
            var allocated = Math.Min(available, stillRequired);
            remainingPool[line.MaterialId] = Math.Max(0m, available - allocated);

            var shortage = Math.Max(0m, stillRequired - available);
            var isKitted = shortage <= 0m;
            var kitRate = stillRequired <= 0m
                ? 1m
                : Math.Min(1m, Math.Round(available / stillRequired, 4, MidpointRounding.AwayFromZero));

            materialMap.TryGetValue(line.MaterialId, out var mat);
            uomMap.TryGetValue(line.UomId, out var uom);

            checkLines.Add(new KitCheckLineDto
            {
                WorkOrderMaterialId = line.Id,
                LineNo = line.LineNo,
                MaterialId = line.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                UomId = line.UomId,
                UomCode = uom?.Code ?? string.Empty,
                UomName = uom?.Name ?? string.Empty,
                RequiredQty = line.RequiredQty,
                IssuedQty = line.IssuedQty,
                ReturnedQty = line.ReturnedQty,
                StillRequiredQty = stillRequired,
                AvailableQty = available,
                ShortageQty = shortage,
                IsKitted = isKitted,
                KitRate = kitRate,
                IssueMode = line.IssueMode
            });
        }

        var totalStillRequired = checkLines.Sum(l => l.StillRequiredQty);
        var totalCovered = checkLines.Sum(l => Math.Min(l.StillRequiredQty, l.AvailableQty));
        var overallKitRate = totalStillRequired <= 0m
            ? 1m
            : Math.Min(1m, Math.Round(totalCovered / totalStillRequired, 4, MidpointRounding.AwayFromZero));

        return new WorkOrderKitCheckDto
        {
            WorkOrderId = wo.Id,
            WoNo = wo.WoNo,
            WarehouseId = warehouseId is > 0 ? warehouseId.Value : null,
            IsAllKitted = checkLines.All(l => l.IsKitted),
            OverallKitRate = overallKitRate,
            TotalLines = checkLines.Count,
            KittedLines = checkLines.Count(l => l.IsKitted),
            ShortageLines = checkLines.Count(l => !l.IsKitted),
            CheckedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Lines = checkLines
        };
    }

    public async Task<IReadOnlyList<SalesOrderPushCandidateDto>> GetSalesOrderCandidatesAsync(
        string? keyword = null,
        CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var headersQuery = db.Queryable<WmsSalOrderHeader>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.DocStatus == DocStatuses.Audited);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            headersQuery = headersQuery.Where(h => h.DocNo.Contains(kw));
        }

        var headers = await headersQuery.OrderByDescending(h => h.Id).Take(50).ToListAsync(ct);
        if (headers.Count == 0)
            return [];

        var headerMap = headers.ToDictionary(h => h.Id);
        var headerIds = headers.Select(h => h.Id).ToList();

        var lines = await db.Queryable<WmsSalOrderLine>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && headerIds.Contains(l.HeaderId))
            .OrderBy(l => l.HeaderId)
            .OrderBy(l => l.Sort)
            .ToListAsync(ct);

        if (lines.Count == 0)
            return [];

        var lineIds = lines.Select(l => l.Id).ToList();
        var existingWos = await db.Queryable<MesWorkOrder>()
            .Where(w => w.TenantId == tenantId
                        && !w.IsDeleted
                        && w.SourcePage == SalesDocTypes.Order
                        && w.SourceLineId != null
                        && lineIds.Contains(w.SourceLineId.Value)
                        && w.Status != MesWorkOrderStatuses.Cancelled)
            .ToListAsync(ct);

        var plannedByLine = existingWos
            .GroupBy(w => w.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.PlanQty));

        var matIds = lines.Select(l => l.MaterialId).Distinct().ToList();
        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomIds = lines.Where(l => l.UomId is > 0).Select(l => l.UomId!.Value)
            .Concat(matMap.Values.Select(m => m.StockUomId))
            .Distinct()
            .ToList();
        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        var result = new List<SalesOrderPushCandidateDto>();
        foreach (var line in lines)
        {
            if (!headerMap.TryGetValue(line.HeaderId, out var hdr))
                continue;

            var planned = plannedByLine.GetValueOrDefault(line.Id, 0m);
            var remaining = Math.Max(0m, line.Qty - planned);
            if (remaining <= 0m)
                continue;

            matMap.TryGetValue(line.MaterialId, out var mat);
            var effectiveUomId = line.UomId is > 0 ? line.UomId.Value : (mat?.StockUomId ?? 0);
            uomMap.TryGetValue(effectiveUomId, out var uom);

            result.Add(new SalesOrderPushCandidateDto
            {
                SalesOrderId = hdr.Id,
                DocNo = hdr.DocNo,
                SalesOrderLineId = line.Id,
                MaterialId = line.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                UomId = effectiveUomId,
                UomName = uom?.Name ?? string.Empty,
                OrderQty = line.Qty,
                PlannedQty = planned,
                RemainingQty = remaining,
                DeliveryDate = line.DeliveryDate ?? hdr.DeliveryDate
            });
        }

        return result;
    }

    public async Task<WorkOrderDetailDto> ApplyOperationReportAsync(
        ApplyOperationReportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, request.WorkOrderId, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Completed))
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，不允许工序报工或冲回",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var ops = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderBy(o => o.StepSeq)
            .ToListAsync(ct);

        if (ops.Count == 0)
        {
            throw new BizException("工单没有工序明细，无法回写工序报工数量", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var targetOp = request.WorkOrderOperationId is > 0
            ? ops.FirstOrDefault(o => o.Id == request.WorkOrderOperationId.Value)
            : request.StepSeq is > 0
                ? ops.FirstOrDefault(o => o.StepSeq == request.StepSeq.Value)
                : null;

        if (targetOp is null)
        {
            throw new BizException("未找到指定的工单工序", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        if (targetOp.Status == MesWorkOrderOperationStatuses.Paused)
        {
            throw new BizException("已暂停的工序不允许报工", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var nextInQty = targetOp.InQty + request.InQtyDelta;
        var nextGoodQty = targetOp.GoodQty + request.GoodQtyDelta;
        var nextNgQty = targetOp.NgQty + request.NgQtyDelta;
        var nextScrapQty = targetOp.ScrapQty + request.ScrapQtyDelta;

        if (nextInQty < 0m || nextGoodQty < 0m || nextNgQty < 0m || nextScrapQty < 0m)
        {
            throw new BizException("工序报工或冲回后数量不能为负数（违反守恒约束）", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var totalProcessed = nextGoodQty + nextNgQty + nextScrapQty;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        targetOp.InQty = nextInQty;
        targetOp.GoodQty = nextGoodQty;
        targetOp.NgQty = nextNgQty;
        targetOp.ScrapQty = nextScrapQty;
        targetOp.Status = totalProcessed >= targetOp.PlanQty && targetOp.PlanQty > 0m
            ? MesWorkOrderOperationStatuses.Completed
            : (totalProcessed > 0m || nextInQty > 0m)
                ? MesWorkOrderOperationStatuses.InProgress
                : MesWorkOrderOperationStatuses.Pending;
        targetOp.UpdatedBy = userId;
        targetOp.UpdatedAt = now;

        // 汇总整单数量：末道工序良品数作为工单良品/完工数，不良与报废跨工序累加
        var finalOp = ops.OrderByDescending(o => o.StepSeq).First();
        var totalGood = finalOp.GoodQty;
        var totalNg = ops.Sum(o => o.NgQty);
        var totalScrap = ops.Sum(o => o.ScrapQty);
        var anyProgress = ops.Any(o => o.InQty > 0m || o.GoodQty > 0m || o.NgQty > 0m || o.ScrapQty > 0m);
        var allOpsCompleted = ops.All(o => o.Status == MesWorkOrderOperationStatuses.Completed);

        wo.GoodQty = totalGood;
        wo.CompletedQty = totalGood;
        wo.NgQty = totalNg;
        wo.ScrapQty = totalScrap;

        if (allOpsCompleted || (wo.PlanQty > 0m && totalGood >= wo.PlanQty))
        {
            wo.Status = MesWorkOrderStatuses.Completed;
            wo.ActualStartAt ??= now;
            wo.ActualEndAt = now;
        }
        else if (anyProgress)
        {
            wo.Status = MesWorkOrderStatuses.InProgress;
            wo.ActualStartAt ??= now;
            wo.ActualEndAt = null;
        }
        else
        {
            wo.Status = MesWorkOrderStatuses.Released;
            wo.ActualEndAt = null;
        }

        wo.Version += 1;
        wo.UpdatedBy = userId;
        wo.UpdatedAt = now;

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(targetOp)
                .UpdateColumns(o => new
                {
                    o.InQty,
                    o.GoodQty,
                    o.NgQty,
                    o.ScrapQty,
                    o.Status,
                    o.UpdatedBy,
                    o.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            await db.Updateable(wo)
                .UpdateColumns(x => new
                {
                    x.CompletedQty,
                    x.GoodQty,
                    x.NgQty,
                    x.ScrapQty,
                    x.Status,
                    x.ActualStartAt,
                    x.ActualEndAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    public async Task<WorkOrderDetailDto> ApplyMaterialIssueAsync(
        ApplyMaterialIssueRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, request.WorkOrderId, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Completed))
        {
            throw new BizException(
                $"当前工单状态为 {wo.Status}，不允许更新领退料/倒扣数量",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var mats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var targetMat = request.WorkOrderMaterialId is > 0
            ? mats.FirstOrDefault(m => m.Id == request.WorkOrderMaterialId.Value)
            : request.MaterialId is > 0
                ? mats.FirstOrDefault(m => m.MaterialId == request.MaterialId.Value)
                : null;

        if (targetMat is null)
        {
            throw new BizException("未找到指定的工单用料行", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var nextIssued = targetMat.IssuedQty + request.IssuedQtyDelta;
        var nextReturned = targetMat.ReturnedQty + request.ReturnedQtyDelta;
        var nextBackflush = targetMat.BackflushQty + request.BackflushQtyDelta;

        if (nextIssued < 0m || nextReturned < 0m || nextBackflush < 0m)
        {
            throw new BizException("工单用料发退料或倒扣数量不能为负数", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (nextReturned > nextIssued + nextBackflush)
        {
            throw new BizException("工单退料数量不能超过累计已领料与倒扣数量之和", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        targetMat.IssuedQty = nextIssued;
        targetMat.ReturnedQty = nextReturned;
        targetMat.BackflushQty = nextBackflush;
        targetMat.UpdatedBy = userId;
        targetMat.UpdatedAt = now;

        var shouldStartWo = wo.Status == MesWorkOrderStatuses.Released && (nextIssued > 0m || nextBackflush > 0m);

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Updateable(targetMat)
                .UpdateColumns(m => new
                {
                    m.IssuedQty,
                    m.ReturnedQty,
                    m.BackflushQty,
                    m.UpdatedBy,
                    m.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            if (shouldStartWo)
            {
                wo.Status = MesWorkOrderStatuses.InProgress;
                wo.ActualStartAt ??= now;
                wo.Version += 1;
                wo.UpdatedBy = userId;
                wo.UpdatedAt = now;
                await db.Updateable(wo)
                    .UpdateColumns(x => new { x.Status, x.ActualStartAt, x.Version, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        });

        return await GetWorkOrderByIdAsync(wo.Id, ct);
    }

    // ==================== 内部核心与辅助方法 ====================

    private async Task<WorkOrderDetailDto> CreateWorkOrderCoreAsync(
        long tenantId,
        CreateWorkOrderRequest request,
        string? sourcePage,
        long? sourceId,
        long? sourceLineId,
        string? sourceNo,
        bool createDocLink,
        CancellationToken ct)
    {
        if (request.MaterialId <= 0)
        {
            throw new BizException("成品/半成品物料不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.PlanQty <= 0m)
        {
            throw new BizException("计划数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == request.MaterialId && m.TenantId == tenantId && !m.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("指定的生产物料不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (material.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"物料 '{material.Code}' 已停用，不能创建工单", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var uomId = request.UomId is > 0 ? request.UomId.Value : material.StockUomId;
        var uomExists = await db.Queryable<MdUom>()
            .AnyAsync(u => u.Id == uomId && u.TenantId == tenantId && !u.IsDeleted, ct);
        if (!uomExists)
        {
            throw new BizException("指定的计量单位不存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var priority = ResolvePriority(request.Priority ?? 50);
        ValidatePlanDates(request.PlanStartDate, request.PlanEndDate);

        var (workCenterId, lineSideWarehouseId) = await ResolveWorkCenterAndWarehouseAsync(
            tenantId,
            request.WorkCenterId,
            request.LineSideWarehouseId,
            ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var (bom, routing) = await ResolveBomAndRoutingAsync(
            material.Id,
            request.BomId,
            request.RoutingId,
            request.PlanStartDate ?? now,
            requireAtLeastOne: request.ReleaseImmediately,
            ct);

        string woNo;
        if (!string.IsNullOrWhiteSpace(request.WoNo))
        {
            woNo = request.WoNo.Trim();
            if (woNo.Length > 64)
            {
                throw new BizException("工单号长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var dup = await db.Queryable<MesWorkOrder>()
                .AnyAsync(w => w.TenantId == tenantId && !w.IsDeleted && w.WoNo == woNo, ct);
            if (dup)
            {
                throw new BizException($"工单号 '{woNo}' 已存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        else
        {
            woNo = await serialNumberGenerator.NextAsync(
                tenantId,
                MesWorkOrderNumberRules.WorkOrder,
                async (candidate, token) => await db.Queryable<MesWorkOrder>()
                    .AnyAsync(w => w.TenantId == tenantId && !w.IsDeleted && w.WoNo == candidate, token),
                MesWorkOrderNumberRules.DefaultPattern,
                ct);
        }

        var woId = SnowFlakeSingle.Instance.NextId();
        var planQty = Math.Round(request.PlanQty, 6, MidpointRounding.AwayFromZero);

        var wo = new MesWorkOrder
        {
            Id = woId,
            TenantId = tenantId,
            OrgId = request.OrgId is > 0 ? request.OrgId.Value : (currentUser.OrgId ?? 0),
            WoNo = woNo,
            MaterialId = material.Id,
            UomId = uomId,
            PlanQty = planQty,
            CompletedQty = 0m,
            GoodQty = 0m,
            NgQty = 0m,
            ScrapQty = 0m,
            BomId = bom?.Id,
            BomVersion = bom?.BomVersion,
            RoutingId = routing?.Id,
            RoutingVersion = routing?.RoutingVersion,
            WorkCenterId = workCenterId,
            LineSideWarehouseId = lineSideWarehouseId,
            SourcePage = sourcePage,
            SourceId = sourceId,
            SourceLineId = sourceLineId,
            SourceNo = sourceNo,
            Priority = priority,
            PlanStartDate = request.PlanStartDate?.Date,
            PlanEndDate = request.PlanEndDate?.Date,
            Status = request.ReleaseImmediately ? MesWorkOrderStatuses.Released : MesWorkOrderStatuses.Draft,
            ReleasedBy = request.ReleaseImmediately ? userId : null,
            ReleasedAt = request.ReleaseImmediately ? now : null,
            Remark = NormalizeOptional(request.Remark),
            Version = 1,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };

        var materials = BuildMaterialSnapshots(tenantId, woId, planQty, bom, now, userId);
        var operations = BuildOperationSnapshots(tenantId, woId, planQty, workCenterId, routing, now, userId);

        if (request.ReleaseImmediately && materials.Count == 0 && operations.Count == 0)
        {
            throw new BizException(
                "工单下达前必须至少固化 BOM 用料快照或工艺路线工序快照",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        await ExecuteInTransactionAsync(async () =>
        {
            await db.Insertable(wo).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (materials.Count > 0)
            {
                await db.Insertable(materials).ExecuteCommandAsync(ct);
            }

            if (operations.Count > 0)
            {
                await db.Insertable(operations).ExecuteCommandAsync(ct);
            }

            if (createDocLink && sourcePage is not null && sourceId is > 0 && db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            {
                await db.Insertable(new LcDocLink
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    FromPage = sourcePage,
                    FromId = sourceId.Value,
                    FromLineId = sourceLineId,
                    ToPage = "mes_work_order",
                    ToId = woId,
                    ToLineId = null,
                    Qty = Math.Round(planQty, 4, MidpointRounding.AwayFromZero),
                    RuleCode = "sal_order_to_mes_wo",
                    Action = "pull",
                    IsActive = true,
                    IsSuperseded = false,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                }).ExecuteCommandAsync(ct);
            }
        });

        return await GetWorkOrderByIdAsync(woId, ct);
    }

    private async Task<(BomDetailDto? Bom, RoutingDetailDto? Routing)> ResolveBomAndRoutingAsync(
        long materialId,
        long? explicitBomId,
        long? explicitRoutingId,
        DateTime asOfDate,
        bool requireAtLeastOne,
        CancellationToken ct)
    {
        BomDetailDto? bom = null;
        if (explicitBomId is > 0)
        {
            bom = await bomService.GetByIdAsync(explicitBomId.Value, ct);
            if (bom.ParentMaterialId != materialId)
            {
                throw new BizException("指定 BOM 的父件物料与工单物料不一致", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (bom.DocStatus != MesMasterDocStatus.Audited)
            {
                throw new BizException($"指定 BOM 版本 '{bom.BomVersion}' 尚未审核，不能用于工单快照", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        else
        {
            var effectiveBom = await bomService.GetEffectiveBomAsync(materialId, asOfDate, ct);
            if (effectiveBom is not null && effectiveBom.DocStatus == MesMasterDocStatus.Audited)
            {
                bom = effectiveBom;
            }
        }

        RoutingDetailDto? routing = null;
        if (explicitRoutingId is > 0)
        {
            routing = await routingService.GetByIdAsync(explicitRoutingId.Value, ct);
            if (routing.MaterialId is > 0 && routing.MaterialId.Value != materialId)
            {
                throw new BizException("指定工艺路线的物料与工单物料不一致", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (routing.DocStatus != MesMasterDocStatus.Audited)
            {
                throw new BizException($"指定工艺路线 '{routing.Code}' ({routing.RoutingVersion}) 尚未审核，不能用于工单快照", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        else
        {
            var effectiveRouting = await routingService.GetEffectiveRoutingAsync(materialId, asOfDate, ct);
            if (effectiveRouting is not null && effectiveRouting.DocStatus == MesMasterDocStatus.Audited)
            {
                routing = effectiveRouting;
            }
        }

        if (requireAtLeastOne && (bom is null || bom.Lines.Count == 0) && (routing is null || routing.Steps.Count == 0))
        {
            throw new BizException(
                "未找到已审核的生效 BOM 或工艺路线，无法直接下达工单",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        return (bom, routing);
    }

    private static List<MesWorkOrderMaterial> BuildMaterialSnapshots(
        long tenantId,
        long workOrderId,
        decimal planQty,
        BomDetailDto? bom,
        DateTime now,
        long userId)
    {
        if (bom is null || bom.Lines.Count == 0)
            return [];

        var result = new List<MesWorkOrderMaterial>(bom.Lines.Count);
        for (var i = 0; i < bom.Lines.Count; i++)
        {
            var line = bom.Lines[i];
            var requiredQty = Math.Round(planQty * line.Qty * (1m + line.ScrapRate), 6, MidpointRounding.AwayFromZero);

            string? subsJson = null;
            if (line.Substitutes is { Count: > 0 })
            {
                var subsPayload = line.Substitutes.Select(s => new WorkOrderSubstituteSnapshotDto
                {
                    SubstituteMaterialId = s.SubstituteMaterialId,
                    SubstituteMaterialCode = s.SubstituteMaterialCode,
                    SubstituteMaterialName = s.SubstituteMaterialName,
                    Priority = s.Priority,
                    Ratio = s.Ratio,
                    EffectiveFrom = s.EffectiveFrom,
                    EffectiveTo = s.EffectiveTo
                }).ToList();
                subsJson = JsonSerializer.Serialize(subsPayload, AdminJsonOptions.Default);
            }

            result.Add(new MesWorkOrderMaterial
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WorkOrderId = workOrderId,
                LineNo = (i + 1) * 10,
                MaterialId = line.ChildMaterialId,
                UomId = line.UomId,
                UnitQty = line.Qty,
                ScrapRate = line.ScrapRate,
                RequiredQty = requiredQty,
                IssuedQty = 0m,
                ReturnedQty = 0m,
                BackflushQty = 0m,
                IssueMode = string.IsNullOrWhiteSpace(line.IssueMode) ? BomIssueModes.Pick : line.IssueMode,
                SubstitutesJson = subsJson,
                SnapshotBomLineId = line.LineId,
                Remark = line.Remark,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            });
        }

        return result;
    }

    private static List<MesWorkOrderOperation> BuildOperationSnapshots(
        long tenantId,
        long workOrderId,
        decimal planQty,
        long? defaultWorkCenterId,
        RoutingDetailDto? routing,
        DateTime now,
        long userId)
    {
        if (routing is null || routing.Steps.Count == 0)
            return [];

        return routing.Steps
            .OrderBy(s => s.Seq)
            .ThenBy(s => s.Sort)
            .Select(step => new MesWorkOrderOperation
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                WorkOrderId = workOrderId,
                StepSeq = step.Seq,
                OperationId = step.OperationId,
                OperationCode = step.OperationCode,
                OperationName = step.OperationName,
                WorkCenterId = step.WorkCenterId ?? defaultWorkCenterId,
                NeedReport = step.IsReport,
                NeedQc = step.IsInspect,
                QcCheckpointType = string.IsNullOrWhiteSpace(step.QcCheckpointType) ? QcCheckpointTypes.None : step.QcCheckpointType,
                PredecessorStepSeq = step.PredecessorStepSeq,
                SuccessorStepSeq = step.SuccessorStepSeq,
                SetupMinutes = step.SetupMinutes,
                RunMinutes = step.RunMinutes,
                PlanQty = planQty,
                InQty = 0m,
                GoodQty = 0m,
                NgQty = 0m,
                ScrapQty = 0m,
                Status = MesWorkOrderOperationStatuses.Pending,
                Remark = step.Remark,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now
            })
            .ToList();
    }

    private async Task<(long? WorkCenterId, long? LineSideWarehouseId)> ResolveWorkCenterAndWarehouseAsync(
        long tenantId,
        long? rawWorkCenterId,
        long? rawWarehouseId,
        CancellationToken ct)
    {
        long? wcId = rawWorkCenterId is > 0 ? rawWorkCenterId.Value : null;
        long? whId = rawWarehouseId is > 0 ? rawWarehouseId.Value : null;

        if (wcId.HasValue)
        {
            var wc = await db.Queryable<MesWorkCenter>()
                .Where(w => w.Id == wcId.Value && w.TenantId == tenantId && !w.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的工作中心不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            whId ??= wc.WarehouseId;
        }

        if (whId.HasValue)
        {
            var whExists = await db.Queryable<MdWarehouse>()
                .AnyAsync(w => w.Id == whId.Value && w.TenantId == tenantId && !w.IsDeleted, ct);
            if (!whExists)
            {
                throw new BizException("指定的线边仓不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
            }
        }

        return (wcId, whId);
    }

    private async Task DeactivateDocLinksAsync(long tenantId, long woId, DateTime now, CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            return;

        await db.Updateable<LcDocLink>()
            .SetColumns(l => new LcDocLink { IsActive = false, UpdatedAt = now })
            .Where(l => l.TenantId == tenantId && l.ToPage == "mes_work_order" && l.ToId == woId && l.IsActive && !l.IsDeleted)
            .ExecuteCommandAsync(ct);
    }

    private async Task<MesWorkOrder> RequireWorkOrderAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesWorkOrder>()
               .Where(w => w.Id == id && w.TenantId == tenantId && !w.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private static int ResolvePriority(int value)
    {
        if (value is < 1 or > 999)
            throw new BizException("工单优先级必须在 1 到 999 之间", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        return value;
    }

    private static void ValidatePlanDates(DateTime? start, DateTime? end)
    {
        if (start.HasValue && end.HasValue && end.Value.Date < start.Value.Date)
        {
            throw new BizException("计划完工日期不能早于计划开工日期", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task ExecuteInTransactionAsync(Func<Task> action)
    {
        if (db.Ado.Transaction is not null)
        {
            await action();
            return;
        }

        var result = await db.Ado.UseTranAsync(action);
        if (!result.IsSuccess)
        {
            throw result.ErrorException ?? new InvalidOperationException("事务执行失败");
        }
    }

    private async Task<List<WorkOrderListItemDto>> MapListItemDtosAsync(
        long tenantId,
        IReadOnlyList<MesWorkOrder> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var woIds = rows.Select(r => r.Id).ToList();
        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var uomIds = rows.Select(r => r.UomId).Where(id => id > 0).Distinct().ToList();
        var wcIds = rows.Where(r => r.WorkCenterId is > 0).Select(r => r.WorkCenterId!.Value).Distinct().ToList();
        var whIds = rows.Where(r => r.LineSideWarehouseId is > 0).Select(r => r.LineSideWarehouseId!.Value).Distinct().ToList();

        var materialMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();

        var matCounts = (await db.Queryable<MesWorkOrderMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && woIds.Contains(m.WorkOrderId))
                .Select(m => m.WorkOrderId)
                .ToListAsync(ct))
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        var opCounts = (await db.Queryable<MesWorkOrderOperation>()
                .Where(o => o.TenantId == tenantId && !o.IsDeleted && woIds.Contains(o.WorkOrderId))
                .Select(o => o.WorkOrderId)
                .ToListAsync(ct))
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());

        var receiptedQtyMap = db.DbMaintenance.IsAnyTable("mes_completion_receipt", false)
            ? (await db.Queryable<MesCompletionReceipt>()
                    .Where(r => r.TenantId == tenantId
                                && !r.IsDeleted
                                && woIds.Contains(r.WorkOrderId)
                                && r.DocStatus == MesCompletionDocStatuses.Audited)
                    .Select(r => new { r.WorkOrderId, r.Qty })
                    .ToListAsync(ct))
                .GroupBy(r => r.WorkOrderId)
                .ToDictionary(g => g.Key, g => Math.Round(g.Sum(x => x.Qty), 6, MidpointRounding.AwayFromZero))
            : new Dictionary<long, decimal>();

        return rows.Select(wo =>
        {
            materialMap.TryGetValue(wo.MaterialId, out var mat);
            uomMap.TryGetValue(wo.UomId, out var uom);
            var wc = wo.WorkCenterId.HasValue && wcMap.TryGetValue(wo.WorkCenterId.Value, out var w) ? w : null;
            var wh = wo.LineSideWarehouseId.HasValue && whMap.TryGetValue(wo.LineSideWarehouseId.Value, out var whEntity) ? whEntity : null;

            return new WorkOrderListItemDto
            {
                Id = wo.Id,
                OrgId = wo.OrgId,
                WoNo = wo.WoNo,
                MaterialId = wo.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                UomId = wo.UomId,
                UomCode = uom?.Code ?? string.Empty,
                UomName = uom?.Name ?? string.Empty,
                PlanQty = wo.PlanQty,
                CompletedQty = wo.CompletedQty,
                ReceiptedQty = receiptedQtyMap.GetValueOrDefault(wo.Id, 0m),
                GoodQty = wo.GoodQty,
                NgQty = wo.NgQty,
                ScrapQty = wo.ScrapQty,
                BomId = wo.BomId,
                BomVersion = wo.BomVersion,
                RoutingId = wo.RoutingId,
                RoutingVersion = wo.RoutingVersion,
                WorkCenterId = wo.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                LineSideWarehouseId = wo.LineSideWarehouseId,
                LineSideWarehouseCode = wh?.Code,
                LineSideWarehouseName = wh?.Name,
                MaterialDefaultWarehouseId = mat?.DefaultWarehouseId,
                MaterialDefaultLocationId = mat?.DefaultLocationId,
                SourcePage = wo.SourcePage,
                SourceId = wo.SourceId,
                SourceLineId = wo.SourceLineId,
                SourceNo = wo.SourceNo,
                Priority = wo.Priority,
                PlanStartDate = wo.PlanStartDate,
                PlanEndDate = wo.PlanEndDate,
                ActualStartAt = wo.ActualStartAt,
                ActualEndAt = wo.ActualEndAt,
                Status = wo.Status,
                ReleasedBy = wo.ReleasedBy,
                ReleasedAt = wo.ReleasedAt,
                ClosedBy = wo.ClosedBy,
                ClosedAt = wo.ClosedAt,
                Remark = wo.Remark,
                MaterialCount = matCounts.GetValueOrDefault(wo.Id, 0),
                OperationCount = opCounts.GetValueOrDefault(wo.Id, 0),
                CreatedAt = wo.CreatedAt,
                UpdatedAt = wo.UpdatedAt
            };
        }).ToList();
    }

    private async Task<WorkOrderDetailDto> BuildDetailDtoAsync(
        long tenantId,
        MesWorkOrder wo,
        CancellationToken ct)
    {
        var rawMaterials = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);

        var rawOps = await db.Queryable<MesWorkOrderOperation>()
            .Where(o => o.TenantId == tenantId && o.WorkOrderId == wo.Id && !o.IsDeleted)
            .OrderBy(o => o.StepSeq)
            .OrderBy(o => o.Id)
            .ToListAsync(ct);

        var matIds = rawMaterials.Select(m => m.MaterialId)
            .Append(wo.MaterialId)
            .Distinct()
            .ToList();

        var uomIds = rawMaterials.Select(m => m.UomId)
            .Append(wo.UomId)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var wcIds = rawOps.Where(o => o.WorkCenterId is > 0).Select(o => o.WorkCenterId!.Value)
            .Concat(wo.WorkCenterId is > 0 ? [wo.WorkCenterId.Value] : [])
            .Distinct()
            .ToList();

        var materialMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        var wcMap = wcIds.Count > 0
            ? (await db.Queryable<MesWorkCenter>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && wcIds.Contains(w.Id))
                .ToListAsync(ct))
                .ToDictionary(w => w.Id)
            : new Dictionary<long, MesWorkCenter>();

        MdWarehouse? wh = wo.LineSideWarehouseId is > 0
            ? await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && w.Id == wo.LineSideWarehouseId.Value)
                .FirstAsync(ct)
            : null;

        materialMap.TryGetValue(wo.MaterialId, out var headerMat);
        uomMap.TryGetValue(wo.UomId, out var headerUom);
        var headerWc = wo.WorkCenterId.HasValue && wcMap.TryGetValue(wo.WorkCenterId.Value, out var w) ? w : null;

        var matDtos = rawMaterials.Select(m =>
        {
            materialMap.TryGetValue(m.MaterialId, out var mat);
            uomMap.TryGetValue(m.UomId, out var uom);
            IReadOnlyList<WorkOrderSubstituteSnapshotDto> subs = [];
            if (!string.IsNullOrWhiteSpace(m.SubstitutesJson))
            {
                try
                {
                    subs = JsonSerializer.Deserialize<List<WorkOrderSubstituteSnapshotDto>>(m.SubstitutesJson, AdminJsonOptions.Default) ?? [];
                }
                catch
                {
                    subs = [];
                }
            }

            return new WorkOrderMaterialDto
            {
                Id = m.Id,
                WorkOrderId = m.WorkOrderId,
                LineNo = m.LineNo,
                MaterialId = m.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                ControlType = mat?.ControlType,
                UomId = m.UomId,
                UomCode = uom?.Code ?? string.Empty,
                UomName = uom?.Name ?? string.Empty,
                UnitQty = m.UnitQty,
                ScrapRate = m.ScrapRate,
                RequiredQty = m.RequiredQty,
                IssuedQty = m.IssuedQty,
                ReturnedQty = m.ReturnedQty,
                BackflushQty = m.BackflushQty,
                StillRequiredQty = Math.Max(0m, m.RequiredQty - m.IssuedQty + m.ReturnedQty),
                IssueMode = m.IssueMode,
                SubstitutesJson = m.SubstitutesJson,
                Substitutes = subs,
                SnapshotBomLineId = m.SnapshotBomLineId,
                Remark = m.Remark
            };
        }).ToList();

        var opDtos = rawOps.Select(o =>
        {
            var wc = o.WorkCenterId.HasValue && wcMap.TryGetValue(o.WorkCenterId.Value, out var opWc) ? opWc : null;
            return new WorkOrderOperationDto
            {
                Id = o.Id,
                WorkOrderId = o.WorkOrderId,
                StepSeq = o.StepSeq,
                OperationId = o.OperationId,
                OperationCode = o.OperationCode,
                OperationName = o.OperationName,
                WorkCenterId = o.WorkCenterId,
                WorkCenterCode = wc?.Code,
                WorkCenterName = wc?.Name,
                NeedReport = o.NeedReport,
                NeedQc = o.NeedQc,
                QcCheckpointType = o.QcCheckpointType,
                PredecessorStepSeq = o.PredecessorStepSeq,
                SuccessorStepSeq = o.SuccessorStepSeq,
                SetupMinutes = o.SetupMinutes,
                RunMinutes = o.RunMinutes,
                PlanQty = o.PlanQty,
                InQty = o.InQty,
                GoodQty = o.GoodQty,
                NgQty = o.NgQty,
                ScrapQty = o.ScrapQty,
                Status = o.Status,
                Remark = o.Remark
            };
        }).ToList();

        var receiptedQty = db.DbMaintenance.IsAnyTable("mes_completion_receipt", false)
            ? Math.Round(
                await db.Queryable<MesCompletionReceipt>()
                    .Where(r => r.TenantId == tenantId
                                && !r.IsDeleted
                                && r.WorkOrderId == wo.Id
                                && r.DocStatus == MesCompletionDocStatuses.Audited)
                    .SumAsync(r => r.Qty),
                6,
                MidpointRounding.AwayFromZero)
            : 0m;

        return new WorkOrderDetailDto
        {
            Id = wo.Id,
            OrgId = wo.OrgId,
            WoNo = wo.WoNo,
            MaterialId = wo.MaterialId,
            MaterialCode = headerMat?.Code ?? string.Empty,
            MaterialName = headerMat?.Name ?? string.Empty,
            UomId = wo.UomId,
            UomCode = headerUom?.Code ?? string.Empty,
            UomName = headerUom?.Name ?? string.Empty,
            PlanQty = wo.PlanQty,
            CompletedQty = wo.CompletedQty,
            ReceiptedQty = receiptedQty,
            GoodQty = wo.GoodQty,
            NgQty = wo.NgQty,
            ScrapQty = wo.ScrapQty,
            BomId = wo.BomId,
            BomVersion = wo.BomVersion,
            RoutingId = wo.RoutingId,
            RoutingVersion = wo.RoutingVersion,
            WorkCenterId = wo.WorkCenterId,
            WorkCenterCode = headerWc?.Code,
            WorkCenterName = headerWc?.Name,
            LineSideWarehouseId = wo.LineSideWarehouseId,
            LineSideWarehouseCode = wh?.Code,
            LineSideWarehouseName = wh?.Name,
            MaterialDefaultWarehouseId = headerMat?.DefaultWarehouseId,
            MaterialDefaultLocationId = headerMat?.DefaultLocationId,
            SourcePage = wo.SourcePage,
            SourceId = wo.SourceId,
            SourceLineId = wo.SourceLineId,
            SourceNo = wo.SourceNo,
            Priority = wo.Priority,
            PlanStartDate = wo.PlanStartDate,
            PlanEndDate = wo.PlanEndDate,
            ActualStartAt = wo.ActualStartAt,
            ActualEndAt = wo.ActualEndAt,
            Status = wo.Status,
            ReleasedBy = wo.ReleasedBy,
            ReleasedAt = wo.ReleasedAt,
            ClosedBy = wo.ClosedBy,
            ClosedAt = wo.ClosedAt,
            Remark = wo.Remark,
            Version = wo.Version,
            CreatedAt = wo.CreatedAt,
            UpdatedAt = wo.UpdatedAt,
            Materials = matDtos,
            Operations = opDtos
        };
    }
}
