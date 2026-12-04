using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Services;

/// <summary>
/// 生产领料单、补料单与退料单应用服务实现（B4-01 / B4-02）。
/// </summary>
public sealed class MesMaterialService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IInventoryPostingKernel postingKernel,
    IInventoryReservationService reservationService,
    IMesWorkOrderService workOrderService,
    IMesWipService wipService,
    ISerialNumberGenerator serialNumberGenerator,
    IParamResolver paramResolver,
    IPermissionProvider permissionProvider,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IMesMaterialService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<PagedResult<ProdIssueDto>> GetIssuesAsync(
        ProdIssueQuery query,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesProdIssue>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (MesMaterialHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(x => allowedWhIds.Contains(x.WarehouseId));
        }

        if (!string.IsNullOrWhiteSpace(query.IssueType))
        {
            if (!MesProdIssueTypes.IsValid(query.IssueType))
            {
                throw new BizException($"无效的领料单类型 '{query.IssueType}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var issueType = MesProdIssueTypes.Normalize(query.IssueType);
            q = q.Where(x => x.IssueType == issueType);
        }

        if (query.DocStatus.HasValue)
        {
            var st = query.DocStatus.Value;
            q = q.Where(x => x.DocStatus == st);
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(x => x.WorkOrderId == woId);
        }

        if (query.WarehouseId is > 0)
        {
            var whId = query.WarehouseId.Value;
            q = q.Where(x => x.WarehouseId == whId);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x => x.IssueNo.Contains(kw) || x.WoNo.Contains(kw));
        }

        RefAsync<int> total = 0;
        var headers = await q
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapIssueDtosAsync(tenantId, headers, ct);
        return new PagedResult<ProdIssueDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<ProdIssueDto> GetIssueByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var header = await RequireIssueAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, header.WarehouseId);
        return (await MapIssueDtosAsync(tenantId, [header], ct))[0];
    }

    public async Task<IReadOnlyList<IssuePullCandidateLineDto>> GetIssuePullCandidatesAsync(
        long workOrderId,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, workOrderId, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress))
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，仅已下达（Released）或生产中（InProgress）工单允许拉单领料",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        if (woMats.Count == 0)
        {
            return [];
        }

        var matIds = woMats.Select(m => m.MaterialId).Distinct().ToList();
        var uomIds = woMats.Select(m => m.UomId).Where(id => id > 0).Distinct().ToList();

        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>()
                .Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id))
                .ToListAsync(ct))
                .ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();

        return woMats.Select(m =>
        {
            matMap.TryGetValue(m.MaterialId, out var mat);
            uomMap.TryGetValue(m.UomId, out var uom);
            var netIssued = Math.Max(0m, m.IssuedQty - m.ReturnedQty);
            var stillRequired = Math.Max(0m, m.RequiredQty - netIssued);

            return new IssuePullCandidateLineDto
            {
                WoMaterialId = m.Id,
                LineNo = m.LineNo,
                MaterialId = m.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                UomId = m.UomId,
                UomName = uom?.Name ?? string.Empty,
                IssueMode = m.IssueMode,
                RequiredQty = m.RequiredQty,
                IssuedQty = m.IssuedQty,
                ReturnedQty = m.ReturnedQty,
                BackflushQty = m.BackflushQty,
                StillRequiredQty = stillRequired,
                NetIssuedQty = netIssued,
                DefaultWarehouseId = mat?.DefaultWarehouseId,
                DefaultLocationId = mat?.DefaultLocationId
            };
        }).ToList();
    }

    public async Task<ProdIssueDto> CreateIssueAsync(
        CreateProdIssueRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var (issue, builtLines) = await PrepareIssueEntitiesAsync(tenantId, request, userId, now, ct);

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await InsertIssueCoreAsync(tenantId, issue, builtLines, request.ReserveOnCreate, userId, now, ct);
        }, ct);

        return await GetIssueByIdAsync(issue.Id, ct);
    }

    public async Task<ProdIssueDto> CreateAndAuditIssueAsync(
        CreateAndAuditProdIssueRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var (issue, builtLines) = await PrepareIssueEntitiesAsync(tenantId, request, userId, now, ct);

        var auditRequest = new AuditProdIssueRequest
        {
            OverIssueAuthorizedBy = request.OverIssueAuthorizedBy,
            OverIssueReason = request.OverIssueReason,
            Remark = request.Remark
        };

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await InsertIssueCoreAsync(tenantId, issue, builtLines, request.ReserveOnCreate, userId, now, ct);
            var pendingWoUpdates = await AuditIssueCoreAsync(tenantId, issue.Id, auditRequest, userId, now, ct);
            foreach (var woUpdate in pendingWoUpdates)
            {
                await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
            }
        }, ct);

        return await GetIssueByIdAsync(issue.Id, ct);
    }

    private async Task<(MesProdIssue Issue, List<MesProdIssueLine> Lines)> PrepareIssueEntitiesAsync(
        long tenantId,
        CreateProdIssueRequest request,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (!MesProdIssueTypes.IsValid(request.IssueType))
        {
            throw new BizException($"无效的领料单类型 '{request.IssueType}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (request.Lines is not { Count: > 0 })
        {
            throw new BizException("领料单至少需要一条明细行", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var issueType = MesProdIssueTypes.Normalize(request.IssueType);
        var wo = await RequireWorkOrderAsync(tenantId, request.WorkOrderId, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress))
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，仅已下达（Released）或生产中（InProgress）状态允许创建领/补料单",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId, "发料仓库", ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, request.WarehouseId);

        long? lineSideWhId = request.LineSideWarehouseId is > 0
            ? request.LineSideWarehouseId.Value
            : wo.LineSideWarehouseId;

        if (lineSideWhId is > 0)
        {
            await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, lineSideWhId.Value, "线边仓", ct);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var (builtLines, isOverIssue) = await BuildAndValidateIssueLinesAsync(
            tenantId,
            request.WarehouseId,
            woMats,
            request.Lines,
            ct);

        foreach (var line in builtLines)
        {
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, line.WarehouseId);
        }

        string issueNo;
        if (!string.IsNullOrWhiteSpace(request.IssueNo))
        {
            issueNo = request.IssueNo.Trim();
            if (issueNo.Length > 64)
            {
                throw new BizException("领料单号长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var dup = await db.Queryable<MesProdIssue>()
                .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.IssueNo == issueNo, ct);
            if (dup)
            {
                throw new BizException($"领料单号 '{issueNo}' 已存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        else
        {
            var ruleCode = issueType == MesProdIssueTypes.Supplement
                ? MesMaterialNumberRules.ProdSupplement
                : MesMaterialNumberRules.ProdIssue;
            var fallbackPattern = issueType == MesProdIssueTypes.Supplement
                ? MesMaterialNumberRules.DefaultSupplementPattern
                : MesMaterialNumberRules.DefaultIssuePattern;

            issueNo = await serialNumberGenerator.NextAsync(
                tenantId,
                ruleCode,
                async (candidate, token) => await db.Queryable<MesProdIssue>()
                    .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.IssueNo == candidate, token),
                fallbackPattern,
                ct);
        }

        var issueId = SnowFlakeSingle.Instance.NextId();
        var issue = new MesProdIssue
        {
            Id = issueId,
            TenantId = tenantId,
            OrgId = wo.OrgId > 0 ? wo.OrgId : (currentUser.OrgId ?? 0),
            IssueNo = issueNo,
            IssueType = issueType,
            WorkOrderId = wo.Id,
            WoNo = wo.WoNo,
            WarehouseId = request.WarehouseId,
            LineSideWarehouseId = lineSideWhId,
            DocStatus = MesMaterialDocStatuses.Draft,
            IsOverIssue = request.IsOverIssue || isOverIssue,
            OverIssueAuthorizedBy = request.OverIssueAuthorizedBy,
            OverIssueReason = NormalizeOptional(request.OverIssueReason),
            Remark = NormalizeOptional(request.Remark),
            Version = 1,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };

        foreach (var line in builtLines)
        {
            line.IssueId = issueId;
            line.CreatedBy = userId;
            line.CreatedAt = now;
            line.UpdatedBy = userId;
            line.UpdatedAt = now;
        }

        return (issue, builtLines);
    }

    private async Task InsertIssueCoreAsync(
        long tenantId,
        MesProdIssue issue,
        List<MesProdIssueLine> builtLines,
        bool reserveOnCreate,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        await db.Insertable(issue).ExecuteCommandAsync(ct);
        await db.Insertable(builtLines).ExecuteCommandAsync(ct);

        if (reserveOnCreate && await reservationService.IsReservationEnabledAsync(tenantId, issue.WarehouseId, ct))
        {
            await ReserveLinesInternalAsync(issue, builtLines, userId, now, ct);
        }
    }

    public async Task<ProdIssueDto> UpdateIssueAsync(
        long id,
        UpdateProdIssueRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.Lines is not { Count: > 0 })
        {
            throw new BizException("领料单至少需要一条明细行", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var issue = await RequireIssueAsync(tenantId, id, ct);
        if (issue.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的领/补料单允许编辑", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId, "发料仓库", ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, issue.WarehouseId, request.WarehouseId);

        if (request.LineSideWarehouseId is > 0)
        {
            await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.LineSideWarehouseId.Value, "线边仓", ct);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == issue.WorkOrderId && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var (builtLines, isOverIssue) = await BuildAndValidateIssueLinesAsync(
            tenantId,
            request.WarehouseId,
            woMats,
            request.Lines,
            ct);

        foreach (var line in builtLines)
        {
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, line.WarehouseId);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
            {
                await reservationService.ReleaseBySourceAsync("mes_prod_issue", issue.Id, null, "编辑领料单释放原预留", ct);
            }

            issue.WarehouseId = request.WarehouseId;
            issue.LineSideWarehouseId = request.LineSideWarehouseId is > 0 ? request.LineSideWarehouseId.Value : null;
            issue.IsOverIssue = request.IsOverIssue || isOverIssue;
            issue.OverIssueAuthorizedBy = request.OverIssueAuthorizedBy;
            issue.OverIssueReason = NormalizeOptional(request.OverIssueReason);
            issue.Remark = NormalizeOptional(request.Remark);
            issue.Version += 1;
            issue.UpdatedBy = userId;
            issue.UpdatedAt = now;

            foreach (var line in builtLines)
            {
                line.IssueId = issue.Id;
                line.CreatedBy = userId;
                line.CreatedAt = now;
                line.UpdatedBy = userId;
                line.UpdatedAt = now;
            }

            await db.Updateable(issue)
                .UpdateColumns(x => new
                {
                    x.WarehouseId,
                    x.LineSideWarehouseId,
                    x.IsOverIssue,
                    x.OverIssueAuthorizedBy,
                    x.OverIssueReason,
                    x.Remark,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            await db.Deleteable<MesProdIssueLine>()
                .Where(l => l.TenantId == tenantId && l.IssueId == issue.Id)
                .ExecuteCommandAsync(ct);

            await db.Insertable(builtLines).ExecuteCommandAsync(ct);
        }, ct);

        return await GetIssueByIdAsync(issue.Id, ct);
    }

    public async Task DeleteIssueAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var issue = await RequireIssueAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, issue.WarehouseId);

        if (issue.DocStatus is not (MesMaterialDocStatuses.Draft or MesMaterialDocStatuses.Cancelled))
        {
            throw new BizException("仅草稿或已取消状态的领/补料单允许删除", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
            {
                await reservationService.ReleaseBySourceAsync("mes_prod_issue", issue.Id, null, "删除领料单释放预留", ct);
            }

            await db.SoftDeleteByIdAsync<MesProdIssue>(issue.Id, userId);
            await db.Updateable<MesProdIssueLine>()
                .SetColumns(l => new MesProdIssueLine { IsDeleted = true, UpdatedBy = userId, UpdatedAt = now })
                .Where(l => l.TenantId == tenantId && l.IssueId == issue.Id && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }, ct);
    }

    public async Task<ProdIssueDto> ReserveIssueAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var issue = await RequireIssueAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, issue.WarehouseId);

        if (issue.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的领料单允许建立库存预留", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (!await reservationService.IsReservationEnabledAsync(tenantId, issue.WarehouseId, ct))
        {
            throw new BizException("当前未启用库存预留参数（inv.enable_reservation）", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var lines = await db.Queryable<MesProdIssueLine>()
            .Where(l => l.TenantId == tenantId && l.IssueId == issue.Id && !l.IsDeleted)
            .OrderBy(l => l.LineNo)
            .ToListAsync(ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await ReserveLinesInternalAsync(issue, lines, userId, now, ct);
        }, ct);

        return await GetIssueByIdAsync(issue.Id, ct);
    }

    public async Task<ProdIssueDto> AuditIssueAsync(
        long id,
        AuditProdIssueRequest? request = null,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        List<ApplyMaterialIssueRequest> pendingWoUpdates = [];

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            pendingWoUpdates = await AuditIssueCoreAsync(tenantId, id, request, userId, now, ct);
            foreach (var woUpdate in pendingWoUpdates)
            {
                await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
            }
        }, ct);

        return await GetIssueByIdAsync(id, ct);
    }

    private async Task<List<ApplyMaterialIssueRequest>> AuditIssueCoreAsync(
        long tenantId,
        long id,
        AuditProdIssueRequest? request,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var pendingWoUpdates = new List<ApplyMaterialIssueRequest>();
        var issue = await RequireIssueAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, issue.WarehouseId);

        if (issue.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的领/补料单允许审核过账", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        await MesMaterialHelper.EnsureSelfAuditAllowedAsync(paramResolver, issue.CreatedBy, userId, issue.WarehouseId, ct);

        var wo = await RequireWorkOrderAsync(tenantId, issue.WorkOrderId, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress))
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，不允许领/补料过账",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var lines = await db.Queryable<MesProdIssueLine>()
            .Where(l => l.TenantId == tenantId && l.IssueId == issue.Id && !l.IsDeleted)
            .OrderBy(l => l.LineNo)
            .ToListAsync(ct);

        if (lines.Count == 0)
        {
            throw new BizException("领料单明细不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        foreach (var l in lines)
        {
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, l.WarehouseId);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .ToListAsync(ct);

        var woMatMap = woMats.ToDictionary(m => m.Id);

        var qtyByWoMat = new Dictionary<long, decimal>();
        foreach (var line in lines)
        {
            var woMat = line.WoMaterialId is > 0 && woMatMap.TryGetValue(line.WoMaterialId.Value, out var found)
                ? found
                : MesMaterialHelper.ResolveWorkOrderMaterial(woMats, line.WoMaterialId, line.MaterialId);

            line.WoMaterialId = woMat.Id;
            qtyByWoMat[woMat.Id] = qtyByWoMat.GetValueOrDefault(woMat.Id, 0m) + line.Qty;
        }

        var detectedOverIssue = false;
        foreach (var (woMatId, docQty) in qtyByWoMat)
        {
            var woMat = woMatMap[woMatId];
            var netIssued = Math.Max(0m, woMat.IssuedQty - woMat.ReturnedQty);
            if (netIssued + docQty > woMat.RequiredQty)
            {
                detectedOverIssue = true;
                break;
            }
        }

        var isOverIssue = issue.IsOverIssue || detectedOverIssue;
        var effectiveOverReason = NormalizeOptional(request?.OverIssueReason) ?? issue.OverIssueReason;
        var effectiveAuthBy = request?.OverIssueAuthorizedBy ?? issue.OverIssueAuthorizedBy;

        if (isOverIssue)
        {
            if (string.IsNullOrWhiteSpace(effectiveOverReason))
            {
                throw new BizException("累计领料超出工单需求量，必须填写超领原因", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var currentCanAuthorize = await MesMaterialHelper.IsAdminOrHasPermissionAsync(
                db, permissionProvider, tenantId, userId, MesMaterialPermissions.IssueOverAuthorize, ct);

            var explicitAuthorized = effectiveAuthBy is > 0
                && await MesMaterialHelper.IsAdminOrHasPermissionAsync(
                    db, permissionProvider, tenantId, effectiveAuthBy.Value, MesMaterialPermissions.IssueOverAuthorize, ct);

            if (!currentCanAuthorize && !explicitAuthorized)
            {
                throw new BizException(
                    $"超领未经授权：当前用户或指定授权人不具备权限 {MesMaterialPermissions.IssueOverAuthorize}",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            if (currentCanAuthorize && effectiveAuthBy is not > 0)
            {
                effectiveAuthBy = userId;
            }
        }

        await ValidateIssueLinesLotAndStockAsync(tenantId, issue, lines, ct);

        var commands = lines.Select(line => PostingCommand.Out(
            key: new InventoryDimensionKey(line.MaterialId, line.WarehouseId, line.LocationId, line.LotNo),
            qty: line.Qty,
            changeType: InventoryChangeTypes.ProductionIssueOutbound,
            sourceLineId: line.Id,
            remark: line.Remark ?? issue.Remark,
            consumeReservationId: line.ReservationId,
            consumeReservationSourcePage: line.ReservationId is null ? "mes_prod_issue" : null,
            consumeReservationSourceId: line.ReservationId is null ? issue.Id : null,
            consumeReservationSourceLineId: line.ReservationId is null ? line.Id : null)).ToList();

        var postResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"mes_prod_issue:{issue.Id}:audit:v{issue.Version}",
            SourcePage = "mes_prod_issue",
            SourceId = issue.Id,
            SourceNo = issue.IssueNo,
            Action = "audit",
            SeqNo = issue.Version,
            OccurredAt = now,
            Remark = NormalizeOptional(request?.Remark) ?? issue.Remark,
            Commands = commands
        }, ct);

        var lineSideWhId = issue.LineSideWarehouseId ?? wo.LineSideWarehouseId;
        var moveType = issue.IssueType == MesProdIssueTypes.Supplement
            ? MesWipMoveTypes.Supplement
            : MesWipMoveTypes.Issue;

        foreach (var line in lines)
        {
            pendingWoUpdates.Add(new ApplyMaterialIssueRequest
            {
                WorkOrderId = wo.Id,
                WorkOrderMaterialId = line.WoMaterialId,
                MaterialId = line.MaterialId,
                IssuedQtyDelta = line.Qty
            });

            await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = wo.Id,
                MaterialId = line.MaterialId,
                UomId = line.UomId,
                LineSideWarehouseId = lineSideWhId,
                MoveType = moveType,
                Qty = line.Qty,
                SourcePage = "mes_prod_issue",
                SourceId = issue.Id,
                SourceNo = issue.IssueNo,
                PostingId = postResult.PostingId,
                Remark = line.Remark ?? issue.Remark
            }, ct);
        }

        issue.DocStatus = MesMaterialDocStatuses.Audited;
        issue.IsOverIssue = isOverIssue;
        issue.OverIssueReason = effectiveOverReason;
        issue.OverIssueAuthorizedBy = effectiveAuthBy;
        issue.PostingId = postResult.PostingId;
        issue.AuditedBy = userId;
        issue.AuditedAt = now;
        if (!string.IsNullOrWhiteSpace(request?.Remark))
        {
            issue.Remark = request.Remark.Trim();
        }
        issue.Version += 1;
        issue.UpdatedBy = userId;
        issue.UpdatedAt = now;

        await db.Updateable(issue)
            .UpdateColumns(x => new
            {
                x.DocStatus,
                x.IsOverIssue,
                x.OverIssueReason,
                x.OverIssueAuthorizedBy,
                x.PostingId,
                x.AuditedBy,
                x.AuditedAt,
                x.Remark,
                x.Version,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .ExecuteCommandAsync(ct);

        return pendingWoUpdates;
    }

    private async Task ValidateIssueLinesLotAndStockAsync(
        long tenantId,
        MesProdIssue issue,
        List<MesProdIssueLine> lines,
        CancellationToken ct)
    {
        var matIds = lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        var whIds = lines.Select(l => l.WarehouseId).Where(id => id > 0).Distinct().ToList();
        var locIds = lines.Select(l => l.LocationId).Where(id => id > 0).Distinct().ToList();

        var matMap = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>()
                    .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                    .ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var whMap = whIds.Count == 0
            ? new Dictionary<long, MdWarehouse>()
            : (await db.Queryable<MdWarehouse>()
                    .Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id))
                    .ToListAsync(ct))
                .ToDictionary(w => w.Id);

        var locMap = locIds.Count == 0
            ? new Dictionary<long, MdLocation>()
            : (await db.Queryable<MdLocation>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && locIds.Contains(l.Id))
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

        var orderedDims = new List<(long MaterialId, long WarehouseId, long LocationId, string LotNo)>();
        var needByDim = new Dictionary<(long MaterialId, long WarehouseId, long LocationId, string LotNo), decimal>();

        foreach (var line in lines)
        {
            if (!matMap.TryGetValue(line.MaterialId, out var mat))
            {
                throw new BizException($"物料 ID {line.MaterialId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
            }

            var normalizedLot = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            var controlType = MaterialControlTypes.Normalize(mat.ControlType);
            if (string.Equals(controlType, MaterialControlTypes.Lot, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(normalizedLot))
            {
                throw new BizException(
                    $"物料「{mat.Code} {mat.Name}」为批次管控物料，领料必须指定批号",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }

            var dimKey = (line.MaterialId, line.WarehouseId, line.LocationId, normalizedLot);
            if (!needByDim.TryGetValue(dimKey, out var existing))
            {
                orderedDims.Add(dimKey);
                needByDim[dimKey] = line.Qty;
            }
            else
            {
                needByDim[dimKey] = existing + line.Qty;
            }
        }

        if (!db.DbMaintenance.IsAnyTable("inv_balance", false))
        {
            return;
        }

        var balances = await db.Queryable<InvBalance>()
            .Where(b => b.TenantId == tenantId
                        && !b.IsDeleted
                        && matIds.Contains(b.MaterialId)
                        && whIds.Contains(b.WarehouseId))
            .ToListAsync(ct);

        var balMap = balances
            .GroupBy(b => (b.MaterialId, b.WarehouseId, b.LocationId, InventoryLotHelper.NormalizeLotNo(b.LotNo)))
            .ToDictionary(g => g.Key, g => g.First());

        var selfReservedByDim = new Dictionary<(long MaterialId, long WarehouseId, long LocationId, string LotNo), decimal>();
        if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
        {
            var resIds = lines.Where(l => l.ReservationId is > 0).Select(l => l.ReservationId!.Value).Distinct().ToList();
            var reservations = await db.Queryable<InvReservation>()
                .Where(r => r.TenantId == tenantId
                            && !r.IsDeleted
                            && r.Status == InventoryReservationStatuses.Active
                            && ((r.SourcePage == "mes_prod_issue" && r.SourceId == issue.Id) || resIds.Contains(r.Id)))
                .ToListAsync(ct);

            foreach (var r in reservations)
            {
                var rem = r.RemainingQty;
                if (rem <= 0m)
                {
                    continue;
                }
                var dim = (r.MaterialId, r.WarehouseId, r.LocationId, InventoryLotHelper.NormalizeLotNo(r.LotNo));
                selfReservedByDim[dim] = selfReservedByDim.GetValueOrDefault(dim, 0m) + rem;
            }
        }

        foreach (var dim in orderedDims)
        {
            var needQty = Math.Round(needByDim[dim], 6, MidpointRounding.AwayFromZero);
            balMap.TryGetValue(dim, out var bal);
            var selfRes = selfReservedByDim.GetValueOrDefault(dim, 0m);
            var avail = bal is null || bal.NeedsCheck
                ? 0m
                : Math.Max(0m, Math.Min(bal.OnHand - bal.Locked, bal.Available + selfRes));
            avail = Math.Round(avail, 6, MidpointRounding.AwayFromZero);

            if (avail < needQty)
            {
                var mat = matMap[dim.MaterialId];
                var lotDisplay = string.IsNullOrWhiteSpace(dim.LotNo) ? "无" : dim.LotNo;
                var whName = whMap.TryGetValue(dim.WarehouseId, out var wh)
                    ? wh.Name
                    : dim.WarehouseId.ToString(CultureInfo.InvariantCulture);
                var locName = locMap.TryGetValue(dim.LocationId, out var loc)
                    ? loc.Name
                    : dim.LocationId.ToString(CultureInfo.InvariantCulture);

                throw new BizException(
                    $"物料「{mat.Code} {mat.Name}」（批号：{lotDisplay}，仓库：{whName}，库位：{locName}）可用库存不足：当前可用 {avail:0.####}，本次领料 {needQty:0.####}",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }
    }

    public async Task<ProdIssueDto> UnauditIssueAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var pendingWoUpdates = new List<ApplyMaterialIssueRequest>();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var issue = await RequireIssueAsync(tenantId, id, ct);
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, issue.WarehouseId);

            if (issue.DocStatus != MesMaterialDocStatuses.Audited || issue.PostingId is not > 0)
            {
                throw new BizException("仅已审核过账的领/补料单允许反审核", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var wo = await RequireWorkOrderAsync(tenantId, issue.WorkOrderId, ct);
            if (wo.Status is MesWorkOrderStatuses.Closed or MesWorkOrderStatuses.Cancelled)
            {
                throw new BizException($"工单 '{wo.WoNo}' 已关闭或取消，禁止反审核领/补料单", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var lines = await db.Queryable<MesProdIssueLine>()
                .Where(l => l.TenantId == tenantId && l.IssueId == issue.Id && !l.IsDeleted)
                .OrderBy(l => l.LineNo)
                .ToListAsync(ct);

            await EnsureIssueUnauditAllowedAsync(tenantId, wo, lines, ct);

            var revResult = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"mes_prod_issue:{issue.Id}:unaudit:v{issue.Version}",
                SourcePage = "mes_prod_issue",
                SourceId = issue.Id,
                SourceNo = issue.IssueNo,
                Action = "unaudit",
                SeqNo = issue.Version,
                OccurredAt = now,
                Remark = $"反审核领料单 {issue.IssueNo}",
                Commands = [PostingCommand.Reverse(issue.PostingId.Value, $"反审核领料单 {issue.IssueNo}")]
            }, ct);

            var lineSideWhId = issue.LineSideWarehouseId ?? wo.LineSideWarehouseId;

            foreach (var line in lines)
            {
                pendingWoUpdates.Add(new ApplyMaterialIssueRequest
                {
                    WorkOrderId = wo.Id,
                    WorkOrderMaterialId = line.WoMaterialId,
                    MaterialId = line.MaterialId,
                    IssuedQtyDelta = -line.Qty
                });

                await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
                {
                    WorkOrderId = wo.Id,
                    MaterialId = line.MaterialId,
                    UomId = line.UomId,
                    LineSideWarehouseId = lineSideWhId,
                    MoveType = MesWipMoveTypes.IssueReversal,
                    Qty = line.Qty,
                    SourcePage = "mes_prod_issue",
                    SourceId = issue.Id,
                    SourceNo = issue.IssueNo,
                    PostingId = revResult.PostingId,
                    Remark = $"反审核领料单 {issue.IssueNo}"
                }, ct);
            }

            issue.DocStatus = MesMaterialDocStatuses.Draft;
            issue.ReversedPostingId = revResult.PostingId;
            issue.AuditedBy = null;
            issue.AuditedAt = null;
            issue.Version += 1;
            issue.UpdatedBy = userId;
            issue.UpdatedAt = now;

            await db.Updateable(issue)
                .UpdateColumns(x => new
                {
                    x.DocStatus,
                    x.ReversedPostingId,
                    x.AuditedBy,
                    x.AuditedAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }, ct);

        foreach (var woUpdate in pendingWoUpdates)
        {
            await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
        }

        return await GetIssueByIdAsync(id, ct);
    }

    public async Task<ProdIssueDto> CancelIssueAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var issue = await RequireIssueAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, issue.WarehouseId);

        if (issue.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的领/补料单允许取消", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            if (db.DbMaintenance.IsAnyTable("inv_reservation", false))
            {
                await reservationService.ReleaseBySourceAsync("mes_prod_issue", issue.Id, null, "取消领料单释放预留", ct);
            }

            issue.DocStatus = MesMaterialDocStatuses.Cancelled;
            issue.Version += 1;
            issue.UpdatedBy = userId;
            issue.UpdatedAt = now;

            await db.Updateable(issue)
                .UpdateColumns(x => new { x.DocStatus, x.Version, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return await GetIssueByIdAsync(id, ct);
    }

    // ==================== B4-02 生产退料单 ====================

    public async Task<PagedResult<ProdReturnDto>> GetReturnsAsync(
        ProdReturnQuery query,
        CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var q = db.Queryable<MesProdReturn>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted);

        if (MesMaterialHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(x => allowedWhIds.Contains(x.WarehouseId));
        }

        if (query.DocStatus.HasValue)
        {
            var st = query.DocStatus.Value;
            q = q.Where(x => x.DocStatus == st);
        }

        if (query.WorkOrderId is > 0)
        {
            var woId = query.WorkOrderId.Value;
            q = q.Where(x => x.WorkOrderId == woId);
        }

        if (query.WarehouseId is > 0)
        {
            var whId = query.WarehouseId.Value;
            q = q.Where(x => x.WarehouseId == whId);
        }

        if (query.NeedInspect.HasValue)
        {
            var ni = query.NeedInspect.Value;
            q = q.Where(x => x.NeedInspect == ni);
        }

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(x => x.ReturnNo.Contains(kw) || x.WoNo.Contains(kw));
        }

        RefAsync<int> total = 0;
        var headers = await q
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(page, pageSize, total, ct);

        var items = await MapReturnDtosAsync(tenantId, headers, ct);
        return new PagedResult<ProdReturnDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<ProdReturnDto> GetReturnByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var header = await RequireReturnAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, header.WarehouseId);
        return (await MapReturnDtosAsync(tenantId, [header], ct))[0];
    }

    public async Task<ProdReturnDto> CreateReturnAsync(
        CreateProdReturnRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var (entity, builtLines) = await PrepareReturnEntitiesAsync(tenantId, request, autoPassInspect: false, userId, now, ct);

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await db.Insertable(entity).ExecuteCommandAsync(ct);
            await db.Insertable(builtLines).ExecuteCommandAsync(ct);
        }, ct);

        return await GetReturnByIdAsync(entity.Id, ct);
    }

    public async Task<ProdReturnDto> CreateAndAuditReturnAsync(
        CreateAndAuditProdReturnRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;
        var (entity, builtLines) = await PrepareReturnEntitiesAsync(tenantId, request, autoPassInspect: request.AutoPassInspect, userId, now, ct);

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await db.Insertable(entity).ExecuteCommandAsync(ct);
            await db.Insertable(builtLines).ExecuteCommandAsync(ct);

            var pendingWoUpdates = await AuditReturnCoreAsync(tenantId, entity.Id, userId, now, ct);
            foreach (var woUpdate in pendingWoUpdates)
            {
                await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
            }
        }, ct);

        return await GetReturnByIdAsync(entity.Id, ct);
    }

    private async Task<(MesProdReturn Header, List<MesProdReturnLine> Lines)> PrepareReturnEntitiesAsync(
        long tenantId,
        CreateProdReturnRequest request,
        bool autoPassInspect,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        if (request.Lines is not { Count: > 0 })
        {
            throw new BizException("退料单至少需要一条明细行", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var wo = await RequireWorkOrderAsync(tenantId, request.WorkOrderId, ct);
        if (wo.Status is not (MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Paused or MesWorkOrderStatuses.Completed))
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，不允许创建退料单",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId, "退入仓库", ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, request.WarehouseId);

        long? lineSideWhId = request.LineSideWarehouseId is > 0
            ? request.LineSideWarehouseId.Value
            : wo.LineSideWarehouseId;

        if (lineSideWhId is > 0)
        {
            await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, lineSideWhId.Value, "线边仓", ct);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var builtLines = await BuildAndValidateReturnLinesAsync(tenantId, request.WarehouseId, woMats, request.Lines, ct);
        foreach (var line in builtLines)
        {
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, line.WarehouseId);
        }

        string returnNo;
        if (!string.IsNullOrWhiteSpace(request.ReturnNo))
        {
            returnNo = request.ReturnNo.Trim();
            if (returnNo.Length > 64)
            {
                throw new BizException("退料单号长度不能超过 64 个字符", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var dup = await db.Queryable<MesProdReturn>()
                .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.ReturnNo == returnNo, ct);
            if (dup)
            {
                throw new BizException($"退料单号 '{returnNo}' 已存在", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        else
        {
            returnNo = await serialNumberGenerator.NextAsync(
                tenantId,
                MesMaterialNumberRules.ProdReturn,
                async (candidate, token) => await db.Queryable<MesProdReturn>()
                    .AnyAsync(x => x.TenantId == tenantId && !x.IsDeleted && x.ReturnNo == candidate, token),
                MesMaterialNumberRules.DefaultReturnPattern,
                ct);
        }

        var returnId = SnowFlakeSingle.Instance.NextId();
        var shouldAutoInspect = request.NeedInspect && autoPassInspect;

        var entity = new MesProdReturn
        {
            Id = returnId,
            TenantId = tenantId,
            OrgId = wo.OrgId > 0 ? wo.OrgId : (currentUser.OrgId ?? 0),
            ReturnNo = returnNo,
            WorkOrderId = wo.Id,
            WoNo = wo.WoNo,
            WarehouseId = request.WarehouseId,
            LineSideWarehouseId = lineSideWhId,
            NeedInspect = request.NeedInspect,
            InspectPassed = shouldAutoInspect ? true : null,
            InspectedBy = shouldAutoInspect ? userId : null,
            InspectedAt = shouldAutoInspect ? now : null,
            InspectRemark = shouldAutoInspect ? (NormalizeOptional(request.Remark) ?? "自动质检合格") : null,
            DocStatus = MesMaterialDocStatuses.Draft,
            Remark = NormalizeOptional(request.Remark),
            Version = 1,
            CreatedBy = userId,
            CreatedAt = now,
            UpdatedBy = userId,
            UpdatedAt = now
        };

        foreach (var line in builtLines)
        {
            line.ReturnId = returnId;
            line.CreatedBy = userId;
            line.CreatedAt = now;
            line.UpdatedBy = userId;
            line.UpdatedAt = now;
        }

        return (entity, builtLines);
    }

    public async Task<ProdReturnDto> UpdateReturnAsync(
        long id,
        UpdateProdReturnRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (request.Lines is not { Count: > 0 })
        {
            throw new BizException("退料单至少需要一条明细行", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var ret = await RequireReturnAsync(tenantId, id, ct);
        if (ret.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的退料单允许编辑", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.WarehouseId, "退入仓库", ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, ret.WarehouseId, request.WarehouseId);

        if (request.LineSideWarehouseId is > 0)
        {
            await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, request.LineSideWarehouseId.Value, "线边仓", ct);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == ret.WorkOrderId && !m.IsDeleted)
            .OrderBy(m => m.LineNo)
            .ToListAsync(ct);

        var builtLines = await BuildAndValidateReturnLinesAsync(tenantId, request.WarehouseId, woMats, request.Lines, ct);
        foreach (var line in builtLines)
        {
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, line.WarehouseId);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            ret.WarehouseId = request.WarehouseId;
            ret.LineSideWarehouseId = request.LineSideWarehouseId is > 0 ? request.LineSideWarehouseId.Value : null;
            ret.NeedInspect = request.NeedInspect;
            if (!request.NeedInspect)
            {
                ret.InspectPassed = null;
                ret.InspectedBy = null;
                ret.InspectedAt = null;
                ret.InspectRemark = null;
            }
            ret.Remark = NormalizeOptional(request.Remark);
            ret.Version += 1;
            ret.UpdatedBy = userId;
            ret.UpdatedAt = now;

            foreach (var line in builtLines)
            {
                line.ReturnId = ret.Id;
                line.CreatedBy = userId;
                line.CreatedAt = now;
                line.UpdatedBy = userId;
                line.UpdatedAt = now;
            }

            await db.Updateable(ret)
                .UpdateColumns(x => new
                {
                    x.WarehouseId,
                    x.LineSideWarehouseId,
                    x.NeedInspect,
                    x.InspectPassed,
                    x.InspectedBy,
                    x.InspectedAt,
                    x.InspectRemark,
                    x.Remark,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            await db.Deleteable<MesProdReturnLine>()
                .Where(l => l.TenantId == tenantId && l.ReturnId == ret.Id)
                .ExecuteCommandAsync(ct);

            await db.Insertable(builtLines).ExecuteCommandAsync(ct);
        }, ct);

        return await GetReturnByIdAsync(ret.Id, ct);
    }

    public async Task DeleteReturnAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var ret = await RequireReturnAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, ret.WarehouseId);

        if (ret.DocStatus is not (MesMaterialDocStatuses.Draft or MesMaterialDocStatuses.Cancelled))
        {
            throw new BizException("仅草稿或已取消状态的退料单允许删除", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await db.SoftDeleteByIdAsync<MesProdReturn>(ret.Id, userId);
            await db.Updateable<MesProdReturnLine>()
                .SetColumns(l => new MesProdReturnLine { IsDeleted = true, UpdatedBy = userId, UpdatedAt = now })
                .Where(l => l.TenantId == tenantId && l.ReturnId == ret.Id && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }, ct);
    }

    public async Task<ProdReturnDto> InspectReturnAsync(
        long id,
        InspectProdReturnRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var ret = await RequireReturnAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, ret.WarehouseId);

        if (ret.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的退料单允许录入检验结果", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        ret.InspectPassed = request.Passed;
        ret.InspectedBy = userId;
        ret.InspectedAt = now;
        ret.InspectRemark = NormalizeOptional(request.Remark);
        ret.Version += 1;
        ret.UpdatedBy = userId;
        ret.UpdatedAt = now;

        await db.Updateable(ret)
            .UpdateColumns(x => new
            {
                x.InspectPassed,
                x.InspectedBy,
                x.InspectedAt,
                x.InspectRemark,
                x.Version,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .ExecuteCommandAsync(ct);

        return await GetReturnByIdAsync(ret.Id, ct);
    }

    public async Task<ProdReturnDto> AuditReturnAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var pendingWoUpdates = await AuditReturnCoreAsync(tenantId, id, userId, now, ct);
            foreach (var woUpdate in pendingWoUpdates)
            {
                await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
            }
        }, ct);

        return await GetReturnByIdAsync(id, ct);
    }

    private async Task<List<ApplyMaterialIssueRequest>> AuditReturnCoreAsync(
        long tenantId,
        long id,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var pendingWoUpdates = new List<ApplyMaterialIssueRequest>();
        var ret = await RequireReturnAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, ret.WarehouseId);

        if (ret.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的退料单允许审核入库", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        await MesMaterialHelper.EnsureSelfAuditAllowedAsync(paramResolver, ret.CreatedBy, userId, ret.WarehouseId, ct);

        if (ret.NeedInspect && ret.InspectPassed != true)
        {
            throw new BizException("退料单启用了退料检验且尚未检验合格，禁止审核入库", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var wo = await RequireWorkOrderAsync(tenantId, ret.WorkOrderId, ct);
        if (wo.Status is MesWorkOrderStatuses.Closed or MesWorkOrderStatuses.Cancelled or MesWorkOrderStatuses.Draft)
        {
            throw new BizException(
                $"工单 '{wo.WoNo}' 当前状态为 {wo.Status}，不允许退料审核入库",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        var lines = await db.Queryable<MesProdReturnLine>()
            .Where(l => l.TenantId == tenantId && l.ReturnId == ret.Id && !l.IsDeleted)
            .OrderBy(l => l.LineNo)
            .ToListAsync(ct);

        if (lines.Count == 0)
        {
            throw new BizException("退料单明细不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        foreach (var l in lines)
        {
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, l.WarehouseId);
        }

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .ToListAsync(ct);
        var woMatMap = woMats.ToDictionary(m => m.Id);

        var qtyByWoMat = new Dictionary<long, decimal>();
        foreach (var line in lines)
        {
            var woMat = line.WoMaterialId is > 0 && woMatMap.TryGetValue(line.WoMaterialId.Value, out var found)
                ? found
                : MesMaterialHelper.ResolveWorkOrderMaterial(woMats, line.WoMaterialId, line.MaterialId);

            line.WoMaterialId = woMat.Id;
            qtyByWoMat[woMat.Id] = qtyByWoMat.GetValueOrDefault(woMat.Id, 0m) + line.Qty;
        }

        foreach (var (woMatId, docReturnQty) in qtyByWoMat)
        {
            var woMat = woMatMap[woMatId];
            var netIssued = Math.Max(0m, woMat.IssuedQty - woMat.ReturnedQty);
            if (docReturnQty > netIssued)
            {
                throw new BizException(
                    $"退料数量 ({docReturnQty:0.####}) 超过工单净已领量 ({netIssued:0.####})",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        var commands = lines.Select(line => PostingCommand.In(
            key: new InventoryDimensionKey(line.MaterialId, line.WarehouseId, line.LocationId, line.LotNo),
            qty: line.Qty,
            changeType: InventoryChangeTypes.ProductionReturnInbound,
            sourceLineId: line.Id,
            remark: line.Remark ?? ret.Remark)).ToList();

        var postResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"mes_prod_return:{ret.Id}:audit:v{ret.Version}",
            SourcePage = "mes_prod_return",
            SourceId = ret.Id,
            SourceNo = ret.ReturnNo,
            Action = "audit",
            SeqNo = ret.Version,
            OccurredAt = now,
            Remark = ret.Remark,
            Commands = commands
        }, ct);

        var lineSideWhId = ret.LineSideWarehouseId ?? wo.LineSideWarehouseId;

        foreach (var line in lines)
        {
            pendingWoUpdates.Add(new ApplyMaterialIssueRequest
            {
                WorkOrderId = wo.Id,
                WorkOrderMaterialId = line.WoMaterialId,
                MaterialId = line.MaterialId,
                ReturnedQtyDelta = line.Qty
            });

            await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
            {
                WorkOrderId = wo.Id,
                MaterialId = line.MaterialId,
                UomId = line.UomId,
                LineSideWarehouseId = lineSideWhId,
                MoveType = MesWipMoveTypes.Return,
                Qty = line.Qty,
                SourcePage = "mes_prod_return",
                SourceId = ret.Id,
                SourceNo = ret.ReturnNo,
                PostingId = postResult.PostingId,
                Remark = line.Remark ?? ret.Remark
            }, ct);
        }

        ret.DocStatus = MesMaterialDocStatuses.Audited;
        ret.PostingId = postResult.PostingId;
        ret.AuditedBy = userId;
        ret.AuditedAt = now;
        ret.Version += 1;
        ret.UpdatedBy = userId;
        ret.UpdatedAt = now;

        await db.Updateable(ret)
            .UpdateColumns(x => new
            {
                x.DocStatus,
                x.PostingId,
                x.AuditedBy,
                x.AuditedAt,
                x.Version,
                x.UpdatedBy,
                x.UpdatedAt
            })
            .ExecuteCommandAsync(ct);

        return pendingWoUpdates;
    }

    public async Task<ProdReturnDto> UnauditReturnAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        var pendingWoUpdates = new List<ApplyMaterialIssueRequest>();

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var ret = await RequireReturnAsync(tenantId, id, ct);
            MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, ret.WarehouseId);

            if (ret.DocStatus != MesMaterialDocStatuses.Audited || ret.PostingId is not > 0)
            {
                throw new BizException("仅已审核入库的退料单允许反审核", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var wo = await RequireWorkOrderAsync(tenantId, ret.WorkOrderId, ct);
            if (wo.Status is MesWorkOrderStatuses.Closed or MesWorkOrderStatuses.Cancelled)
            {
                throw new BizException($"工单 '{wo.WoNo}' 已关闭或取消，禁止反审核退料单", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            var lines = await db.Queryable<MesProdReturnLine>()
                .Where(l => l.TenantId == tenantId && l.ReturnId == ret.Id && !l.IsDeleted)
                .OrderBy(l => l.LineNo)
                .ToListAsync(ct);

            var revResult = await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"mes_prod_return:{ret.Id}:unaudit:v{ret.Version}",
                SourcePage = "mes_prod_return",
                SourceId = ret.Id,
                SourceNo = ret.ReturnNo,
                Action = "unaudit",
                SeqNo = ret.Version,
                OccurredAt = now,
                Remark = $"反审核退料单 {ret.ReturnNo}",
                Commands = [PostingCommand.Reverse(ret.PostingId.Value, $"反审核退料单 {ret.ReturnNo}")]
            }, ct);

            var lineSideWhId = ret.LineSideWarehouseId ?? wo.LineSideWarehouseId;

            foreach (var line in lines)
            {
                pendingWoUpdates.Add(new ApplyMaterialIssueRequest
                {
                    WorkOrderId = wo.Id,
                    WorkOrderMaterialId = line.WoMaterialId,
                    MaterialId = line.MaterialId,
                    ReturnedQtyDelta = -line.Qty
                });

                await wipService.RecordWipMoveAsync(new RecordWipMoveRequest
                {
                    WorkOrderId = wo.Id,
                    MaterialId = line.MaterialId,
                    UomId = line.UomId,
                    LineSideWarehouseId = lineSideWhId,
                    MoveType = MesWipMoveTypes.ReturnReversal,
                    Qty = line.Qty,
                    SourcePage = "mes_prod_return",
                    SourceId = ret.Id,
                    SourceNo = ret.ReturnNo,
                    PostingId = revResult.PostingId,
                    Remark = $"反审核退料单 {ret.ReturnNo}"
                }, ct);
            }

            ret.DocStatus = MesMaterialDocStatuses.Draft;
            ret.ReversedPostingId = revResult.PostingId;
            ret.AuditedBy = null;
            ret.AuditedAt = null;
            ret.Version += 1;
            ret.UpdatedBy = userId;
            ret.UpdatedAt = now;

            await db.Updateable(ret)
                .UpdateColumns(x => new
                {
                    x.DocStatus,
                    x.ReversedPostingId,
                    x.AuditedBy,
                    x.AuditedAt,
                    x.Version,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);
        }, ct);

        foreach (var woUpdate in pendingWoUpdates)
        {
            await workOrderService.ApplyMaterialIssueAsync(woUpdate, ct);
        }

        return await GetReturnByIdAsync(id, ct);
    }

    public async Task<ProdReturnDto> CancelReturnAsync(long id, CancellationToken ct = default)
    {
        var tenantId = MesMaterialHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var ret = await RequireReturnAsync(tenantId, id, ct);
        MesMaterialHelper.EnsureWarehouseAccess(dataScopeContext, ret.WarehouseId);

        if (ret.DocStatus != MesMaterialDocStatuses.Draft)
        {
            throw new BizException("仅草稿状态的退料单允许取消", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        ret.DocStatus = MesMaterialDocStatuses.Cancelled;
        ret.Version += 1;
        ret.UpdatedBy = currentUser.UserId ?? 0;
        ret.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        await db.Updateable(ret)
            .UpdateColumns(x => new { x.DocStatus, x.Version, x.UpdatedBy, x.UpdatedAt })
            .ExecuteCommandAsync(ct);

        return await GetReturnByIdAsync(id, ct);
    }

    // ==================== 内部辅助方法 ====================

    private async Task ReserveLinesInternalAsync(
        MesProdIssue issue,
        List<MesProdIssueLine> lines,
        long userId,
        DateTime now,
        CancellationToken ct)
    {
        var toReserve = lines.Where(l => l.ReservationId is not > 0).ToList();
        if (toReserve.Count == 0)
        {
            return;
        }

        var reserveRequests = toReserve.Select(l => new ReserveStockRequest
        {
            MaterialId = l.MaterialId,
            WarehouseId = l.WarehouseId,
            LocationId = l.LocationId,
            LotNo = l.LotNo,
            Qty = l.Qty,
            SourcePage = "mes_prod_issue",
            SourceId = issue.Id,
            SourceLineId = l.Id,
            SourceNo = issue.IssueNo,
            Remark = $"生产领料单 {issue.IssueNo} 预留"
        }).ToList();

        var created = await reservationService.ReserveBatchAsync(reserveRequests, ct);
        var byLineId = created.Where(r => r.SourceLineId.HasValue).ToDictionary(r => r.SourceLineId!.Value, r => r.Id);

        foreach (var line in toReserve)
        {
            if (byLineId.TryGetValue(line.Id, out var resId))
            {
                line.ReservationId = resId;
                line.UpdatedBy = userId;
                line.UpdatedAt = now;
                await db.Updateable(line)
                    .UpdateColumns(x => new { x.ReservationId, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    private async Task<(List<MesProdIssueLine> Lines, bool IsOverIssue)> BuildAndValidateIssueLinesAsync(
        long tenantId,
        long headerWarehouseId,
        IReadOnlyList<MesWorkOrderMaterial> woMats,
        IReadOnlyList<SaveProdIssueLineRequest> requestLines,
        CancellationToken ct)
    {
        var matIds = requestLines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var result = new List<MesProdIssueLine>(requestLines.Count);
        var qtyByWoMat = new Dictionary<long, decimal>();
        var woMatMap = woMats.ToDictionary(m => m.Id);

        for (var i = 0; i < requestLines.Count; i++)
        {
            var req = requestLines[i];
            if (req.MaterialId <= 0)
            {
                throw new BizException($"第 {i + 1} 行物料不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (req.Qty <= 0m)
            {
                throw new BizException($"第 {i + 1} 行领料数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (!matMap.TryGetValue(req.MaterialId, out var mat))
            {
                throw new BizException($"第 {i + 1} 行物料不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
            }

            var woMat = MesMaterialHelper.ResolveWorkOrderMaterial(woMats, req.WoMaterialId, req.MaterialId);
            var whId = req.WarehouseId is > 0 ? req.WarehouseId.Value : headerWarehouseId;
            if (whId != headerWarehouseId)
            {
                await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, whId, "行发料仓库", ct);
            }

            var locId = await MesMaterialHelper.ResolveAndValidateLocationAsync(
                db, tenantId, whId, req.LocationId, mat.DefaultLocationId, ct);

            var qty = Math.Round(req.Qty, 6, MidpointRounding.AwayFromZero);
            var uomId = req.UomId is > 0 ? req.UomId.Value : (woMat.UomId > 0 ? woMat.UomId : mat.StockUomId);

            result.Add(new MesProdIssueLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                LineNo = (i + 1) * 10,
                WoMaterialId = woMat.Id,
                MaterialId = req.MaterialId,
                UomId = uomId,
                WarehouseId = whId,
                LocationId = locId,
                LotNo = InventoryLotHelper.NormalizeLotNo(req.LotNo),
                Qty = qty,
                ReservationId = req.ReservationId,
                Remark = NormalizeOptional(req.Remark)
            });

            qtyByWoMat[woMat.Id] = qtyByWoMat.GetValueOrDefault(woMat.Id, 0m) + qty;
        }

        var isOverIssue = false;
        foreach (var (woMatId, docQty) in qtyByWoMat)
        {
            var woMat = woMatMap[woMatId];
            var netIssued = Math.Max(0m, woMat.IssuedQty - woMat.ReturnedQty);
            if (netIssued + docQty > woMat.RequiredQty)
            {
                isOverIssue = true;
                break;
            }
        }

        return (result, isOverIssue);
    }

    private async Task<List<MesProdReturnLine>> BuildAndValidateReturnLinesAsync(
        long tenantId,
        long headerWarehouseId,
        IReadOnlyList<MesWorkOrderMaterial> woMats,
        IReadOnlyList<SaveProdReturnLineRequest> requestLines,
        CancellationToken ct)
    {
        var matIds = requestLines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        var matMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var result = new List<MesProdReturnLine>(requestLines.Count);
        var qtyByWoMat = new Dictionary<long, decimal>();
        var woMatMap = woMats.ToDictionary(m => m.Id);

        for (var i = 0; i < requestLines.Count; i++)
        {
            var req = requestLines[i];
            if (req.MaterialId <= 0)
            {
                throw new BizException($"第 {i + 1} 行物料不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (req.Qty <= 0m)
            {
                throw new BizException($"第 {i + 1} 行退料数量必须大于 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (!matMap.TryGetValue(req.MaterialId, out var mat))
            {
                throw new BizException($"第 {i + 1} 行物料不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
            }

            var woMat = MesMaterialHelper.ResolveWorkOrderMaterial(woMats, req.WoMaterialId, req.MaterialId);
            var whId = req.WarehouseId is > 0 ? req.WarehouseId.Value : headerWarehouseId;
            if (whId != headerWarehouseId)
            {
                await MesMaterialHelper.RequireEnabledWarehouseAsync(db, tenantId, whId, "行退入仓库", ct);
            }

            var locId = await MesMaterialHelper.ResolveAndValidateLocationAsync(
                db, tenantId, whId, req.LocationId, mat.DefaultLocationId, ct);

            var qty = Math.Round(req.Qty, 6, MidpointRounding.AwayFromZero);
            var uomId = req.UomId is > 0 ? req.UomId.Value : (woMat.UomId > 0 ? woMat.UomId : mat.StockUomId);

            result.Add(new MesProdReturnLine
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                LineNo = (i + 1) * 10,
                WoMaterialId = woMat.Id,
                MaterialId = req.MaterialId,
                UomId = uomId,
                WarehouseId = whId,
                LocationId = locId,
                LotNo = InventoryLotHelper.NormalizeLotNo(req.LotNo),
                Qty = qty,
                Remark = NormalizeOptional(req.Remark)
            });

            qtyByWoMat[woMat.Id] = qtyByWoMat.GetValueOrDefault(woMat.Id, 0m) + qty;
        }

        foreach (var (woMatId, docQty) in qtyByWoMat)
        {
            var woMat = woMatMap[woMatId];
            var netIssued = Math.Max(0m, woMat.IssuedQty - woMat.ReturnedQty);
            if (docQty > netIssued)
            {
                throw new BizException(
                    $"退料数量 ({docQty:0.####}) 超过工单净已领量 ({netIssued:0.####})",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        return result;
    }

    private async Task<List<ProdIssueDto>> MapIssueDtosAsync(
        long tenantId,
        IReadOnlyList<MesProdIssue> headers,
        CancellationToken ct)
    {
        if (headers.Count == 0)
        {
            return [];
        }

        var issueIds = headers.Select(h => h.Id).ToList();
        var lines = await db.Queryable<MesProdIssueLine>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && issueIds.Contains(l.IssueId))
            .OrderBy(l => l.LineNo)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var woIds = headers.Select(h => h.WorkOrderId).Distinct().ToList();
        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && !m.IsDeleted && woIds.Contains(m.WorkOrderId))
            .ToListAsync(ct);
        var woMatMap = woMats.ToDictionary(m => m.Id);

        var matIds = lines.Select(l => l.MaterialId).Distinct().ToList();
        var uomIds = lines.Select(l => l.UomId).Where(id => id > 0).Distinct().ToList();
        var whIds = headers.Select(h => h.WarehouseId)
            .Concat(headers.Where(h => h.LineSideWarehouseId is > 0).Select(h => h.LineSideWarehouseId!.Value))
            .Concat(lines.Select(l => l.WarehouseId))
            .Distinct()
            .ToList();
        var locIds = lines.Select(l => l.LocationId).Where(id => id > 0).Distinct().ToList();

        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>().Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id)
            : new Dictionary<long, MdMaterial>();
        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>().Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();
        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>().Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();
        var locMap = locIds.Count > 0
            ? (await db.Queryable<MdLocation>().Where(l => l.TenantId == tenantId && !l.IsDeleted && locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id)
            : new Dictionary<long, MdLocation>();

        var linesByIssue = lines.GroupBy(l => l.IssueId).ToDictionary(g => g.Key, g => g.ToList());

        return headers.Select(h =>
        {
            whMap.TryGetValue(h.WarehouseId, out var wh);
            var lsWh = h.LineSideWarehouseId is > 0 && whMap.TryGetValue(h.LineSideWarehouseId.Value, out var ls) ? ls : null;
            var hLines = linesByIssue.TryGetValue(h.Id, out var list) ? list : [];

            return new ProdIssueDto
            {
                Id = h.Id,
                OrgId = h.OrgId,
                IssueNo = h.IssueNo,
                IssueType = h.IssueType,
                WorkOrderId = h.WorkOrderId,
                WoNo = h.WoNo,
                WarehouseId = h.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LineSideWarehouseId = h.LineSideWarehouseId,
                LineSideWarehouseCode = lsWh?.Code,
                LineSideWarehouseName = lsWh?.Name,
                DocStatus = h.DocStatus,
                IsOverIssue = h.IsOverIssue,
                OverIssueAuthorizedBy = h.OverIssueAuthorizedBy,
                OverIssueReason = h.OverIssueReason,
                PostingId = h.PostingId,
                ReversedPostingId = h.ReversedPostingId,
                AuditedBy = h.AuditedBy,
                AuditedAt = h.AuditedAt,
                Remark = h.Remark,
                Version = h.Version,
                CreatedAt = h.CreatedAt,
                UpdatedAt = h.UpdatedAt,
                Lines = hLines.Select(l =>
                {
                    matMap.TryGetValue(l.MaterialId, out var mat);
                    uomMap.TryGetValue(l.UomId, out var uom);
                    whMap.TryGetValue(l.WarehouseId, out var lWh);
                    locMap.TryGetValue(l.LocationId, out var loc);
                    var woMat = l.WoMaterialId is > 0 && woMatMap.TryGetValue(l.WoMaterialId.Value, out var wm) ? wm : null;

                    return new ProdIssueLineDto
                    {
                        Id = l.Id,
                        IssueId = l.IssueId,
                        LineNo = l.LineNo,
                        WoMaterialId = l.WoMaterialId,
                        MaterialId = l.MaterialId,
                        MaterialCode = mat?.Code ?? string.Empty,
                        MaterialName = mat?.Name ?? string.Empty,
                        UomId = l.UomId,
                        UomCode = uom?.Code ?? string.Empty,
                        UomName = uom?.Name ?? string.Empty,
                        WarehouseId = l.WarehouseId,
                        WarehouseCode = lWh?.Code ?? string.Empty,
                        WarehouseName = lWh?.Name ?? string.Empty,
                        LocationId = l.LocationId,
                        LocationCode = loc?.Code ?? string.Empty,
                        LocationName = loc?.Name ?? string.Empty,
                        LotNo = l.LotNo,
                        Qty = l.Qty,
                        RequiredQty = woMat?.RequiredQty ?? 0m,
                        AlreadyIssuedNetQty = woMat is null ? 0m : Math.Max(0m, woMat.IssuedQty - woMat.ReturnedQty),
                        ReservationId = l.ReservationId,
                        Remark = l.Remark
                    };
                }).ToList()
            };
        }).ToList();
    }

    private async Task<List<ProdReturnDto>> MapReturnDtosAsync(
        long tenantId,
        IReadOnlyList<MesProdReturn> headers,
        CancellationToken ct)
    {
        if (headers.Count == 0)
        {
            return [];
        }

        var returnIds = headers.Select(h => h.Id).ToList();
        var lines = await db.Queryable<MesProdReturnLine>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && returnIds.Contains(l.ReturnId))
            .OrderBy(l => l.LineNo)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var matIds = lines.Select(l => l.MaterialId).Distinct().ToList();
        var uomIds = lines.Select(l => l.UomId).Where(id => id > 0).Distinct().ToList();
        var whIds = headers.Select(h => h.WarehouseId)
            .Concat(headers.Where(h => h.LineSideWarehouseId is > 0).Select(h => h.LineSideWarehouseId!.Value))
            .Concat(lines.Select(l => l.WarehouseId))
            .Distinct()
            .ToList();
        var locIds = lines.Select(l => l.LocationId).Where(id => id > 0).Distinct().ToList();

        var matMap = matIds.Count > 0
            ? (await db.Queryable<MdMaterial>().Where(m => m.TenantId == tenantId && !m.IsDeleted && matIds.Contains(m.Id)).ToListAsync(ct)).ToDictionary(m => m.Id)
            : new Dictionary<long, MdMaterial>();
        var uomMap = uomIds.Count > 0
            ? (await db.Queryable<MdUom>().Where(u => u.TenantId == tenantId && !u.IsDeleted && uomIds.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id)
            : new Dictionary<long, MdUom>();
        var whMap = whIds.Count > 0
            ? (await db.Queryable<MdWarehouse>().Where(w => w.TenantId == tenantId && !w.IsDeleted && whIds.Contains(w.Id)).ToListAsync(ct)).ToDictionary(w => w.Id)
            : new Dictionary<long, MdWarehouse>();
        var locMap = locIds.Count > 0
            ? (await db.Queryable<MdLocation>().Where(l => l.TenantId == tenantId && !l.IsDeleted && locIds.Contains(l.Id)).ToListAsync(ct)).ToDictionary(l => l.Id)
            : new Dictionary<long, MdLocation>();

        var linesByReturn = lines.GroupBy(l => l.ReturnId).ToDictionary(g => g.Key, g => g.ToList());

        return headers.Select(h =>
        {
            whMap.TryGetValue(h.WarehouseId, out var wh);
            var lsWh = h.LineSideWarehouseId is > 0 && whMap.TryGetValue(h.LineSideWarehouseId.Value, out var ls) ? ls : null;
            var hLines = linesByReturn.TryGetValue(h.Id, out var list) ? list : [];

            return new ProdReturnDto
            {
                Id = h.Id,
                OrgId = h.OrgId,
                ReturnNo = h.ReturnNo,
                WorkOrderId = h.WorkOrderId,
                WoNo = h.WoNo,
                WarehouseId = h.WarehouseId,
                WarehouseCode = wh?.Code ?? string.Empty,
                WarehouseName = wh?.Name ?? string.Empty,
                LineSideWarehouseId = h.LineSideWarehouseId,
                LineSideWarehouseCode = lsWh?.Code,
                LineSideWarehouseName = lsWh?.Name,
                NeedInspect = h.NeedInspect,
                InspectPassed = h.InspectPassed,
                InspectedBy = h.InspectedBy,
                InspectedAt = h.InspectedAt,
                InspectRemark = h.InspectRemark,
                DocStatus = h.DocStatus,
                PostingId = h.PostingId,
                ReversedPostingId = h.ReversedPostingId,
                AuditedBy = h.AuditedBy,
                AuditedAt = h.AuditedAt,
                Remark = h.Remark,
                Version = h.Version,
                CreatedAt = h.CreatedAt,
                UpdatedAt = h.UpdatedAt,
                Lines = hLines.Select(l =>
                {
                    matMap.TryGetValue(l.MaterialId, out var mat);
                    uomMap.TryGetValue(l.UomId, out var uom);
                    whMap.TryGetValue(l.WarehouseId, out var lWh);
                    locMap.TryGetValue(l.LocationId, out var loc);

                    return new ProdReturnLineDto
                    {
                        Id = l.Id,
                        ReturnId = l.ReturnId,
                        LineNo = l.LineNo,
                        WoMaterialId = l.WoMaterialId,
                        MaterialId = l.MaterialId,
                        MaterialCode = mat?.Code ?? string.Empty,
                        MaterialName = mat?.Name ?? string.Empty,
                        UomId = l.UomId,
                        UomCode = uom?.Code ?? string.Empty,
                        UomName = uom?.Name ?? string.Empty,
                        WarehouseId = l.WarehouseId,
                        WarehouseCode = lWh?.Code ?? string.Empty,
                        WarehouseName = lWh?.Name ?? string.Empty,
                        LocationId = l.LocationId,
                        LocationCode = loc?.Code ?? string.Empty,
                        LocationName = loc?.Name ?? string.Empty,
                        LotNo = l.LotNo,
                        Qty = l.Qty,
                        Remark = l.Remark
                    };
                }).ToList()
            };
        }).ToList();
    }

    private async Task<MesWorkOrder> RequireWorkOrderAsync(long tenantId, long workOrderId, CancellationToken ct)
        => await db.Queryable<MesWorkOrder>()
               .Where(w => w.Id == workOrderId && w.TenantId == tenantId && !w.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("生产工单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesProdIssue> RequireIssueAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesProdIssue>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("生产领/补料单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task<MesProdReturn> RequireReturnAsync(long tenantId, long id, CancellationToken ct)
        => await db.Queryable<MesProdReturn>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException("生产退料单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

    private async Task EnsureIssueUnauditAllowedAsync(
        long tenantId,
        MesWorkOrder wo,
        IReadOnlyList<MesProdIssueLine> lines,
        CancellationToken ct)
    {
        if (db.DbMaintenance.IsAnyTable("mes_completion_receipt", false))
        {
            var auditedReceipts = await db.Queryable<MesCompletionReceipt>()
                .Where(r => r.TenantId == tenantId
                            && !r.IsDeleted
                            && r.WorkOrderId == wo.Id
                            && r.DocStatus == MesCompletionDocStatuses.Audited)
                .OrderBy(r => r.ReceiptNo)
                .Select(r => r.ReceiptNo)
                .ToListAsync(ct);

            if (auditedReceipts.Count > 0)
            {
                var receiptList = string.Join("、", auditedReceipts.Distinct());
                throw new BizException(
                    $"工单「{wo.WoNo}」存在已审核完工入库单（{receiptList}），禁止反审核领/补料单，请先反审核完工入库单",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        if (!db.DbMaintenance.IsAnyTable("mes_report", false))
        {
            return;
        }

        var allReports = await db.Queryable<MesReport>()
            .Where(r => r.TenantId == tenantId
                        && !r.IsDeleted
                        && r.WorkOrderId == wo.Id
                        && !r.IsReversed)
            .OrderBy(r => r.ReportNo)
            .ToListAsync(ct);

        var activeReports = allReports
            .Where(r => string.Equals(r.ActionType, MesReportActionTypes.Complete, StringComparison.OrdinalIgnoreCase)
                        && (r.GoodQty + r.NgQty + r.ScrapQty) > 0m)
            .ToList();

        if (activeReports.Count == 0)
        {
            return;
        }

        var reportedQty = activeReports
            .GroupBy(r => r.WoOperationId)
            .Max(g => g.Sum(r => r.GoodQty + r.NgQty + r.ScrapQty));

        var woMats = await db.Queryable<MesWorkOrderMaterial>()
            .Where(m => m.TenantId == tenantId && m.WorkOrderId == wo.Id && !m.IsDeleted)
            .ToListAsync(ct);

        if (woMats.Count == 0)
        {
            return;
        }

        var woMatMap = woMats.ToDictionary(m => m.Id);
        var thisQtyByWoMat = new Dictionary<long, decimal>();
        foreach (var line in lines)
        {
            var woMat = line.WoMaterialId is > 0 && woMatMap.TryGetValue(line.WoMaterialId.Value, out var found)
                ? found
                : woMats.FirstOrDefault(m => m.MaterialId == line.MaterialId);

            if (woMat is null)
            {
                continue;
            }

            thisQtyByWoMat[woMat.Id] = thisQtyByWoMat.GetValueOrDefault(woMat.Id, 0m) + line.Qty;
        }

        var pickEntries = thisQtyByWoMat
            .Where(kv => string.Equals(woMatMap[kv.Key].IssueMode, BomIssueModes.Pick, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (pickEntries.Count == 0)
        {
            return;
        }

        var checkMatIds = pickEntries.Select(kv => woMatMap[kv.Key].MaterialId).Distinct().ToList();
        var matCodeMap = (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && checkMatIds.Contains(m.Id))
                .Select(m => new { m.Id, m.Code })
                .ToListAsync(ct))
            .ToDictionary(m => m.Id, m => m.Code);

        var reportNos = string.Join("、", activeReports.Select(r => r.ReportNo).Distinct());
        foreach (var (woMatId, thisQty) in pickEntries)
        {
            var woMat = woMatMap[woMatId];
            var netIssuedAfter = Math.Round(woMat.IssuedQty - woMat.ReturnedQty - thisQty, 6, MidpointRounding.AwayFromZero);
            var theoreticalRequired = Math.Round(woMat.UnitQty * (1m + woMat.ScrapRate) * reportedQty, 6, MidpointRounding.AwayFromZero);

            if (theoreticalRequired > 0m && netIssuedAfter < theoreticalRequired)
            {
                var matCode = matCodeMap.GetValueOrDefault(woMat.MaterialId, woMat.MaterialId.ToString());
                throw new BizException(
                    $"工单「{wo.WoNo}」存在未冲回的完工报工记录（{reportNos}），子件「{matCode}」反审核后净领料量（{netIssuedAfter:0.####}）将小于已报工产出所需理论投料量（{theoreticalRequired:0.####}），请先冲回报工单后再反审核领料",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
