using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// 质量异常单（NC）服务实现（S8 B8-01）：支持手工/来源单自动生成、可选联动库存质量冻结、处置关闭及一键升级 CAPA/8D。
/// </summary>
public sealed class QmNcService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDbLockManager dbLockManager,
    IInventoryPostingKernel postingKernel,
    ISerialNumberGenerator serialGenerator,
    IQmCapaService capaService,
    TimeProvider? timeProvider = null,
    IServiceProvider? serviceProvider = null) : IQmNcService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private long ResolveTenantId() => currentTenant.TenantId ?? currentUser.TenantId ?? 0;
    private long ResolveUserId() => currentUser.UserId ?? throw new UnauthorizedAccessException("未识别当前登录用户");

    public async Task<PagedResult<NcDto>> GetPageAsync(NcPageQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = ResolveTenantId();
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize < 1 ? 20 : query.PageSize > 200 ? 200 : query.PageSize;

        var stage = string.IsNullOrWhiteSpace(query.SourceStage) ? null : QmsNcSourceStages.Normalize(query.SourceStage);
        var severity = string.IsNullOrWhiteSpace(query.Severity) ? null : QmsNcSeverities.Normalize(query.Severity);
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : QmsNcStatuses.Normalize(query.Status);
        var keyword = query.Keyword?.Trim();

        List<long>? matchedMaterialIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            matchedMaterialIds = await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && (m.Code.Contains(keyword) || m.Name.Contains(keyword)))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var sugarQuery = db.Queryable<QmNonconformance>()
            .Where(x => x.TenantId == tenantId && !x.IsDeleted)
            .WhereIF(!string.IsNullOrEmpty(stage), x => x.SourceStage == stage)
            .WhereIF(!string.IsNullOrEmpty(severity), x => x.Severity == severity)
            .WhereIF(!string.IsNullOrEmpty(status), x => x.Status == status)
            .WhereIF(query.MaterialId is > 0, x => x.MaterialId == query.MaterialId!.Value)
            .WhereIF(query.PartnerId is > 0, x => x.PartnerId == query.PartnerId!.Value)
            .WhereIF(query.StartDate.HasValue, x => x.CreatedAt >= query.StartDate!.Value)
            .WhereIF(query.EndDate.HasValue, x => x.CreatedAt <= query.EndDate!.Value)
            .WhereIF(!string.IsNullOrEmpty(keyword), x =>
                x.NcNo.Contains(keyword!)
                || (x.SourceDocNo != null && x.SourceDocNo.Contains(keyword!))
                || (x.LotNo != null && x.LotNo.Contains(keyword!))
                || (x.DefectCode != null && x.DefectCode.Contains(keyword!))
                || (x.DefectName != null && x.DefectName.Contains(keyword!))
                || (matchedMaterialIds != null && matchedMaterialIds.Contains(x.MaterialId)))
            .OrderByDescending(x => x.CreatedAt)
            .OrderByDescending(x => x.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(page, pageSize, total, ct);
        var items = await MapDtosAsync(rows, tenantId, ct);

        return new PagedResult<NcDto>
        {
            Items = items,
            Total = total.Value,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<NcDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var entity = await RequireNcAsync(id, tenantId, ct);
        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<NcDto> CreateAsync(CreateNcRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var orgId = currentUser.OrgId ?? 0;

        var stage = QmsNcSourceStages.Normalize(request.SourceStage);
        if (!QmsNcSourceStages.IsValid(stage))
            throw new BizException($"无效的来源阶段 '{request.SourceStage}'，仅支持 IQC / IPQC / FQC / OQC / CustomerComplaint", 422, 422);

        var severity = QmsNcSeverities.Normalize(request.Severity);
        if (!QmsNcSeverities.IsValid(severity))
            throw new BizException($"无效的严重程度 '{request.Severity}'，仅支持 critical / major / minor", 422, 422);

        if (request.MaterialId <= 0)
            throw new BizException("必须指定有效的物料", 422, 422);

        if (request.DefectQty <= 0)
            throw new BizException("不良数量必须大于 0", 422, 422);

        var matExists = await db.Queryable<MdMaterial>()
            .AnyAsync(m => m.Id == request.MaterialId && m.TenantId == tenantId && !m.IsDeleted, ct);
        if (!matExists)
            throw new BizException("指定的物料不存在", 422, 422);

        if (request.PartnerId is > 0)
        {
            var partnerExists = await db.Queryable<MdPartner>()
                .AnyAsync(p => p.Id == request.PartnerId.Value && p.TenantId == tenantId && !p.IsDeleted, ct);
            if (!partnerExists)
                throw new BizException("指定的往来单位不存在", 422, 422);
        }

        if (request.FreezeLockId is > 0)
        {
            var lockExists = await db.Queryable<InvLock>()
                .AnyAsync(l => l.Id == request.FreezeLockId.Value && l.TenantId == tenantId && !l.IsDeleted, ct);
            if (!lockExists)
                throw new BizException("关联的库存锁定记录不存在", 422, 422);
        }

        if (request.ReviewId is > 0)
        {
            var reviewExists = await db.Queryable<QmNonconformingReview>()
                .AnyAsync(r => r.Id == request.ReviewId.Value && r.TenantId == tenantId && !r.IsDeleted, ct);
            if (!reviewExists)
                throw new BizException("关联的不合格品评审单不存在", 422, 422);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmNonconformance created = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var ncNo = string.IsNullOrWhiteSpace(request.NcNo)
                ? await serialGenerator.NextAsync(
                    tenantId,
                    QmsClosedLoopNumberRules.NcNo,
                    (code, token) => db.Queryable<QmNonconformance>().AnyAsync(x => x.TenantId == tenantId && x.NcNo == code && !x.IsDeleted, token),
                    QmsClosedLoopNumberRules.DefaultNcPattern,
                    ct)
                : request.NcNo.Trim();

            var duplicate = await db.Queryable<QmNonconformance>()
                .AnyAsync(x => x.TenantId == tenantId && x.NcNo == ncNo && !x.IsDeleted, ct);
            if (duplicate)
                throw new BizException($"异常单号 '{ncNo}' 已存在", 422, 422);

            created = new QmNonconformance
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                OrgId = orgId,
                CreatedBy = userId,
                CreatedAt = now,
                UpdatedBy = userId,
                UpdatedAt = now,
                IsDeleted = false,
                NcNo = ncNo,
                SourceStage = stage,
                SourceDocPage = NormalizeOptional(request.SourceDocPage),
                SourceDocId = request.SourceDocId is > 0 ? request.SourceDocId : null,
                SourceDocNo = NormalizeOptional(request.SourceDocNo),
                Severity = severity,
                MaterialId = request.MaterialId,
                PartnerId = request.PartnerId is > 0 ? request.PartnerId : null,
                LotNo = NormalizeOptional(request.LotNo),
                WarehouseId = request.WarehouseId is > 0 ? request.WarehouseId : null,
                LocationId = request.LocationId is > 0 ? request.LocationId : null,
                DefectQty = Math.Round(request.DefectQty, 6, MidpointRounding.AwayFromZero),
                DefectCode = NormalizeOptional(request.DefectCode),
                DefectName = NormalizeOptional(request.DefectName),
                Description = NormalizeOptional(request.Description),
                Status = QmsNcStatuses.Open,
                FreezeLockId = request.FreezeLockId is > 0 ? request.FreezeLockId : null,
                ReviewId = request.ReviewId is > 0 ? request.ReviewId : null,
                OwnerUserId = request.OwnerUserId is > 0 ? request.OwnerUserId : userId,
                DueDate = request.DueDate
            };

            await db.Insertable(created).ExecuteCommandAsync(ct);

            if (request.CreateInventoryFreeze && !created.FreezeLockId.HasValue)
            {
                created.FreezeLockId = await ExecuteFreezeLockForNcAsync(created, userId, now, ct);
                await db.Updateable(created)
                    .UpdateColumns(x => new { x.FreezeLockId, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }, ct);

        return (await MapDtosAsync([created], tenantId, ct))[0];
    }

    public async Task<NcDto> CreateFromSourceAsync(CreateNcFromSourceRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();

        var sourcePage = request.SourceDocPage?.Trim().ToLowerInvariant();
        if (request.ReviewId is > 0 || sourcePage == "qm_nonconforming_review")
        {
            var reviewId = request.ReviewId ?? request.SourceDocId ?? 0;
            var review = await db.Queryable<QmNonconformingReview>()
                .Where(r => r.Id == reviewId && r.TenantId == tenantId && !r.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"不合格品评审单 {reviewId} 不存在", 404, 404);

            return await CreateAsync(new CreateNcRequest
            {
                SourceStage = QmsNcSourceStages.IsValid(request.SourceStage) ? request.SourceStage! : QmsNcSourceStages.Iqc,
                SourceDocPage = "qm_nonconforming_review",
                SourceDocId = review.Id,
                SourceDocNo = review.ReviewNo,
                Severity = request.Severity ?? QmsNcSeverities.Major,
                MaterialId = review.MaterialId,
                PartnerId = review.PartnerId,
                LotNo = review.LotNo,
                WarehouseId = review.WarehouseId,
                LocationId = review.LocationId,
                DefectQty = review.Qty > 0 ? review.Qty : 1m,
                DefectCode = request.DefectCode,
                DefectName = request.DefectName,
                Description = request.Description ?? review.DefectDesc ?? $"来源评审单 {review.ReviewNo}（IQC {review.IqcDocNo}）",
                FreezeLockId = request.FreezeLockId ?? review.LockId,
                ReviewId = review.Id,
                OwnerUserId = request.OwnerUserId,
                DueDate = request.DueDate,
                CreateInventoryFreeze = request.CreateInventoryFreeze && !review.LockId.HasValue
            }, ct);
        }

        if (sourcePage is PurchaseDocTypes.Iqc or "wms_pur_iqc")
        {
            if (request.SourceDocId is not > 0)
                throw new BizException("必须指定来料检验单 ID", 422, 422);

            var header = await db.Queryable<WmsPurIqcHeader>()
                .Where(h => h.Id == request.SourceDocId.Value && h.TenantId == tenantId && !h.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"来料检验单 {request.SourceDocId.Value} 不存在", 404, 404);

            var lines = await db.Queryable<WmsPurIqcLine>()
                .Where(l => l.HeaderId == header.Id && l.TenantId == tenantId && !l.IsDeleted)
                .OrderBy(l => l.Sort)
                .OrderBy(l => l.Id)
                .ToListAsync(ct);

            var line = request.SourceLineId is > 0
                ? lines.FirstOrDefault(l => l.Id == request.SourceLineId.Value)
                : lines.FirstOrDefault(l => l.UnqualifiedQty > 0) ?? lines.FirstOrDefault();

            if (line is null)
                throw new BizException("来料检验单缺少明细行，无法自动生成异常单", 422, 422);

            var defectId = line.DefectId ?? header.DefectId;
            string? defectCode = request.DefectCode;
            string? defectName = request.DefectName;
            string severity = request.Severity ?? QmsNcSeverities.Major;

            if (defectId is > 0)
            {
                var defect = await db.Queryable<QmDefect>()
                    .Where(d => d.Id == defectId.Value && d.TenantId == tenantId && !d.IsDeleted)
                    .FirstAsync(ct);
                if (defect is not null)
                {
                    defectCode ??= defect.Code;
                    defectName ??= defect.Name;
                    if (string.IsNullOrWhiteSpace(request.Severity))
                    {
                        severity = defect.Level;
                    }
                }
            }

            long? matchedLockId = request.FreezeLockId;
            if (!matchedLockId.HasValue)
            {
                matchedLockId = await db.Queryable<InvLock>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted
                             && l.MaterialId == line.MaterialId
                             && l.Status != InventoryLockStatuses.Released
                             && (l.SourceId == header.Id || l.SourceNo == header.DocNo))
                    .OrderByDescending(l => l.Id)
                    .Select(l => (long?)l.Id)
                    .FirstAsync(ct);
            }

            long? matchedReviewId = await db.Queryable<QmNonconformingReview>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.IqcId == header.Id && r.IqcLineId == line.Id)
                .OrderByDescending(r => r.Id)
                .Select(r => (long?)r.Id)
                .FirstAsync(ct);

            var qty = line.UnqualifiedQty > 0 ? line.UnqualifiedQty : (line.InspectQty > 0 ? line.InspectQty : line.Qty);

            return await CreateAsync(new CreateNcRequest
            {
                SourceStage = QmsNcSourceStages.Iqc,
                SourceDocPage = PurchaseDocTypes.Iqc,
                SourceDocId = header.Id,
                SourceDocNo = header.DocNo,
                Severity = severity,
                MaterialId = line.MaterialId,
                PartnerId = header.PartnerId,
                LotNo = line.LotNo,
                WarehouseId = line.WarehouseId ?? header.WarehouseId,
                LocationId = line.LocationId,
                DefectQty = qty > 0 ? qty : 1m,
                DefectCode = defectCode,
                DefectName = defectName,
                Description = request.Description ?? line.DefectDesc ?? header.DefectDesc ?? $"来源来料检验单 {header.DocNo}",
                FreezeLockId = matchedLockId,
                ReviewId = matchedReviewId,
                OwnerUserId = request.OwnerUserId,
                DueDate = request.DueDate,
                CreateInventoryFreeze = request.CreateInventoryFreeze && !matchedLockId.HasValue
            }, ct);
        }

        if (request.FreezeLockId is > 0 || sourcePage == "inv_lock")
        {
            var lockId = request.FreezeLockId ?? request.SourceDocId ?? 0;
            var invLock = await db.Queryable<InvLock>()
                .Where(l => l.Id == lockId && l.TenantId == tenantId && !l.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"库存冻结记录 {lockId} 不存在", 404, 404);

            return await CreateAsync(new CreateNcRequest
            {
                SourceStage = QmsNcSourceStages.IsValid(request.SourceStage) ? request.SourceStage! : QmsNcSourceStages.Iqc,
                SourceDocPage = "inv_lock",
                SourceDocId = invLock.Id,
                SourceDocNo = invLock.SourceNo ?? $"LOCK-{invLock.Id}",
                Severity = request.Severity ?? QmsNcSeverities.Major,
                MaterialId = invLock.MaterialId,
                LotNo = invLock.LotNo,
                WarehouseId = invLock.WarehouseId,
                LocationId = invLock.LocationId,
                DefectQty = invLock.Qty > 0 ? invLock.Qty : 1m,
                DefectCode = request.DefectCode,
                DefectName = request.DefectName,
                Description = request.Description ?? invLock.DetailReason ?? $"来源库存冻结记录 #{invLock.Id}",
                FreezeLockId = invLock.Id,
                OwnerUserId = request.OwnerUserId,
                DueDate = request.DueDate,
                CreateInventoryFreeze = false
            }, ct);
        }

        throw new BizException("不支持的来源类型，仅支持 qm_nonconforming_review、pur_iqc 或 inv_lock", 422, 422);
    }

    public async Task<NcDto> UpdateAsync(long id, UpdateNcRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();

        var severity = QmsNcSeverities.Normalize(request.Severity);
        if (!QmsNcSeverities.IsValid(severity))
            throw new BizException($"无效的严重程度 '{request.Severity}'", 422, 422);
        if (request.DefectQty <= 0)
            throw new BizException("不良数量必须大于 0", 422, 422);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmNonconformance entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nc", [id], ct);
            entity = await RequireNcAsync(id, tenantId, ct);

            if (entity.Status is QmsNcStatuses.Disposed or QmsNcStatuses.Closed)
                throw new BizException($"异常单「{entity.NcNo}」当前状态为 {entity.Status}，不可修改", 422, 422);

            entity.Severity = severity;
            entity.LotNo = NormalizeOptional(request.LotNo);
            entity.WarehouseId = request.WarehouseId is > 0 ? request.WarehouseId : null;
            entity.LocationId = request.LocationId is > 0 ? request.LocationId : null;
            entity.DefectQty = Math.Round(request.DefectQty, 6, MidpointRounding.AwayFromZero);
            entity.DefectCode = NormalizeOptional(request.DefectCode);
            entity.DefectName = NormalizeOptional(request.DefectName);
            entity.Description = NormalizeOptional(request.Description);
            entity.OwnerUserId = request.OwnerUserId is > 0 ? request.OwnerUserId : entity.OwnerUserId;
            entity.DueDate = request.DueDate;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity).ExecuteCommandAsync(ct);
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<NcDto> StartReviewAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmNonconformance entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nc", [id], ct);
            entity = await RequireNcAsync(id, tenantId, ct);

            if (entity.Status != QmsNcStatuses.Open)
                throw new BizException($"异常单「{entity.NcNo}」当前状态为 {entity.Status}，仅 Open 状态可进入评审", 422, 422);

            entity.Status = QmsNcStatuses.UnderReview;
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(x => new { x.Status, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<NcDto> DisposeAsync(long id, DisposeNcRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();

        var disposition = QmsNcDispositions.Normalize(request.Disposition);
        if (!QmsNcDispositions.IsValid(disposition))
            throw new BizException("处置方式无效，仅支持 return / concession / scrap / rework / sort", 422, 422);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmNonconformance entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nc", [id], ct);
            entity = await RequireNcAsync(id, tenantId, ct);

            if (entity.Status is QmsNcStatuses.Disposed or QmsNcStatuses.Closed)
                throw new BizException($"异常单「{entity.NcNo}」当前状态为 {entity.Status}，不可重复处置", 422, 422);

            entity.Status = QmsNcStatuses.Disposed;
            entity.Disposition = disposition;
            entity.DispositionReason = NormalizeOptional(request.Reason);
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(x => new { x.Status, x.Disposition, x.DispositionReason, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);

            if (entity.ReviewId is > 0
                && disposition is QmsNcDispositions.Return or QmsNcDispositions.Concession or QmsNcDispositions.Scrap
                && db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false))
            {
                var reviewService = serviceProvider?.GetService(typeof(INonconformingReviewService)) as INonconformingReviewService;
                if (reviewService is not null)
                {
                    var linkedReview = await db.Queryable<QmNonconformingReview>()
                        .Where(r => r.Id == entity.ReviewId.Value && r.TenantId == tenantId && !r.IsDeleted)
                        .FirstAsync(ct);
                    if (linkedReview is not null
                        && string.Equals(linkedReview.Status, NonconformingReviewStatuses.Pending, StringComparison.OrdinalIgnoreCase))
                    {
                        var disposeReason = string.IsNullOrWhiteSpace(entity.DispositionReason)
                            ? $"异常单 {entity.NcNo} 联动处置"
                            : entity.DispositionReason;
                        await reviewService.DisposeAsync(
                            linkedReview.Id,
                            new DisposeNonconformingRequest
                            {
                                Disposition = disposition,
                                Reason = disposeReason
                            },
                            ct);
                    }
                }
            }
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<NcDto> CloseAsync(long id, CloseNcRequest? request = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmNonconformance entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nc", [id], ct);
            entity = await RequireNcAsync(id, tenantId, ct);

            if (entity.Status == QmsNcStatuses.Closed)
                throw new BizException($"异常单「{entity.NcNo}」已关闭", 422, 422);

            if (entity.Status != QmsNcStatuses.Disposed || string.IsNullOrWhiteSpace(entity.Disposition))
                throw new BizException($"异常单「{entity.NcNo}」尚未完成处置，无法关闭", 422, 422);

            QmNonconformingReview? linkedReview = null;
            if (entity.ReviewId is > 0 && db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false))
            {
                linkedReview = await db.Queryable<QmNonconformingReview>()
                    .Where(r => r.Id == entity.ReviewId.Value && r.TenantId == tenantId && !r.IsDeleted)
                    .FirstAsync(ct);
                if (linkedReview is not null
                    && string.Equals(linkedReview.Status, NonconformingReviewStatuses.Pending, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException(
                        $"异常单「{entity.NcNo}」关联的不合格品评审单「{linkedReview.ReviewNo}」仍为待处置状态，请先完成评审单 {linkedReview.ReviewNo} 处置执行",
                        422,
                        422);
                }
            }

            var lockIdToCheck = entity.FreezeLockId ?? linkedReview?.LockId;
            if (lockIdToCheck is > 0
                && (entity.ReviewId is > 0
                    || entity.Disposition is QmsNcDispositions.Return or QmsNcDispositions.Concession or QmsNcDispositions.Scrap))
            {
                var lockRow = await db.Queryable<InvLock>()
                    .Where(l => l.Id == lockIdToCheck.Value && l.TenantId == tenantId && !l.IsDeleted)
                    .FirstAsync(ct);
                if (lockRow is not null
                    && !string.Equals(lockRow.Status, InventoryLockStatuses.Released, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException(
                        $"异常单「{entity.NcNo}」关联的库存冻结尚未解除（当前状态：{lockRow.Status}），请先完成退货/报废/让步审核以解除库存冻结",
                        422,
                        422);
                }
            }

            entity.Status = QmsNcStatuses.Closed;
            entity.ClosedBy = userId;
            entity.ClosedAt = now;
            if (!string.IsNullOrWhiteSpace(request?.Remark))
            {
                entity.DispositionReason = string.IsNullOrWhiteSpace(entity.DispositionReason)
                    ? request.Remark.Trim()
                    : $"{entity.DispositionReason} | 关闭备注：{request.Remark.Trim()}";
            }
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(x => new { x.Status, x.ClosedBy, x.ClosedAt, x.DispositionReason, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<NcDto> FreezeInventoryAsync(long id, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        QmNonconformance entity = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nc", [id], ct);
            entity = await RequireNcAsync(id, tenantId, ct);

            if (entity.FreezeLockId is > 0)
                throw new BizException($"异常单「{entity.NcNo}」已关联库存冻结记录 #{entity.FreezeLockId.Value}", 422, 422);

            entity.FreezeLockId = await ExecuteFreezeLockForNcAsync(entity, userId, now, ct);
            entity.UpdatedBy = userId;
            entity.UpdatedAt = now;

            await db.Updateable(entity)
                .UpdateColumns(x => new { x.FreezeLockId, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return (await MapDtosAsync([entity], tenantId, ct))[0];
    }

    public async Task<CapaDto> EscalateToCapaAsync(long id, EscalateNcToCapaRequest? request = null, CancellationToken ct = default)
    {
        var tenantId = ResolveTenantId();
        var userId = ResolveUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        QmNonconformance nc = default!;
        CapaDto capa = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nc", [id], ct);
            nc = await RequireNcAsync(id, tenantId, ct);

            if (nc.CapaId is > 0)
                throw new BizException($"异常单「{nc.NcNo}」已升级关联 CAPA #{nc.CapaId.Value}", 422, 422);

            var title = !string.IsNullOrWhiteSpace(request?.Title)
                ? request.Title.Trim()
                : $"[NC升级] {nc.NcNo} {(nc.DefectName ?? nc.DefectCode ?? nc.SourceStage)}";

            capa = await capaService.CreateAsync(new CreateCapaRequest
            {
                NcId = nc.Id,
                Title = title,
                ProblemDesc = request?.ProblemDesc ?? nc.Description ?? $"来源异常单 {nc.NcNo}（阶段：{nc.SourceStage}，不良数量：{nc.DefectQty}）",
                ContainmentAction = request?.ContainmentAction,
                OwnerUserId = request?.OwnerUserId ?? nc.OwnerUserId ?? userId,
                DueDate = request?.DueDate ?? nc.DueDate
            }, ct);

            nc.CapaId = capa.Id;
            if (nc.Status == QmsNcStatuses.Open)
            {
                nc.Status = QmsNcStatuses.UnderReview;
            }
            nc.UpdatedBy = userId;
            nc.UpdatedAt = now;

            await db.Updateable(nc)
                .UpdateColumns(x => new { x.CapaId, x.Status, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
        }, ct);

        return capa;
    }

    private async Task<long> ExecuteFreezeLockForNcAsync(QmNonconformance nc, long userId, DateTime now, CancellationToken ct)
    {
        if (nc.WarehouseId is not > 0 || nc.LocationId is not > 0)
            throw new BizException("创建库存质量冻结必须先指定仓库与库位", 422, 422);

        if (nc.DefectQty <= 0)
            throw new BizException("不良数量必须大于 0 才可创建库存质量冻结", 422, 422);

        var key = new InventoryDimensionKey(
            nc.MaterialId,
            nc.WarehouseId.Value,
            nc.LocationId.Value,
            nc.LotNo);

        var detail = $"质量异常单 {nc.NcNo} 质量冻结：{(nc.DefectName ?? nc.Description ?? nc.SourceStage)}";
        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"qm_nc:{nc.Id}:freeze:{Guid.NewGuid():N}",
            SourcePage = "qm_nc",
            SourceId = nc.Id,
            SourceNo = nc.NcNo,
            Action = "nc_freeze",
            OccurredAt = now,
            Remark = detail,
            Commands =
            [
                PostingCommand.Lock(
                    key,
                    nc.DefectQty,
                    InventoryLockReasons.QcUnqualified,
                    detail,
                    remark: detail)
            ]
        }, ct);

        var lockId = batchResult.CommandResults.FirstOrDefault()?.LockId;
        if (lockId is not > 0)
            throw new BizException("创建库存质量冻结失败，未返回有效锁定记录 ID", 500, 500);

        return lockId.Value;
    }

    private async Task<QmNonconformance> RequireNcAsync(long id, long tenantId, CancellationToken ct)
        => await db.Queryable<QmNonconformance>()
               .Where(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted)
               .FirstAsync(ct)
           ?? throw new BizException($"质量异常单 {id} 不存在", 404, 404);

    private async Task<List<NcDto>> MapDtosAsync(List<QmNonconformance> rows, long tenantId, CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var partnerIds = rows.Where(r => r.PartnerId is > 0).Select(r => r.PartnerId!.Value).Distinct().ToList();
        var whIds = rows.Where(r => r.WarehouseId is > 0).Select(r => r.WarehouseId!.Value).Distinct().ToList();
        var locIds = rows.Where(r => r.LocationId is > 0).Select(r => r.LocationId!.Value).Distinct().ToList();
        var userIds = rows.Where(r => r.OwnerUserId is > 0).Select(r => r.OwnerUserId!.Value).Distinct().ToList();
        var lockIds = rows.Where(r => r.FreezeLockId is > 0).Select(r => r.FreezeLockId!.Value).Distinct().ToList();
        var reviewIds = rows.Where(r => r.ReviewId is > 0).Select(r => r.ReviewId!.Value).Distinct().ToList();
        var capaIds = rows.Where(r => r.CapaId is > 0).Select(r => r.CapaId!.Value).Distinct().ToList();

        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id) && !m.IsDeleted).ToListAsync(ct))
            .ToDictionary(m => m.Id);

        var partnerMap = partnerIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id) && !p.IsDeleted).ToListAsync(ct))
                .ToDictionary(p => p.Id, p => p.Name);

        var whMap = whIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id) && !w.IsDeleted).ToListAsync(ct))
                .ToDictionary(w => w.Id, w => w.Name);

        var locMap = locIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id) && !l.IsDeleted).ToListAsync(ct))
                .ToDictionary(l => l.Id, l => l.Name);

        Dictionary<long, string> userMap;
        using (db.WithoutDataScopeFilter())
        {
            userMap = userIds.Count == 0
                ? new Dictionary<long, string>()
                : (await db.Queryable<SysUser>().Where(u => userIds.Contains(u.Id) && !u.IsDeleted).ToListAsync(ct))
                    .ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }

        var lockMap = lockIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<InvLock>().Where(l => lockIds.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted).ToListAsync(ct))
                .ToDictionary(l => l.Id, l => l.Status);

        var reviewMap = reviewIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<QmNonconformingReview>().Where(r => reviewIds.Contains(r.Id) && r.TenantId == tenantId && !r.IsDeleted).ToListAsync(ct))
                .ToDictionary(r => r.Id, r => r.ReviewNo);

        var capaMap = capaIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<QmCapa>().Where(c => capaIds.Contains(c.Id) && c.TenantId == tenantId && !c.IsDeleted).ToListAsync(ct))
                .ToDictionary(c => c.Id, c => c.CapaNo);

        return rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId, out var mat);
            return new NcDto
            {
                Id = r.Id,
                NcNo = r.NcNo,
                SourceStage = r.SourceStage,
                SourceDocPage = r.SourceDocPage,
                SourceDocId = r.SourceDocId,
                SourceDocNo = r.SourceDocNo,
                Severity = r.Severity,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code,
                MaterialName = mat?.Name,
                PartnerId = r.PartnerId,
                PartnerName = r.PartnerId is > 0 && partnerMap.TryGetValue(r.PartnerId.Value, out var pn) ? pn : null,
                LotNo = r.LotNo,
                WarehouseId = r.WarehouseId,
                WarehouseName = r.WarehouseId is > 0 && whMap.TryGetValue(r.WarehouseId.Value, out var wn) ? wn : null,
                LocationId = r.LocationId,
                LocationName = r.LocationId is > 0 && locMap.TryGetValue(r.LocationId.Value, out var ln) ? ln : null,
                DefectQty = r.DefectQty,
                DefectCode = r.DefectCode,
                DefectName = r.DefectName,
                Description = r.Description,
                Status = r.Status,
                Disposition = r.Disposition,
                DispositionReason = r.DispositionReason,
                FreezeLockId = r.FreezeLockId,
                FreezeLockStatus = r.FreezeLockId is > 0 && lockMap.TryGetValue(r.FreezeLockId.Value, out var ls) ? ls : null,
                ReviewId = r.ReviewId,
                ReviewNo = r.ReviewId is > 0 && reviewMap.TryGetValue(r.ReviewId.Value, out var rn) ? rn : null,
                CapaId = r.CapaId,
                CapaNo = r.CapaId is > 0 && capaMap.TryGetValue(r.CapaId.Value, out var cn) ? cn : null,
                OwnerUserId = r.OwnerUserId,
                OwnerUserName = r.OwnerUserId is > 0 && userMap.TryGetValue(r.OwnerUserId.Value, out var un) ? un : null,
                DueDate = r.DueDate,
                ClosedBy = r.ClosedBy,
                ClosedAt = r.ClosedAt,
                CreatedAt = r.CreatedAt,
                UpdatedAt = r.UpdatedAt
            };
        }).ToList();
    }

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
