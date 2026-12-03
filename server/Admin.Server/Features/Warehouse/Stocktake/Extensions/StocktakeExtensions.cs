using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using Admin.Server.Features.Warehouse.Stocktake.Gates;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.Extensions;

/// <summary>
/// 扩展点 1：盘点计划单（<c>stk_plan</c>）全生命周期扩展（<c>ext.stk_plan_lifecycle</c>）：
/// <list type="bullet">
/// <item>盘点单本身所有动作永不直接变更库存；</item>
/// <item><c>Audit</c>（下发盘点）：按范围调用冻结服务并按 <c>inv_balance</c> 固化账面快照（支持空行自动生成明细或已有行补齐账面数）；</item>
/// <item><c>Save</c>（Audited 态录入初盘/复盘）：保护系统冻结与快照字段不被部分提交覆盖；</item>
/// <item><c>Execute</c>（提交盘点）：计算终盘与差异，无差异自动关闭并解冻，有差异自动创建仅含差异行的 <c>stk_diff</c> 草稿；</item>
/// <item><c>Close</c> / <c>Unaudit</c>：若已冻结则释放盘点冻结。</item>
/// </list>
/// </summary>
public sealed class StocktakePlanLifecycleExtension(
    IInventoryFreezeService freezeService,
    ISerialNumberGenerator serialGenerator,
    IParamResolver paramResolver,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => StocktakeExtensionCodes.PlanLifecycle;

    public async Task BeforeSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.Id <= 0)
        {
            foreach (var line in doc.Lines)
            {
                line.ExtraFields["book_qty"] = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "book_qty") ?? 0m;
                line.ExtraFields["diff_qty"] = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "diff_qty") ?? 0m;
            }
            doc.ExtraFields["scope"] = StocktakeScopes.Normalize(StocktakeFieldHelper.ReadString(doc.ExtraFields, "scope"));
            doc.ExtraFields["freeze_enabled"] = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "freeze_enabled");
            doc.ExtraFields["is_frozen"] = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "is_frozen");
            return;
        }

        var existingHeader = await context.Db.Queryable<WmsStkPlanHeader>()
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .FirstAsync(ct);

        if (existingHeader is null)
        {
            return;
        }

        if (existingHeader.DocStatus == DocStatuses.Audited)
        {
            // 已下发后编辑保存（录入初盘/复盘数量）时，保护快照、冻结状态与范围配置不被部分提交覆盖
            doc.WarehouseId = existingHeader.WarehouseId;
            doc.ExtraFields["scope"] = existingHeader.Scope;
            doc.ExtraFields["freeze_enabled"] = existingHeader.FreezeEnabled;
            doc.ExtraFields["location_ids_json"] = existingHeader.LocationIdsJson;
            doc.ExtraFields["snapshot_at"] = existingHeader.SnapshotAt;
            doc.ExtraFields["diff_doc_id"] = existingHeader.DiffDocId;
            doc.ExtraFields["is_frozen"] = existingHeader.IsFrozen;
            if (!doc.ExtraFields.TryGetValue("plan_date", out var pd) || pd is null)
            {
                doc.ExtraFields["plan_date"] = existingHeader.PlanDate;
            }
        }
        else
        {
            doc.ExtraFields["scope"] = StocktakeScopes.Normalize(
                StocktakeFieldHelper.ReadString(doc.ExtraFields, "scope") ?? existingHeader.Scope);
            doc.ExtraFields["freeze_enabled"] = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "freeze_enabled");
            doc.ExtraFields["is_frozen"] = existingHeader.IsFrozen;
        }

        var existingLineList = await context.Db.Queryable<WmsStkPlanLine>()
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .OrderBy(l => l.Sort)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var existingById = existingLineList.ToDictionary(l => l.Id);
        var existingByDim = existingLineList
            .GroupBy(l => new InventoryDimensionKey(
                l.MaterialId,
                l.WarehouseId ?? existingHeader.WarehouseId ?? 0,
                l.LocationId ?? 0,
                l.LotNo).Normalize())
            .ToDictionary(g => g.Key, g => g.First());
        var existingBySort = existingLineList
            .GroupBy(l => l.Sort)
            .ToDictionary(g => g.Key, g => g.First());

        foreach (var line in doc.Lines)
        {
            WmsStkPlanLine? oldLine = null;
            if (!existingById.TryGetValue(line.Id, out oldLine))
            {
                var dim = new InventoryDimensionKey(
                    line.MaterialId,
                    line.WarehouseId ?? existingHeader.WarehouseId ?? 0,
                    line.LocationId ?? 0,
                    line.LotNo).Normalize();
                if (!existingByDim.TryGetValue(dim, out oldLine))
                {
                    existingBySort.TryGetValue(line.Sort, out oldLine);
                }
            }

            if (oldLine is not null && existingHeader.DocStatus == DocStatuses.Audited)
            {
                line.ExtraFields["book_qty"] = oldLine.BookQty;
                line.ExtraFields["final_count_qty"] = oldLine.FinalCountQty;
                line.ExtraFields["diff_qty"] = oldLine.DiffQty;
                if (line.Qty <= 0m && oldLine.Qty > 0m)
                {
                    line.Qty = oldLine.Qty;
                }
                if (line.UomId is not > 0 && oldLine.UomId is > 0)
                {
                    line.UomId = oldLine.UomId;
                }
            }
            else
            {
                line.ExtraFields["book_qty"] = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "book_qty") ?? oldLine?.BookQty ?? 0m;
                line.ExtraFields["diff_qty"] = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "diff_qty") ?? oldLine?.DiffQty ?? 0m;
            }
        }
    }

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        var db = context.Db;
        var doc = context.Document;

        if (context.Action == DocAction.Execute)
        {
            var existingDiffId = StocktakeFieldHelper.ReadLong(doc.ExtraFields, "diff_doc_id");
            if (doc.Progress == DocProgresses.Completed)
            {
                throw new BizException("盘点计划单已完成盘点提交，不能重复提交", 422, 422);
            }

            if (existingDiffId is > 0)
            {
                var diffExists = await db.Queryable<WmsStkDiffHeader>()
                    .AnyAsync(d => d.Id == existingDiffId.Value && d.TenantId == context.TenantId && !d.IsDeleted, ct);
                if (diffExists)
                {
                    throw new BizException("盘点计划单已生成差异单，不能重复提交盘点", 422, 422);
                }
            }
        }
        else if (context.Action == DocAction.Unaudit)
        {
            var linkedDiffs = await db.Queryable<WmsStkDiffHeader>()
                .Where(d => d.StocktakeId == doc.Id && d.TenantId == context.TenantId && !d.IsDeleted)
                .ToListAsync(ct);

            if (linkedDiffs.Any(d => d.DocStatus != DocStatuses.Draft))
            {
                throw new BizException("盘点计划单关联的差异单已确认或审批，禁止反审核", 422, 422);
            }
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        switch (context.Action)
        {
            case DocAction.Audit:
                await HandleAfterAuditAsync(context, ct);
                break;
            case DocAction.Execute:
                await HandleAfterExecuteAsync(context, ct);
                break;
            case DocAction.Close:
                await HandleAfterCloseAsync(context, ct);
                break;
            case DocAction.Unaudit:
                await HandleAfterUnauditAsync(context, ct);
                break;
        }
    }

    private async Task HandleAfterAuditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var warehouseId = doc.WarehouseId
            ?? throw new BizException("盘点计划单必须指定盘点仓库", 422, 422);
        var scope = StocktakeScopes.Normalize(StocktakeFieldHelper.ReadString(doc.ExtraFields, "scope"));
        var freezeEnabled = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "freeze_enabled");
        var locationIds = StocktakeFieldHelper.ParseLocationIds(doc);

        var isFrozen = false;
        if (freezeEnabled)
        {
            if (string.Equals(scope, StocktakeScopes.Full, StringComparison.Ordinal))
            {
                await freezeService.FreezeWarehouseAsync(doc.Id, doc.DocNo, warehouseId, $"盘点单 {doc.DocNo} 整仓冻结", ct);
            }
            else
            {
                await freezeService.FreezeLocationsAsync(doc.Id, doc.DocNo, warehouseId, locationIds, $"盘点单 {doc.DocNo} 抽盘冻结", ct);
            }
            isFrozen = true;
        }

        // 查询账面库存快照（OnHand != 0 || Locked != 0）
        var locFilterSet = string.Equals(scope, StocktakeScopes.Partial, StringComparison.Ordinal) && locationIds.Count > 0
            ? locationIds.ToHashSet()
            : null;

        var balances = await db.Queryable<InvBalance>()
            .Where(b => b.TenantId == context.TenantId
                     && !b.IsDeleted
                     && b.WarehouseId == warehouseId
                     && (b.OnHand != 0m || b.Locked != 0m))
            .OrderBy(b => b.MaterialId)
            .OrderBy(b => b.LocationId)
            .OrderBy(b => b.LotNo)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        if (locFilterSet is not null)
        {
            balances = balances.Where(b => locFilterSet.Contains(b.LocationId)).ToList();
        }

        if (doc.Lines.Count == 0)
        {
            var matIds = balances.Select(b => b.MaterialId).Distinct().ToList();
            var uomByMat = matIds.Count == 0
                ? new Dictionary<long, long>()
                : (await db.Queryable<MdMaterial>()
                        .Where(m => matIds.Contains(m.Id))
                        .Select(m => new { m.Id, m.StockUomId })
                        .ToListAsync(ct))
                    .ToDictionary(m => m.Id, m => m.StockUomId);

            var toInsert = new List<WmsStkPlanLine>(balances.Count);
            var sort = 1;
            foreach (var bal in balances)
            {
                uomByMat.TryGetValue(bal.MaterialId, out var uomId);
                var lineId = SnowFlakeSingle.Instance.NextId();
                var entity = new WmsStkPlanLine
                {
                    Id = lineId,
                    TenantId = context.TenantId,
                    OrgId = context.OrgId,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    HeaderId = doc.Id,
                    Sort = sort,
                    Version = 1,
                    Progress = DocProgresses.NotStarted,
                    MaterialId = bal.MaterialId,
                    UomId = uomId > 0 ? uomId : null,
                    Qty = bal.OnHand,
                    BookQty = bal.OnHand,
                    FirstCountQty = null,
                    RecountQty = null,
                    FinalCountQty = null,
                    DiffQty = 0m,
                    WarehouseId = bal.WarehouseId,
                    LocationId = bal.LocationId,
                    LotNo = bal.LotNo
                };
                toInsert.Add(entity);

                var docLine = new DocumentLine
                {
                    Id = lineId,
                    HeaderId = doc.Id,
                    Sort = sort,
                    Version = 1,
                    Progress = DocProgresses.NotStarted,
                    MaterialId = bal.MaterialId,
                    UomId = entity.UomId,
                    Qty = bal.OnHand,
                    WarehouseId = bal.WarehouseId,
                    LocationId = bal.LocationId,
                    LotNo = bal.LotNo
                };
                docLine.ExtraFields["book_qty"] = bal.OnHand;
                docLine.ExtraFields["first_count_qty"] = null;
                docLine.ExtraFields["recount_qty"] = null;
                docLine.ExtraFields["final_count_qty"] = null;
                docLine.ExtraFields["diff_qty"] = 0m;
                doc.Lines.Add(docLine);

                sort++;
            }

            if (toInsert.Count > 0)
            {
                await db.Insertable(toInsert).ExecuteCommandAsync(ct);
            }
        }
        else
        {
            var balLookup = balances.ToDictionary(
                b => new InventoryDimensionKey(b.MaterialId, b.WarehouseId, b.LocationId, b.LotNo).Normalize(),
                b => b.OnHand);

            foreach (var line in doc.Lines)
            {
                var effWh = line.WarehouseId ?? warehouseId;
                var effLoc = line.LocationId ?? 0;
                var key = new InventoryDimensionKey(line.MaterialId, effWh, effLoc, line.LotNo).Normalize();
                var bookQty = balLookup.TryGetValue(key, out var onHand) ? onHand : 0m;

                if (line.Qty <= 0m && bookQty > 0m)
                {
                    line.Qty = bookQty;
                }
                line.ExtraFields["book_qty"] = bookQty;
                line.ExtraFields["diff_qty"] = 0m;

                await db.Updateable<WmsStkPlanLine>()
                    .SetColumns(l => new WmsStkPlanLine
                    {
                        BookQty = bookQty,
                        Qty = line.Qty,
                        DiffQty = 0m,
                        UpdatedBy = context.UserId,
                        UpdatedAt = now
                    })
                    .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        doc.ExtraFields["is_frozen"] = isFrozen;
        doc.ExtraFields["snapshot_at"] = now;

        await db.Updateable<WmsStkPlanHeader>()
            .SetColumns(h => new WmsStkPlanHeader
            {
                IsFrozen = isFrozen,
                SnapshotAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }

    private async Task HandleAfterExecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var threshold = await StocktakeFieldHelper.ReadRecountThresholdAsync(
            paramResolver,
            context.ParamSnapshot,
            doc.WarehouseId,
            ct);

        var diffItems = new List<(DocumentLine Line, decimal BookQty, decimal? FirstCountQty, decimal? RecountQty, decimal FinalCountQty, decimal DiffQty)>();

        foreach (var line in doc.Lines)
        {
            var bookQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "book_qty") ?? 0m;
            var firstCountQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "first_count_qty");
            var recountQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "recount_qty");
            var finalCountQty = recountQty ?? firstCountQty ?? bookQty;
            var diffQty = finalCountQty - bookQty;

            line.ExtraFields["final_count_qty"] = finalCountQty;
            line.ExtraFields["diff_qty"] = diffQty;

            await db.Updateable<WmsStkPlanLine>()
                .SetColumns(l => new WmsStkPlanLine
                {
                    FinalCountQty = finalCountQty,
                    DiffQty = diffQty,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => l.Id == line.Id && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            if (diffQty != 0m)
            {
                diffItems.Add((line, bookQty, firstCountQty, recountQty, finalCountQty, diffQty));
            }
        }

        if (diffItems.Count == 0)
        {
            var isFrozen = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "is_frozen")
                || await db.Queryable<InvFreeze>()
                    .AnyAsync(f => f.StocktakeId == doc.Id && f.Status == InventoryFreezeStatuses.Frozen && !f.IsDeleted, ct);

            if (isFrozen)
            {
                await freezeService.UnfreezeByStocktakeAsync(doc.Id, $"盘点单 {doc.DocNo} 无差异自动解冻", ct);
            }

            doc.DocStatus = DocStatuses.Closed;
            doc.Progress = DocProgresses.Completed;
            doc.ClosedBy = context.UserId;
            doc.ClosedAt = now;
            doc.ExtraFields["is_frozen"] = false;

            await db.Updateable<WmsStkPlanHeader>()
                .SetColumns(h => new WmsStkPlanHeader
                {
                    DocStatus = DocStatuses.Closed,
                    Progress = DocProgresses.Completed,
                    ClosedBy = context.UserId,
                    ClosedAt = now,
                    IsFrozen = false,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
                .ExecuteCommandAsync(ct);

            return;
        }

        // 生成仅包含差异行的 stk_diff 草稿单
        var diffHeaderId = SnowFlakeSingle.Instance.NextId();
        var diffDocNo = await serialGenerator.NextAsync(
            context.TenantId,
            StocktakeNumberRules.Diff,
            async (candidate, _) =>
            {
                var cnt = await db.Ado.GetIntAsync(
                    $"SELECT COUNT(1) FROM \"{StocktakeTables.DiffHeader}\" WHERE \"tenant_id\" = @tenantId AND \"doc_no\" = @docNo AND \"is_deleted\" = 0",
                    new[]
                    {
                        new SugarParameter("@tenantId", context.TenantId),
                        new SugarParameter("@docNo", candidate)
                    });
                return cnt > 0;
            },
            StocktakeNumberRules.DefaultDiffPattern,
            ct);

        var hasRecountRequired = diffItems.Any(item => threshold > 0m && Math.Abs(item.DiffQty) > threshold);

        var diffHeader = new WmsStkDiffHeader
        {
            Id = diffHeaderId,
            TenantId = context.TenantId,
            OrgId = context.OrgId,
            CreatedBy = context.UserId,
            CreatedAt = now,
            UpdatedBy = context.UserId,
            UpdatedAt = now,
            IsDeleted = false,
            DocNo = diffDocNo,
            DocType = StocktakeDocTypes.Diff,
            DocStatus = DocStatuses.Draft,
            Progress = DocProgresses.NotStarted,
            NoSource = false,
            Version = 1,
            WarehouseId = doc.WarehouseId,
            SourceDocNo = doc.DocNo,
            StocktakeId = doc.Id,
            StocktakeNo = doc.DocNo,
            RecountThreshold = threshold,
            HasRecountRequired = hasRecountRequired,
            Remark = $"盘点单 {doc.DocNo} 提交自动生成差异单"
        };
        await db.Insertable(diffHeader).ExecuteCommandAsync(ct);

        var diffLines = new List<WmsStkDiffLine>(diffItems.Count);
        var links = new List<LcDocLink>(diffItems.Count);
        var sort = 1;

        foreach (var (planLine, bookQty, firstCountQty, recountQty, finalCountQty, diffQty) in diffItems)
        {
            var diffLineId = SnowFlakeSingle.Instance.NextId();
            var absDiff = Math.Abs(diffQty);
            var diffType = diffQty > 0m ? StocktakeDiffTypes.Gain : StocktakeDiffTypes.Loss;
            var recountRequired = threshold > 0m && absDiff > threshold;
            var lineDiffReason = StocktakeFieldHelper.ReadString(planLine.ExtraFields, "diff_reason")
                ?? (string.IsNullOrWhiteSpace(planLine.Remark) ? null : planLine.Remark.Trim());

            diffLines.Add(new WmsStkDiffLine
            {
                Id = diffLineId,
                TenantId = context.TenantId,
                OrgId = context.OrgId,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now,
                IsDeleted = false,
                HeaderId = diffHeaderId,
                Sort = sort++,
                Version = 1,
                Progress = DocProgresses.NotStarted,
                MaterialId = planLine.MaterialId,
                UomId = planLine.UomId,
                Qty = absDiff,
                WarehouseId = planLine.WarehouseId ?? doc.WarehouseId,
                LocationId = planLine.LocationId,
                LotNo = planLine.LotNo,
                SourcePage = StocktakeDocTypes.Plan,
                SourceId = doc.Id,
                SourceLineId = planLine.Id,
                BookQty = bookQty,
                FirstCountQty = firstCountQty,
                RecountQty = recountQty,
                FinalCountQty = finalCountQty,
                DiffQty = diffQty,
                DiffType = diffType,
                RecountRequired = recountRequired,
                DiffReason = lineDiffReason,
                Remark = string.IsNullOrWhiteSpace(planLine.Remark) ? lineDiffReason : planLine.Remark
            });

            links.Add(new LcDocLink
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = context.TenantId,
                CreatedBy = context.UserId,
                CreatedAt = now,
                UpdatedBy = context.UserId,
                UpdatedAt = now,
                IsDeleted = false,
                FromPage = StocktakeDocTypes.Plan,
                FromId = doc.Id,
                FromLineId = planLine.Id,
                ToPage = StocktakeDocTypes.Diff,
                ToId = diffHeaderId,
                ToLineId = diffLineId,
                Qty = absDiff,
                Action = "autoPush",
                IsActive = true
            });
        }

        await db.Insertable(diffLines).ExecuteCommandAsync(ct);
        if (links.Count > 0 && db.DbMaintenance.IsAnyTable("lc_doc_link", false))
        {
            await db.Insertable(links).ExecuteCommandAsync(ct);
        }

        doc.Progress = DocProgresses.Partial;
        doc.ExtraFields["diff_doc_id"] = diffHeaderId;

        await db.Updateable<WmsStkPlanHeader>()
            .SetColumns(h => new WmsStkPlanHeader
            {
                DiffDocId = diffHeaderId,
                Progress = DocProgresses.Partial,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }

    private async Task HandleAfterCloseAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var isFrozen = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "is_frozen")
            || await db.Queryable<InvFreeze>()
                .AnyAsync(f => f.StocktakeId == doc.Id && f.Status == InventoryFreezeStatuses.Frozen && !f.IsDeleted, ct);

        if (isFrozen)
        {
            await freezeService.UnfreezeByStocktakeAsync(doc.Id, $"盘点单 {doc.DocNo} 手动关闭解冻", ct);
        }

        doc.ExtraFields["is_frozen"] = false;
        await db.Updateable<WmsStkPlanHeader>()
            .SetColumns(h => new WmsStkPlanHeader
            {
                IsFrozen = false,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }

    private async Task HandleAfterUnauditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // 清理尚未确认的草稿差异单
        var draftDiffIds = await db.Queryable<WmsStkDiffHeader>()
            .Where(d => d.StocktakeId == doc.Id && d.TenantId == context.TenantId && !d.IsDeleted && d.DocStatus == DocStatuses.Draft)
            .Select(d => d.Id)
            .ToListAsync(ct);

        if (draftDiffIds.Count > 0)
        {
            await db.Updateable<WmsStkDiffLine>()
                .SetColumns(l => new WmsStkDiffLine { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(l => draftDiffIds.Contains(l.HeaderId) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<WmsStkDiffHeader>()
                .SetColumns(h => new WmsStkDiffHeader { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(h => draftDiffIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                .ExecuteCommandAsync(ct);

            if (db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => new LcDocLink { IsActive = false, IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                    .Where(l => l.TenantId == context.TenantId && l.FromPage == StocktakeDocTypes.Plan && l.FromId == doc.Id && l.ToPage == StocktakeDocTypes.Diff && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        var isFrozen = StocktakeFieldHelper.ReadBool(doc.ExtraFields, "is_frozen")
            || await db.Queryable<InvFreeze>()
                .AnyAsync(f => f.StocktakeId == doc.Id && f.Status == InventoryFreezeStatuses.Frozen && !f.IsDeleted, ct);

        if (isFrozen)
        {
            await freezeService.UnfreezeByStocktakeAsync(doc.Id, $"盘点单 {doc.DocNo} 反审核解冻", ct);
        }

        doc.Progress = DocProgresses.NotStarted;
        doc.ExtraFields["is_frozen"] = false;
        doc.ExtraFields["diff_doc_id"] = null;
        doc.ExtraFields["snapshot_at"] = null;

        await db.Updateable<WmsStkPlanHeader>()
            .SetColumns(h => new WmsStkPlanHeader
            {
                IsFrozen = false,
                DiffDocId = null,
                SnapshotAt = null,
                Progress = DocProgresses.NotStarted,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }
}

/// <summary>
/// 扩展点 2：盘点差异单（<c>stk_diff</c>）保存同步与审批自动生成调整单（<c>ext.stk_diff_to_adjust</c>）：
/// <list type="bullet">
/// <item><c>Save</c>：保护只读关联字段并在填写 <c>recount_qty</c> 后重算 <c>final_count_qty</c>、<c>diff_qty</c>、<c>qty</c> 与 <c>diff_type</c>；</item>
/// <item><c>Audit</c>：审批通过后自动创建 <c>stk_adjust</c> 并自动执行 <c>Confirm</c> + <c>Audit</c>（不立即动库存），将 <c>adjust_doc_id</c> 回写差异单；</item>
/// <item><c>Unaudit</c>：关联调整单未执行时软删清理，已执行时 422 拦截。</item>
/// </list>
/// </summary>
public sealed class StocktakeDiffToAdjustExtension(
    IServiceProvider serviceProvider,
    IInventoryFreezeService freezeService,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => StocktakeExtensionCodes.DiffToAdjust;

    public async Task BeforeSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.Id <= 0)
        {
            return;
        }

        var existingHeader = await context.Db.Queryable<WmsStkDiffHeader>()
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .FirstAsync(ct);

        if (existingHeader is not null)
        {
            if (StocktakeFieldHelper.ReadLong(doc.ExtraFields, "stocktake_id") is not > 0)
            {
                doc.ExtraFields["stocktake_id"] = existingHeader.StocktakeId;
            }
            if (string.IsNullOrWhiteSpace(StocktakeFieldHelper.ReadString(doc.ExtraFields, "stocktake_no")))
            {
                doc.ExtraFields["stocktake_no"] = existingHeader.StocktakeNo;
            }
            if (StocktakeFieldHelper.ReadDecimal(doc.ExtraFields, "recount_threshold") is null)
            {
                doc.ExtraFields["recount_threshold"] = existingHeader.RecountThreshold;
            }
            doc.ExtraFields["adjust_doc_id"] = existingHeader.AdjustDocId;
        }

        var existingLineList = await context.Db.Queryable<WmsStkDiffLine>()
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .OrderBy(l => l.Sort)
            .OrderBy(l => l.Id)
            .ToListAsync(ct);

        var existingById = existingLineList.ToDictionary(l => l.Id);
        var existingByDim = existingLineList
            .GroupBy(l => new InventoryDimensionKey(
                l.MaterialId,
                l.WarehouseId ?? existingHeader?.WarehouseId ?? doc.WarehouseId ?? 0,
                l.LocationId ?? 0,
                l.LotNo).Normalize())
            .ToDictionary(g => g.Key, g => g.First());
        var existingBySort = existingLineList
            .GroupBy(l => l.Sort)
            .ToDictionary(g => g.Key, g => g.First());

        var threshold = StocktakeFieldHelper.ReadDecimal(doc.ExtraFields, "recount_threshold") ?? existingHeader?.RecountThreshold ?? 0m;
        doc.ExtraFields["recount_threshold"] = threshold;
        if (StocktakeFieldHelper.ReadLong(doc.ExtraFields, "stocktake_id") is not > 0)
        {
            doc.ExtraFields["stocktake_id"] = existingHeader?.StocktakeId ?? 0L;
        }
        var anyRecountRequired = false;

        foreach (var line in doc.Lines)
        {
            if (!existingById.TryGetValue(line.Id, out var oldLine))
            {
                var dim = new InventoryDimensionKey(
                    line.MaterialId,
                    line.WarehouseId ?? existingHeader?.WarehouseId ?? doc.WarehouseId ?? 0,
                    line.LocationId ?? 0,
                    line.LotNo).Normalize();
                if (!existingByDim.TryGetValue(dim, out oldLine))
                {
                    existingBySort.TryGetValue(line.Sort, out oldLine);
                }
            }

            if (oldLine is not null)
            {
                line.SourcePage ??= oldLine.SourcePage;
                line.SourceId ??= oldLine.SourceId;
                line.SourceLineId ??= oldLine.SourceLineId;
            }

            var bookQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "book_qty") ?? oldLine?.BookQty ?? 0m;
            var firstCountQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "first_count_qty") ?? oldLine?.FirstCountQty;
            var recountQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "recount_qty");
            var finalCountQty = recountQty ?? firstCountQty ?? oldLine?.FinalCountQty ?? bookQty;
            var diffQty = finalCountQty - bookQty;
            var diffType = diffQty > 0m
                ? StocktakeDiffTypes.Gain
                : diffQty < 0m
                    ? StocktakeDiffTypes.Loss
                    : StocktakeDiffTypes.Match;
            var recountRequired = (oldLine?.RecountRequired ?? false)
                || StocktakeFieldHelper.ReadBool(line.ExtraFields, "recount_required")
                || (threshold > 0m && Math.Abs(diffQty) > threshold);

            if (recountRequired)
            {
                anyRecountRequired = true;
            }

            line.Qty = Math.Abs(diffQty);
            line.ExtraFields["book_qty"] = bookQty;
            line.ExtraFields["first_count_qty"] = firstCountQty;
            line.ExtraFields["final_count_qty"] = finalCountQty;
            line.ExtraFields["diff_qty"] = diffQty;
            line.ExtraFields["diff_type"] = diffType;
            line.ExtraFields["recount_required"] = recountRequired;
        }

        doc.ExtraFields["has_recount_required"] = anyRecountRequired;
    }

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action != DocAction.Unaudit)
        {
            return;
        }

        var doc = context.Document;
        var linkedAdjusts = await context.Db.Queryable<WmsStkAdjustHeader>()
            .Where(a => a.DiffDocId == doc.Id && a.TenantId == context.TenantId && !a.IsDeleted)
            .ToListAsync(ct);

        if (linkedAdjusts.Any(a => a.DocStatus >= DocStatuses.Audited || a.Progress > DocProgresses.NotStarted || a.PostingId is > 0))
        {
            throw new BizException("关联的盘点调整单已审核过账或关闭，禁止反审核差异单", 422, 422);
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Audit)
        {
            await HandleAfterAuditAsync(context, ct);
        }
        else if (context.Action == DocAction.Unaudit)
        {
            await HandleAfterUnauditAsync(context, ct);
        }
    }

    private async Task HandleAfterAuditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var dbHeader = await db.Queryable<WmsStkDiffHeader>()
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .FirstAsync(ct);

        var stocktakeId = StocktakeFieldHelper.ReadLong(doc.ExtraFields, "stocktake_id") ?? dbHeader?.StocktakeId ?? 0;
        var stocktakeNo = StocktakeFieldHelper.ReadString(doc.ExtraFields, "stocktake_no") ?? dbHeader?.StocktakeNo ?? doc.SourceDocNo;

        if (stocktakeId <= 0)
        {
            throw new BizException("盘点差异单缺少关联盘点计划单 stocktake_id", 422, 422);
        }

        var adjustLines = new List<DocumentLine>();
        var sort = 1;
        foreach (var diffLine in doc.Lines)
        {
            var diffQty = StocktakeFieldHelper.ReadDecimal(diffLine.ExtraFields, "diff_qty") ?? 0m;
            var diffType = StocktakeDiffTypes.Normalize(StocktakeFieldHelper.ReadString(diffLine.ExtraFields, "diff_type"));
            if (!StocktakeDiffTypes.IsAdjustmentType(diffType))
            {
                diffType = diffQty > 0m ? StocktakeDiffTypes.Gain : diffQty < 0m ? StocktakeDiffTypes.Loss : StocktakeDiffTypes.Match;
            }

            var qty = diffLine.Qty > 0m ? diffLine.Qty : Math.Abs(diffQty);
            if (!StocktakeDiffTypes.IsAdjustmentType(diffType) || qty <= 0m)
            {
                continue;
            }

            var adjLine = new DocumentLine
            {
                Sort = sort++,
                MaterialId = diffLine.MaterialId,
                UomId = diffLine.UomId,
                Qty = qty,
                WarehouseId = diffLine.WarehouseId ?? doc.WarehouseId,
                LocationId = diffLine.LocationId,
                LotNo = diffLine.LotNo,
                SourcePage = StocktakeDocTypes.Diff,
                SourceId = doc.Id,
                SourceLineId = diffLine.Id,
                Remark = diffLine.Remark
            };
            adjLine.ExtraFields["diff_type"] = diffType;
            adjLine.ExtraFields["diff_reason"] = StocktakeFieldHelper.ReadString(diffLine.ExtraFields, "diff_reason");
            adjustLines.Add(adjLine);
        }

        // 若复盘后全部无差异，直接自动解冻并关闭盘点计划单
        if (adjustLines.Count == 0)
        {
            await freezeService.UnfreezeByStocktakeAsync(stocktakeId, "盘点差异单复盘后无差异自动解冻", ct);
            await db.Updateable<WmsStkPlanHeader>()
                .SetColumns(p => new WmsStkPlanHeader
                {
                    DocStatus = DocStatuses.Closed,
                    Progress = DocProgresses.Completed,
                    ClosedBy = context.UserId,
                    ClosedAt = now,
                    IsFrozen = false,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(p => p.Id == stocktakeId && p.TenantId == context.TenantId && !p.IsDeleted)
                .ExecuteCommandAsync(ct);
            return;
        }

        var adjustAggregate = new DocumentAggregate
        {
            DocType = StocktakeDocTypes.Adjust,
            WarehouseId = doc.WarehouseId,
            SourceDocNo = doc.DocNo,
            Remark = $"盘点差异单 {doc.DocNo} 审批自动生成",
            Lines = adjustLines
        };
        adjustAggregate.ExtraFields["stocktake_id"] = stocktakeId;
        adjustAggregate.ExtraFields["stocktake_no"] = stocktakeNo;
        adjustAggregate.ExtraFields["diff_doc_id"] = doc.Id;
        adjustAggregate.ExtraFields["adjust_date"] = now;

        var commands = serviceProvider.GetRequiredService<IDocumentCommands>();
        var saved = await commands.SaveAsync(new DocumentSaveRequest
        {
            DocType = StocktakeDocTypes.Adjust,
            Document = adjustAggregate
        }, ct);

        await commands.ExecuteActionAsync(new DocumentActionRequest
        {
            DocType = StocktakeDocTypes.Adjust,
            DocumentId = saved.Document.Id,
            Action = DocAction.Confirm
        }, ct);

        if (db.DbMaintenance.IsAnyTable("lc_doc_link", false))
        {
            var links = adjustAggregate.Lines
                .Where(l => l.SourceLineId is > 0)
                .Select(l => new LcDocLink
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = context.TenantId,
                    CreatedBy = context.UserId,
                    CreatedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    FromPage = StocktakeDocTypes.Diff,
                    FromId = doc.Id,
                    FromLineId = l.SourceLineId,
                    ToPage = StocktakeDocTypes.Adjust,
                    ToId = saved.Document.Id,
                    ToLineId = l.Id,
                    Qty = l.Qty,
                    Action = "autoPush",
                    IsActive = true
                })
                .ToList();

            if (links.Count > 0)
            {
                await db.Insertable(links).ExecuteCommandAsync(ct);
            }
        }

        doc.ExtraFields["adjust_doc_id"] = saved.Document.Id;
        await db.Updateable<WmsStkDiffHeader>()
            .SetColumns(h => new WmsStkDiffHeader
            {
                AdjustDocId = saved.Document.Id,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }

    private async Task HandleAfterUnauditAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var linkedAdjustIds = await db.Queryable<WmsStkAdjustHeader>()
            .Where(a => a.DiffDocId == doc.Id && a.TenantId == context.TenantId && !a.IsDeleted)
            .Select(a => a.Id)
            .ToListAsync(ct);

        if (linkedAdjustIds.Count > 0)
        {
            await db.Updateable<WmsStkAdjustLine>()
                .SetColumns(l => new WmsStkAdjustLine { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(l => linkedAdjustIds.Contains(l.HeaderId) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<WmsStkAdjustHeader>()
                .SetColumns(h => new WmsStkAdjustHeader { IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(h => linkedAdjustIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                .ExecuteCommandAsync(ct);

            if (db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => new LcDocLink { IsActive = false, IsDeleted = true, UpdatedBy = context.UserId, UpdatedAt = now })
                    .Where(l => l.TenantId == context.TenantId && l.FromPage == StocktakeDocTypes.Diff && l.FromId == doc.Id && l.ToPage == StocktakeDocTypes.Adjust && !l.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }
        }

        doc.ExtraFields["adjust_doc_id"] = null;
        await db.Updateable<WmsStkDiffHeader>()
            .SetColumns(h => new WmsStkDiffHeader
            {
                AdjustDocId = null,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);
    }
}

/// <summary>
/// 扩展点 3：盘点调整单（<c>stk_adjust</c>）过账与自动解冻扩展（<c>ext.stk_adjust_posting</c>）：
/// <list type="bullet">
/// <item><c>Before(Execute)</c>：构建盘盈(<c>StocktakeGain</c>)/盘亏(<c>StocktakeLoss</c>)过账指令，凭 <c>AllowedStocktakeId</c> 豁免本盘点冻结；</item>
/// <item><c>After(Execute)</c>：同 <c>stocktake_id</c> 下所有未删除调整单均已执行完成时，自动解冻并关闭 <c>stk_plan</c>；</item>
/// <item><c>Before(Unexecute)</c>：带 <c>AllowedStocktakeId</c> 冲销 <c>doc.PostingId</c>。</item>
/// </list>
/// </summary>
public sealed class StocktakeAdjustPostingExtension(
    IInventoryPostingKernel postingKernel,
    IInventoryFreezeService freezeService,
    IUomConversionService uomConversionService,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => StocktakeExtensionCodes.AdjustPosting;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Audit)
        {
            await HandleBeforeExecuteAsync(context, ct);
        }
        else if (context.Action == DocAction.Unaudit)
        {
            await HandleBeforeUnexecuteAsync(context, ct);
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Audit or DocAction.Unaudit))
        {
            return;
        }

        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var stocktakeId = await ResolveStocktakeIdAsync(db, doc, context.TenantId, ct);
        if (stocktakeId <= 0)
        {
            return;
        }

        if (context.Action == DocAction.Unaudit)
        {
            var plan = await db.Queryable<WmsStkPlanHeader>()
                .Where(p => p.Id == stocktakeId && p.TenantId == context.TenantId && !p.IsDeleted)
                .FirstAsync(ct);

            if (plan is not null && plan.DocStatus == DocStatuses.Closed)
            {
                await db.Updateable<WmsStkPlanHeader>()
                    .SetColumns(p => new WmsStkPlanHeader
                    {
                        DocStatus = DocStatuses.Audited,
                        Progress = DocProgresses.Partial,
                        ClosedBy = null,
                        ClosedAt = null,
                        UpdatedBy = context.UserId,
                        UpdatedAt = now
                    })
                    .Where(p => p.Id == stocktakeId && p.TenantId == context.TenantId && !p.IsDeleted)
                    .ExecuteCommandAsync(ct);
            }

            return;
        }

        var diffHeaders = await db.Queryable<WmsStkDiffHeader>()
            .Where(d => d.StocktakeId == stocktakeId && d.TenantId == context.TenantId && !d.IsDeleted)
            .Select(d => new { d.Id, d.DocStatus })
            .ToListAsync(ct);

        var hasUnauditedDiff = diffHeaders.Any(d => d.DocStatus < DocStatuses.Audited);
        var diffIds = diffHeaders.Select(d => d.Id).ToList();

        var allAdjusts = await db.Queryable<WmsStkAdjustHeader>()
            .Where(a => a.TenantId == context.TenantId && !a.IsDeleted
                     && (a.StocktakeId == stocktakeId || (a.DiffDocId != null && diffIds.Contains(a.DiffDocId.Value))))
            .Select(a => new { a.Id, a.DocStatus, a.Progress })
            .ToListAsync(ct);

        if (!hasUnauditedDiff
            && allAdjusts.Count > 0
            && allAdjusts.All(a => a.DocStatus >= DocStatuses.Audited && a.Progress == DocProgresses.Completed))
        {
            await freezeService.UnfreezeByStocktakeAsync(stocktakeId, "盘点调整执行完成自动解冻", ct);

            await db.Updateable<WmsStkPlanHeader>()
                .SetColumns(p => new WmsStkPlanHeader
                {
                    DocStatus = DocStatuses.Closed,
                    Progress = DocProgresses.Completed,
                    ClosedBy = context.UserId,
                    ClosedAt = now,
                    IsFrozen = false,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(p => p.Id == stocktakeId && p.TenantId == context.TenantId && !p.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
    }

    private async Task HandleBeforeExecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;

        if (doc.Progress == DocProgresses.Completed)
        {
            throw new BizException($"盘点调整单「{doc.DocNo}」已执行完成，不能重复执行", 422, 422);
        }

        var stocktakeId = await ResolveStocktakeIdAsync(db, doc, context.TenantId, ct);
        if (stocktakeId <= 0)
        {
            throw new BizException("盘点调整单缺少关联盘点计划单 stocktake_id", 422, 422);
        }

        var matIds = doc.Lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        var matMap = matIds.Count == 0
            ? new Dictionary<long, MdMaterial>()
            : (await db.Queryable<MdMaterial>().Where(m => matIds.Contains(m.Id)).ToListAsync(ct))
                .ToDictionary(m => m.Id);

        var commands = new List<PostingCommand>(doc.Lines.Count);
        foreach (var line in doc.Lines)
        {
            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var locId = line.LocationId ?? 0;
            if (whId <= 0 || locId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行盘点调整必须指定仓库与库位", 422, 422);
            }

            var stockQty = line.Qty;
            if (matMap.TryGetValue(line.MaterialId, out var mat)
                && line.UomId is > 0
                && line.UomId.Value != mat.StockUomId)
            {
                stockQty = await uomConversionService.ConvertQtyAsync(
                    mat.Id, line.UomId.Value, mat.StockUomId, line.Qty, ct);
            }

            var lotNo = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            var dim = new InventoryDimensionKey(line.MaterialId, whId, locId, lotNo);
            var diffType = StocktakeFieldHelper.ReadString(line.ExtraFields, "diff_type")?.ToLowerInvariant();
            var reason = StocktakeFieldHelper.ReadString(line.ExtraFields, "diff_reason") ?? line.Remark ?? doc.Remark;

            if (string.Equals(diffType, StocktakeDiffTypes.Gain, StringComparison.Ordinal))
            {
                commands.Add(PostingCommand.In(
                    dim,
                    stockQty,
                    InventoryChangeTypes.StocktakeGain,
                    sourceLineId: line.Id,
                    remark: reason));
            }
            else if (string.Equals(diffType, StocktakeDiffTypes.Loss, StringComparison.Ordinal))
            {
                commands.Add(PostingCommand.Out(
                    dim,
                    stockQty,
                    InventoryChangeTypes.StocktakeLoss,
                    sourceLineId: line.Id,
                    remark: reason));
            }
            else
            {
                throw new BizException($"第 {line.Sort} 行差异类型必须为 gain 或 loss", 422, 422);
            }
        }

        if (commands.Count == 0)
        {
            throw new BizException($"盘点调整单「{doc.DocNo}」没有可执行的明细行", 422, 422);
        }

        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:audit:v{doc.Version}:{Guid.NewGuid():N}",
            SourcePage = doc.DocType,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = "audit",
            AllowedStocktakeId = stocktakeId,
            Remark = context.Opinion ?? doc.Remark,
            Commands = commands
        }, ct);

        doc.PostingId = batchResult.PostingId;
        doc.ReversedPostingId = null;

        foreach (var line in doc.Lines)
        {
            line.ExecutedQty = line.Qty;
            line.PostingId = batchResult.PostingId;
        }

        context.PostingResult = batchResult;
    }

    private async Task HandleBeforeUnexecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var db = context.Db;
        var doc = context.Document;

        var candidateIds = new HashSet<long>();
        if (doc.PostingId is > 0)
        {
            candidateIds.Add(doc.PostingId.Value);
        }
        foreach (var line in doc.Lines)
        {
            if (line.PostingId is > 0)
            {
                candidateIds.Add(line.PostingId.Value);
            }
        }

        if (db.DbMaintenance.IsAnyTable("inv_posting", false))
        {
            var dbPostings = await db.Queryable<InvPosting>()
                .Where(p => p.SourcePage == doc.DocType && p.SourceId == doc.Id && !p.IsReversed && p.Action != "reverse")
                .OrderByDescending(p => p.PostedAt)
                .OrderByDescending(p => p.Id)
                .Select(p => p.Id)
                .ToListAsync(ct);

            foreach (var pid in dbPostings)
            {
                candidateIds.Add(pid);
            }
        }

        if (candidateIds.Count == 0)
        {
            throw new BizException($"盘点调整单「{doc.DocNo}」尚未执行过账，无法反执行", 422, 422);
        }

        var postingRows = await db.Queryable<InvPosting>()
            .Where(p => candidateIds.Contains(p.Id))
            .ToListAsync(ct);

        var unreversedIds = postingRows
            .Where(p => !p.IsReversed)
            .OrderByDescending(p => p.PostedAt)
            .ThenByDescending(p => p.Id)
            .Select(p => p.Id)
            .ToList();

        if (unreversedIds.Count == 0)
        {
            throw new BizException($"盘点调整单「{doc.DocNo}」过账记录已冲销，不能重复反执行", 422, 422);
        }

        var stocktakeId = await ResolveStocktakeIdAsync(db, doc, context.TenantId, ct);
        var remark = context.Opinion ?? $"反审核盘点调整单 {doc.DocNo}";

        var revBatch = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:unaudit:v{doc.Version}:{Guid.NewGuid():N}",
            SourcePage = doc.DocType,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = "reverse",
            AllowedStocktakeId = stocktakeId > 0 ? stocktakeId : null,
            Remark = remark,
            Commands = unreversedIds.Select(pid => PostingCommand.Reverse(pid, remark)).ToList()
        }, ct);

        doc.ReversedPostingId = revBatch.PostingId;
        foreach (var line in doc.Lines)
        {
            line.ExecutedQty = 0m;
            line.PostingId = null;
        }

        context.PostingResult = revBatch;
    }

    private static Task<long> ResolveStocktakeIdAsync(
        ISqlSugarClient db,
        DocumentAggregate doc,
        long tenantId,
        CancellationToken ct)
        => StocktakeFieldHelper.ResolveAdjustStocktakeIdAsync(db, doc, tenantId, ct);
}
