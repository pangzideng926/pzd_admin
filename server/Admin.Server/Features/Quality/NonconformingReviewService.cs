using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality;

public interface INonconformingReviewService
{
    Task<NonconformingReviewPageDto> GetPageAsync(NonconformingReviewPageQuery query, CancellationToken ct = default);
    Task<NonconformingReviewDto> DisposeAsync(long id, DisposeNonconformingRequest request, CancellationToken ct = default);
}

public sealed class NonconformingReviewService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDbLockManager dbLockManager,
    IDocumentCommands documentCommandService,
    IInventoryPostingKernel postingKernel,
    ITaskService taskService,
    TimeProvider? timeProvider = null,
    IDataScopeContext? dataScopeContext = null) : INonconformingReviewService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<NonconformingReviewPageDto> GetPageAsync(
        NonconformingReviewPageQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = ResolveTenantId();
        var status = string.IsNullOrWhiteSpace(query.Status) ? null : query.Status.Trim().ToLowerInvariant();
        var disposition = string.IsNullOrWhiteSpace(query.Disposition) ? null : query.Disposition.Trim().ToLowerInvariant();
        var keyword = query.Keyword?.Trim();

        List<long>? matchedMatIds = null;
        if (!string.IsNullOrEmpty(keyword))
        {
            matchedMatIds = await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted
                         && (m.Code.Contains(keyword) || m.Name.Contains(keyword)))
                .Select(m => m.Id)
                .ToListAsync(ct);
        }

        var isWarehouseFiltered = dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses;
        var allowedWhIds = isWarehouseFiltered ? dataScopeContext!.Current.AllowedWarehouseIds : [];

        var sugarQuery = db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted)
            .WhereIF(isWarehouseFiltered, r => allowedWhIds.Contains(r.WarehouseId))
            .WhereIF(!string.IsNullOrEmpty(status), r => r.Status == status)
            .WhereIF(!string.IsNullOrEmpty(disposition), r => r.Disposition == disposition)
            .WhereIF(!string.IsNullOrEmpty(keyword), r =>
                r.ReviewNo.Contains(keyword!)
                || r.IqcDocNo.Contains(keyword!)
                || r.LotNo.Contains(keyword!)
                || (r.ResultDocNo != null && r.ResultDocNo.Contains(keyword!))
                || (matchedMatIds != null && matchedMatIds.Contains(r.MaterialId)))
            .OrderByDescending(r => r.CreatedAt)
            .OrderByDescending(r => r.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        var pendingCount = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.Status == NonconformingReviewStatuses.Pending)
            .WhereIF(isWarehouseFiltered, r => allowedWhIds.Contains(r.WarehouseId))
            .CountAsync(ct);

        var disposedCount = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted && r.Status == NonconformingReviewStatuses.Disposed)
            .WhereIF(isWarehouseFiltered, r => allowedWhIds.Contains(r.WarehouseId))
            .CountAsync(ct);

        var dtos = await MapDtosAsync(rows, tenantId, ct);

        return new NonconformingReviewPageDto
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize,
            PendingCount = pendingCount,
            DisposedCount = disposedCount
        };
    }

    public async Task<NonconformingReviewDto> DisposeAsync(
        long id,
        DisposeNonconformingRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = ResolveTenantId();
        var userId = currentUser.UserId ?? throw new UnauthorizedAccessException("未识别当前登录用户");

        var disposition = NonconformingDispositions.Normalize(request.Disposition);
        if (!NonconformingDispositions.IsValid(disposition))
        {
            throw new BizException("处置方式无效，仅支持 return（退货）、concession（让步接收）或 scrap（报废）", 422, 422);
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new BizException("评审处置必须填写处理意见/原因", 422, 422);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        NonconformingReviewDto dto = default!;

        await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            await dbLockManager.LockRowsAsync(db, "qm_nonconforming_review", [id], ct);

            var review = await db.Queryable<QmNonconformingReview>()
                .Where(r => r.Id == id && r.TenantId == tenantId && !r.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"不合格品评审单 {id} 不存在", 404, 404);

            if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses
                && !dataScopeContext.Current.HasWarehouseAccess(review.WarehouseId))
            {
                throw new BizException("当前用户无权处置该仓库的不合格品评审单", 403, 403);
            }

            if (!string.Equals(review.Status, NonconformingReviewStatuses.Pending, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"评审单「{review.ReviewNo}」当前状态为 {review.Status}，不可重复处置", 422, 422);
            }

            string resultDocType;
            string resultDocTypeName;
            DocumentCommandResult savedDoc;
            long? releasePostingId = null;

            switch (disposition)
            {
                case NonconformingDispositions.Return:
                {
                    resultDocType = PurchaseDocTypes.Return;
                    resultDocTypeName = "采购退货单";
                    savedDoc = await CreateReturnDocumentAsync(review, reason, now, ct);
                    break;
                }

                case NonconformingDispositions.Concession:
                {
                    resultDocType = PurchaseDocTypes.Receipt;
                    resultDocTypeName = "采购入库单（让步接收）";
                    var (targetWhId, targetLocId) = await ResolveConcessionTargetAsync(review, request, tenantId, ct);
                    savedDoc = await CreateConcessionReceiptAsync(review, targetWhId, targetLocId, reason, now, ct);
                    releasePostingId = await ReleaseFreezeForConcessionAsync(review, reason, ct);
                    break;
                }

                case NonconformingDispositions.Scrap:
                {
                    resultDocType = OtherScrapDocTypes.Scrap;
                    resultDocTypeName = "库存报废单";
                    savedDoc = await CreateScrapDocumentAsync(review, reason, now, ct);
                    break;
                }

                default:
                    throw new BizException($"不支持的处置方式: {disposition}", 422, 422);
            }

            await db.Updateable<QmNonconformingReview>()
                .SetColumns(r => new QmNonconformingReview
                {
                    Status = NonconformingReviewStatuses.Disposed,
                    Disposition = disposition,
                    DispositionReason = reason,
                    ResultDocType = resultDocType,
                    ResultDocId = savedDoc.Document.Id,
                    ResultDocNo = savedDoc.Document.DocNo,
                    ReleasePostingId = releasePostingId ?? r.ReleasePostingId,
                    ReviewedBy = userId,
                    ReviewedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                })
                .Where(r => r.Id == review.Id && r.TenantId == tenantId && !r.IsDeleted)
                .ExecuteCommandAsync(ct);

            await taskService.AutoCloseBySourceAsync(
                "qm_nonconforming_review",
                review.Id,
                $"已完成评审（{resultDocTypeName}：{savedDoc.Document.DocNo}）：{reason}",
                ct);

            if (db.DbMaintenance.IsAnyTable("qm_nc", false))
            {
                await db.Updateable<QmNonconformance>()
                    .SetColumns(n => new QmNonconformance
                    {
                        Status = QmsNcStatuses.Disposed,
                        Disposition = disposition,
                        DispositionReason = reason,
                        UpdatedBy = userId,
                        UpdatedAt = now
                    })
                    .Where(n => n.TenantId == tenantId
                             && !n.IsDeleted
                             && (n.Status == QmsNcStatuses.Open || n.Status == QmsNcStatuses.UnderReview)
                             && (n.ReviewId == review.Id
                                 || (n.SourceDocPage == "qm_nonconforming_review" && n.SourceDocId == review.Id)))
                    .ExecuteCommandAsync(ct);
            }

            var updated = await db.Queryable<QmNonconformingReview>()
                .Where(r => r.Id == review.Id && r.TenantId == tenantId && !r.IsDeleted)
                .FirstAsync(ct)!;

            dto = (await MapDtosAsync([updated], tenantId, ct))[0];
        }, ct);

        return dto;
    }

    private Task<DocumentCommandResult> CreateReturnDocumentAsync(
        QmNonconformingReview review,
        string reason,
        DateTime now,
        CancellationToken ct)
    {
        var agg = new DocumentAggregate
        {
            DocType = PurchaseDocTypes.Return,
            PartnerId = review.PartnerId,
            WarehouseId = review.WarehouseId,
            SourceDocNo = review.IqcDocNo,
            Remark = $"[不合格品退货] {reason}（评审单 {review.ReviewNo}）",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["return_date"] = now,
                ["return_reason"] = reason
            }
        };

        agg.AddLine(new DocumentLine
        {
            MaterialId = review.MaterialId,
            UomId = review.UomId,
            Qty = review.Qty,
            WarehouseId = review.WarehouseId,
            LocationId = review.LocationId,
            LotNo = review.LotNo,
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = review.IqcId,
            SourceLineId = review.IqcLineId,
            Remark = $"[不合格品退货] 来源评审单 {review.ReviewNo}",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["return_reason"] = reason
            }
        });

        return documentCommandService.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Return,
            Document = agg,
            IdempotencyKey = $"mrb:{review.Id}:return:{Guid.NewGuid():N}"
        }, ct);
    }

    private async Task<(long WarehouseId, long LocationId)> ResolveConcessionTargetAsync(
        QmNonconformingReview review,
        DisposeNonconformingRequest request,
        long tenantId,
        CancellationToken ct)
    {
        var whId = request.TargetWarehouseId is > 0 ? request.TargetWarehouseId.Value : review.WarehouseId;
        var locId = request.TargetLocationId is > 0
            ? request.TargetLocationId.Value
            : (whId == review.WarehouseId ? review.LocationId : 0);

        if (locId <= 0)
        {
            locId = await db.Queryable<MdLocation>()
                .Where(l => l.TenantId == tenantId && l.WarehouseId == whId && !l.IsDeleted && l.Status == MasterDataStatus.Enabled)
                .OrderBy(l => l.Id)
                .Select(l => l.Id)
                .FirstAsync(ct);
        }

        if (whId <= 0 || locId <= 0)
        {
            throw new BizException("让步接收目标仓库或库位无效，请确认已配置启用库位", 422, 422);
        }

        return (whId, locId);
    }

    private Task<DocumentCommandResult> CreateConcessionReceiptAsync(
        QmNonconformingReview review,
        long targetWhId,
        long targetLocId,
        string reason,
        DateTime now,
        CancellationToken ct)
    {
        var agg = new DocumentAggregate
        {
            DocType = PurchaseDocTypes.Receipt,
            PartnerId = review.PartnerId,
            WarehouseId = targetWhId,
            SourceDocNo = review.IqcDocNo,
            Remark = $"[让步接收] {reason}（评审单 {review.ReviewNo}）",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["receipt_date"] = now,
                ["receipt_path"] = "concession"
            }
        };

        agg.AddLine(new DocumentLine
        {
            MaterialId = review.MaterialId,
            UomId = review.UomId,
            Qty = review.Qty,
            WarehouseId = targetWhId,
            LocationId = targetLocId,
            LotNo = review.LotNo,
            SourcePage = PurchaseDocTypes.Iqc,
            SourceId = review.IqcId,
            SourceLineId = review.IqcLineId,
            Remark = $"[让步接收] 来源评审单 {review.ReviewNo}：{reason}",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["iqc_line_id"] = review.IqcLineId
            }
        });

        return documentCommandService.SaveAsync(new DocumentSaveRequest
        {
            DocType = PurchaseDocTypes.Receipt,
            Document = agg,
            IdempotencyKey = $"mrb:{review.Id}:concession:{Guid.NewGuid():N}"
        }, ct);
    }

    private async Task<long?> ReleaseFreezeForConcessionAsync(
        QmNonconformingReview review,
        string reason,
        CancellationToken ct)
    {
        if (review.FreezePostingId <= 0)
        {
            return null;
        }

        var origPosting = await db.Queryable<InvPosting>()
            .Where(p => p.Id == review.FreezePostingId)
            .Select(p => new { p.Id, p.IsReversed })
            .FirstAsync(ct);

        if (origPosting is not { IsReversed: false })
        {
            return null;
        }

        var rev = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"mrb:{review.Id}:concession_release:{Guid.NewGuid():N}",
            SourcePage = "qm_nonconforming_review",
            SourceId = review.Id,
            SourceNo = review.ReviewNo,
            Action = "concession_release",
            Remark = $"[让步接收] 评审单 {review.ReviewNo} 释放质量冻结：{reason}",
            Commands =
            [
                PostingCommand.Reverse(review.FreezePostingId, $"[让步接收] 评审单 {review.ReviewNo} 释放质量冻结：{reason}")
            ]
        }, ct);

        return rev.PostingId;
    }

    private Task<DocumentCommandResult> CreateScrapDocumentAsync(
        QmNonconformingReview review,
        string reason,
        DateTime now,
        CancellationToken ct)
    {
        var agg = new DocumentAggregate
        {
            DocType = OtherScrapDocTypes.Scrap,
            WarehouseId = review.WarehouseId,
            SourceDocNo = review.ReviewNo,
            Remark = $"[不合格品评审报废] {reason}（评审单 {review.ReviewNo}）",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["scrap_date"] = now,
                ["scrap_type"] = ScrapTypes.QualityDefect,
                ["disposal_mode"] = ScrapDisposalModes.ScrapOut,
                ["scrap_reason"] = reason
            }
        };

        agg.AddLine(new DocumentLine
        {
            MaterialId = review.MaterialId,
            UomId = review.UomId,
            Qty = review.Qty,
            WarehouseId = review.WarehouseId,
            LocationId = review.LocationId,
            LotNo = review.LotNo,
            SourcePage = "qm_nonconforming_review",
            SourceId = review.Id,
            SourceLineId = review.IqcLineId,
            Remark = $"[不合格品评审报废] 来源评审单 {review.ReviewNo}",
            ExtraFields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["scrap_reason"] = reason
            }
        });

        return documentCommandService.SaveAsync(new DocumentSaveRequest
        {
            DocType = OtherScrapDocTypes.Scrap,
            Document = agg,
            IdempotencyKey = $"mrb:{review.Id}:scrap:{Guid.NewGuid():N}"
        }, ct);
    }

    private async Task<List<NonconformingReviewDto>> MapDtosAsync(
        List<QmNonconformingReview> rows,
        long tenantId,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.Select(r => r.MaterialId).Distinct().ToList();
        var uomIds = rows.Where(r => r.UomId is > 0).Select(r => r.UomId!.Value).Distinct().ToList();
        var whIds = rows.Select(r => r.WarehouseId).Distinct().ToList();
        var locIds = rows.Select(r => r.LocationId).Distinct().ToList();
        var partnerIds = rows.Where(r => r.PartnerId is > 0).Select(r => r.PartnerId!.Value).Distinct().ToList();

        var matMap = (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id) && !m.IsDeleted).ToListAsync(ct))
            .ToDictionary(m => m.Id);
        var uomMap = uomIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdUom>().Where(u => uomIds.Contains(u.Id) && !u.IsDeleted).ToListAsync(ct))
                .ToDictionary(u => u.Id, u => u.Name);
        var whMap = (await db.Queryable<MdWarehouse>().Where(w => whIds.Contains(w.Id) && !w.IsDeleted).ToListAsync(ct))
            .ToDictionary(w => w.Id, w => w.Name);
        var locMap = (await db.Queryable<MdLocation>().Where(l => locIds.Contains(l.Id) && !l.IsDeleted).ToListAsync(ct))
            .ToDictionary(l => l.Id, l => l.Name);
        var partnerMap = partnerIds.Count == 0
            ? new Dictionary<long, string>()
            : (await db.Queryable<MdPartner>().Where(p => partnerIds.Contains(p.Id) && !p.IsDeleted).ToListAsync(ct))
                .ToDictionary(p => p.Id, p => p.Name);

        return rows.Select(r =>
        {
            matMap.TryGetValue(r.MaterialId, out var mat);
            string? uomName = r.UomId.HasValue && uomMap.TryGetValue(r.UomId.Value, out var un) ? un : null;
            string? partnerName = r.PartnerId.HasValue && partnerMap.TryGetValue(r.PartnerId.Value, out var pn) ? pn : null;
            return new NonconformingReviewDto
            {
                Id = r.Id,
                ReviewNo = r.ReviewNo,
                IqcId = r.IqcId,
                IqcLineId = r.IqcLineId,
                IqcDocNo = r.IqcDocNo,
                PartnerId = r.PartnerId,
                PartnerName = partnerName,
                MaterialId = r.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? $"物料 #{r.MaterialId}",
                UomId = r.UomId,
                UomName = uomName,
                WarehouseId = r.WarehouseId,
                WarehouseName = whMap.TryGetValue(r.WarehouseId, out var wn) ? wn : $"仓库 #{r.WarehouseId}",
                LocationId = r.LocationId,
                LocationName = locMap.TryGetValue(r.LocationId, out var ln) ? ln : $"库位 #{r.LocationId}",
                LotNo = r.LotNo,
                Qty = r.Qty,
                FreezePostingId = r.FreezePostingId,
                LockId = r.LockId,
                DefectDesc = r.DefectDesc,
                Status = r.Status,
                Disposition = r.Disposition,
                DispositionReason = r.DispositionReason,
                ResultDocType = r.ResultDocType,
                ResultDocTypeName = FormatResultDocTypeName(r.ResultDocType, r.Disposition),
                ResultDocId = r.ResultDocId,
                ResultDocNo = r.ResultDocNo,
                ResultDocPath = !string.IsNullOrWhiteSpace(r.ResultDocType) && r.ResultDocId is > 0
                    ? $"/lc/{r.ResultDocType}/{r.ResultDocId}"
                    : null,
                TaskId = r.TaskId,
                ReviewedBy = r.ReviewedBy,
                ReviewedAt = r.ReviewedAt,
                CreatedAt = r.CreatedAt
            };
        }).ToList();
    }

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? throw new UnauthorizedAccessException("无法识别当前租户上下文");

    private static string? FormatResultDocTypeName(string? docType, string? disposition) => disposition switch
    {
        NonconformingDispositions.Return => "采购退货单",
        NonconformingDispositions.Concession => "采购入库单（让步接收）",
        NonconformingDispositions.Scrap => "库存报废单",
        _ => docType
    };
}
