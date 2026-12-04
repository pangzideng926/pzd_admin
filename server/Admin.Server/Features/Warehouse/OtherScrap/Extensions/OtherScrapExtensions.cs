using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using Admin.Server.Features.Warehouse.OtherScrap.Gates;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.OtherScrap.Extensions;

/// <summary>
/// 扩展点 1：其他入库单 / 其他出库单（<c>oth_in</c> / <c>oth_out</c>）执行后回写对应申请单行的 <c>executed_qty</c>
/// 并在全部行完成时自动关闭申请单；<c>Unexecute</c> / <c>Unaudit</c> / <c>RevokeLine</c> 时冲回并恢复申请单状态（<c>ext.oth_apply_writeback</c>）。
/// </summary>
public sealed class OthApplyWritebackExtension(
    IDbLockManager dbLockManager,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string BeforeExecutedQtyKey = "OthApply.BeforeExecutedQty";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => OtherScrapExtensionCodes.OthApplyWriteback;

    public Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is DocAction.Audit or DocAction.Execute or DocAction.Unaudit or DocAction.Unexecute or DocAction.RevokeLine)
        {
            context.Items[BeforeExecutedQtyKey] = context.Document.Lines.ToDictionary(l => l.Id, l => l.ExecutedQty);
        }
        return Task.CompletedTask;
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Audit or DocAction.Execute or DocAction.Unaudit or DocAction.Unexecute or DocAction.RevokeLine))
        {
            return;
        }

        var doc = context.Document;
        var isInbound = string.Equals(doc.DocType, OtherScrapDocTypes.OthIn, StringComparison.OrdinalIgnoreCase);
        var isOutbound = string.Equals(doc.DocType, OtherScrapDocTypes.OthOut, StringComparison.OrdinalIgnoreCase);
        if (!isInbound && !isOutbound)
        {
            return;
        }

        var beforeMap = context.Items.TryGetValue(BeforeExecutedQtyKey, out var raw) && raw is Dictionary<long, decimal> map
            ? map
            : new Dictionary<long, decimal>();

        var expectedApplyType = isInbound ? OtherScrapDocTypes.OthInApply : OtherScrapDocTypes.OthOutApply;
        var applyDeltas = new Dictionary<long, decimal>();
        var changedLineFlags = new List<(long LineId, bool WrittenBack)>();

        foreach (var line in doc.Lines)
        {
            var before = beforeMap.GetValueOrDefault(line.Id);
            var delta = line.ExecutedQty - before;
            if (delta == 0m)
            {
                continue;
            }

            var writtenBack = line.ExecutedQty > 0m;
            changedLineFlags.Add((line.Id, writtenBack));
            line.ExtraFields["chain_written_back"] = writtenBack;

            if (line.SourceLineId is > 0
                && (string.IsNullOrWhiteSpace(line.SourcePage)
                    || string.Equals(line.SourcePage.Trim(), expectedApplyType, StringComparison.OrdinalIgnoreCase)))
            {
                var applyLineId = line.SourceLineId.Value;
                applyDeltas[applyLineId] = applyDeltas.GetValueOrDefault(applyLineId) + delta;
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var db = context.Db;

        if (changedLineFlags.Count > 0)
        {
            foreach (var (lineId, writtenBack) in changedLineFlags)
            {
                if (isInbound)
                {
                    await db.Updateable<WmsOthInLine>()
                        .SetColumns(l => new WmsOthInLine { ChainWrittenBack = writtenBack, UpdatedBy = context.UserId, UpdatedAt = now })
                        .Where(l => l.Id == lineId && l.TenantId == context.TenantId && !l.IsDeleted)
                        .ExecuteCommandAsync(ct);
                }
                else
                {
                    await db.Updateable<WmsOthOutLine>()
                        .SetColumns(l => new WmsOthOutLine { ChainWrittenBack = writtenBack, UpdatedBy = context.UserId, UpdatedAt = now })
                        .Where(l => l.Id == lineId && l.TenantId == context.TenantId && !l.IsDeleted)
                        .ExecuteCommandAsync(ct);
                }
            }
        }

        if (applyDeltas.Count == 0)
        {
            return;
        }

        var fallbackTargetLines = doc.Lines
            .Where(l => l.SourceLineId is > 0)
            .GroupBy(l => l.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => g.First().Id);

        if (isInbound)
        {
            await ApplyWritebackToApplyAsync<WmsOthInApplyLine, WmsOthInApplyHeader>(
                db,
                dbLockManager,
                context.TenantId,
                context.UserId,
                doc.DocType,
                doc.Id,
                expectedApplyType,
                OtherScrapTables.OthInApplyLine,
                OtherScrapTables.OthInApplyHeader,
                applyDeltas,
                (h, status, progress, closedBy, closedAt, autoClosed, uid, ts) =>
                    db.Updateable<WmsOthInApplyHeader>()
                        .SetColumns(x => new WmsOthInApplyHeader
                        {
                            DocStatus = status,
                            Progress = progress,
                            ClosedBy = closedBy,
                            ClosedAt = closedAt,
                            AutoClosed = autoClosed,
                            UpdatedBy = uid,
                            UpdatedAt = ts
                        })
                        .Where(x => x.Id == h.Id && x.TenantId == context.TenantId && !x.IsDeleted)
                        .ExecuteCommandAsync(ct),
                h => h.AutoClosed,
                now,
                fallbackTargetLines,
                ct);
        }
        else
        {
            await ApplyWritebackToApplyAsync<WmsOthOutApplyLine, WmsOthOutApplyHeader>(
                db,
                dbLockManager,
                context.TenantId,
                context.UserId,
                doc.DocType,
                doc.Id,
                expectedApplyType,
                OtherScrapTables.OthOutApplyLine,
                OtherScrapTables.OthOutApplyHeader,
                applyDeltas,
                (h, status, progress, closedBy, closedAt, autoClosed, uid, ts) =>
                    db.Updateable<WmsOthOutApplyHeader>()
                        .SetColumns(x => new WmsOthOutApplyHeader
                        {
                            DocStatus = status,
                            Progress = progress,
                            ClosedBy = closedBy,
                            ClosedAt = closedAt,
                            AutoClosed = autoClosed,
                            UpdatedBy = uid,
                            UpdatedAt = ts
                        })
                        .Where(x => x.Id == h.Id && x.TenantId == context.TenantId && !x.IsDeleted)
                        .ExecuteCommandAsync(ct),
                h => h.AutoClosed,
                now,
                fallbackTargetLines,
                ct);
        }
    }

    private static async Task ApplyWritebackToApplyAsync<TApplyLine, TApplyHeader>(
        ISqlSugarClient db,
        IDbLockManager dbLockManager,
        long tenantId,
        long userId,
        string targetDocType,
        long targetDocId,
        string applyDocType,
        string applyLineTable,
        string applyHeaderTable,
        Dictionary<long, decimal> applyDeltas,
        Func<TApplyHeader, int, int, long?, DateTime?, bool, long, DateTime, Task> updateHeaderAsync,
        Func<TApplyHeader, bool> isAutoClosedGetter,
        DateTime now,
        IReadOnlyDictionary<long, long>? fallbackTargetLineBySrcLine,
        CancellationToken ct)
        where TApplyLine : WmsDocumentLineBase, new()
        where TApplyHeader : WmsDocumentHeaderBase, new()
    {
        var lineIds = applyDeltas.Keys.OrderBy(id => id).ToList();
        await dbLockManager.LockRowsAsync(db, applyLineTable, lineIds, ct);

        var applyLines = await db.Queryable<TApplyLine>()
            .Where(l => lineIds.Contains(l.Id) && l.TenantId == tenantId && !l.IsDeleted)
            .ToListAsync(ct);

        var touchedHeaderIds = new HashSet<long>();
        var writebackLogsInput = new List<(long ApplyHeaderId, long ApplyLineId, decimal OldVal, decimal NewVal)>();
        foreach (var line in applyLines)
        {
            var delta = applyDeltas[line.Id];
            var oldVal = line.ExecutedQty;
            var newVal = Math.Max(0m, oldVal + delta);
            line.ExecutedQty = newVal;
            line.Progress = OtherScrapHelper.ComputeLineProgress(line.Qty, line.ExecutedQty);
            line.UpdatedBy = userId;
            line.UpdatedAt = now;

            await db.Updateable(line)
                .UpdateColumns(l => new { l.ExecutedQty, l.Progress, l.UpdatedBy, l.UpdatedAt })
                .ExecuteCommandAsync(ct);

            touchedHeaderIds.Add(line.HeaderId);
            if (newVal != oldVal)
            {
                writebackLogsInput.Add((line.HeaderId, line.Id, oldVal, newVal));
            }
        }

        if (writebackLogsInput.Count > 0
            && db.DbMaintenance.IsAnyTable("lc_doc_link", false)
            && db.DbMaintenance.IsAnyTable("lc_writeback_log", false))
        {
            // 兼容 RevokeLine 等在 AfterAction 前已将链路置为 IsActive=false 的场景，按 IsActive 降序优先匹配有效链路
            var links = await db.Queryable<LcDocLink>()
                .Where(l => l.TenantId == tenantId
                         && !l.IsDeleted
                         && !l.IsSuperseded
                         && l.ToPage == targetDocType
                         && l.ToId == targetDocId
                         && l.FromPage == applyDocType)
                .OrderByDescending(l => l.IsActive)
                .OrderByDescending(l => l.Id)
                .ToListAsync(ct);

            var linkBySrcLine = links
                .Where(l => l.FromLineId is > 0)
                .GroupBy(l => l.FromLineId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            string? fallbackRuleCode = null;
            if (linkBySrcLine.Count == 0 && db.DbMaintenance.IsAnyTable("lc_transition", false))
            {
                var trans = await db.Queryable<LcTransition>()
                    .Where(t => !t.IsDeleted && t.Enabled && t.SourcePage == applyDocType && t.TargetPage == targetDocType)
                    .OrderBy(t => t.Id)
                    .FirstAsync(ct);
                fallbackRuleCode = trans?.Code;
            }

            if (linkBySrcLine.Count > 0 || !string.IsNullOrWhiteSpace(fallbackRuleCode))
            {
                var logs = new List<LcWritebackLog>(writebackLogsInput.Count);
                foreach (var (wbRecId, wbLineId, oldVal, newVal) in writebackLogsInput)
                {
                    var delta = newVal - oldVal;
                    if (delta == 0m)
                    {
                        continue;
                    }

                    string? ruleCode;
                    long? targetLineId = null;
                    if (linkBySrcLine.TryGetValue(wbLineId, out var link))
                    {
                        ruleCode = link.RuleCode;
                        targetLineId = link.ToLineId;
                    }
                    else if (!string.IsNullOrWhiteSpace(fallbackRuleCode))
                    {
                        ruleCode = fallbackRuleCode;
                        if (fallbackTargetLineBySrcLine is not null
                            && fallbackTargetLineBySrcLine.TryGetValue(wbLineId, out var tlid))
                        {
                            targetLineId = tlid;
                        }
                    }
                    else
                    {
                        continue;
                    }

                    logs.Add(new LcWritebackLog
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        CreatedBy = userId,
                        UpdatedBy = userId,
                        CreatedAt = now,
                        UpdatedAt = now,
                        IsDeleted = false,
                        UniqueKey = $"ext:{targetDocType}:{targetDocId}:{targetLineId ?? 0}:{ruleCode}:{applyDocType}:{wbLineId}:executed_qty:{Guid.NewGuid():N}",
                        RuleCode = ruleCode ?? string.Empty,
                        TargetPage = targetDocType,
                        TargetId = targetDocId,
                        TargetLineId = targetLineId,
                        WritebackPage = applyDocType,
                        WritebackDetail = "lines",
                        WritebackRecordId = wbRecId,
                        WritebackLineId = wbLineId,
                        WritebackField = "executed_qty",
                        Op = "add",
                        DeltaQty = Math.Abs(delta),
                        OldValue = oldVal,
                        NewValue = newVal,
                        IsReversal = delta < 0m,
                        ReversalOfId = null,
                        TriggeredOn = "domain_ext",
                        CommandId = Guid.NewGuid().ToString("N")[..16],
                        At = now
                    });
                }

                if (logs.Count > 0)
                {
                    await db.Insertable(logs).ExecuteCommandAsync(ct);
                }
            }
        }

        if (touchedHeaderIds.Count == 0)
        {
            return;
        }

        var orderedHeaderIds = touchedHeaderIds.OrderBy(id => id).ToList();
        await dbLockManager.LockRowsAsync(db, applyHeaderTable, orderedHeaderIds, ct);

        foreach (var headerId in orderedHeaderIds)
        {
            var header = await db.Queryable<TApplyHeader>()
                .Where(h => h.Id == headerId && h.TenantId == tenantId && !h.IsDeleted)
                .FirstAsync(ct);
            if (header is null)
            {
                continue;
            }

            var allLines = await db.Queryable<TApplyLine>()
                .Where(l => l.HeaderId == headerId && l.TenantId == tenantId && !l.IsDeleted)
                .ToListAsync(ct);

            var progress = OtherScrapHelper.ComputeHeaderProgress(allLines);
            var status = header.DocStatus;
            var closedBy = header.ClosedBy;
            var closedAt = header.ClosedAt;
            var autoClosed = isAutoClosedGetter(header);

            if (progress == DocProgresses.Completed && status == DocStatuses.Audited)
            {
                status = DocStatuses.Closed;
                closedBy = userId;
                closedAt = now;
                autoClosed = true;
            }
            else if (status == DocStatuses.Closed && autoClosed && progress != DocProgresses.Completed)
            {
                status = DocStatuses.Audited;
                closedBy = null;
                closedAt = null;
                autoClosed = false;
            }

            await updateHeaderAsync(header, status, progress, closedBy, closedAt, autoClosed, userId, now);
        }
    }
}

/// <summary>
/// 扩展点 2：报废单（<c>inv_scrap</c>）三段式生命周期（<c>ext.scrap_lifecycle</c>）：
/// <list type="number">
/// <item>登记锁定：Draft 保存时释放旧锁（若有）并对所有明细行执行 <c>AdminFreeze</c> 锁定（在库不变、可用减少）；</item>
/// <item>删除释放：Draft 删除前若存在 <c>lock_posting_id</c> 则先冲销解锁；</item>
/// <item>执行核销或转废仓：审核只流转状态不动库存；Execute 按 <c>disposal_mode</c> 执行锁下核销（<c>scrap_out</c>）或同批原子解锁+移入报废仓（<c>scrap_transfer_in</c>）；Unexecute 冲销恢复锁定。</item>
/// </list>
/// </summary>
public sealed class ScrapLifecycleExtension(
    IInventoryPostingKernel postingKernel,
    IContainerService? containerService = null,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string OldLockPostingIdKey = "Scrap.OldLockPostingId";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => OtherScrapExtensionCodes.ScrapLifecycle;

    public async Task BeforeSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Document.Id <= 0)
        {
            return;
        }

        var existing = await context.Db.Queryable<WmsScrapHeader>()
            .Where(h => h.Id == context.Document.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .Select(h => new { h.LockPostingId })
            .FirstAsync(ct);

        if (existing?.LockPostingId is > 0)
        {
            context.Items[OldLockPostingIdKey] = existing.LockPostingId.Value;
        }
    }

    public async Task AfterSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.DocStatus != DocStatuses.Draft)
        {
            return;
        }

        var oldLockPostingId = context.Items.TryGetValue(OldLockPostingIdKey, out var rawOld) && rawOld is long oldId && oldId > 0
            ? oldId
            : OtherScrapHelper.ReadLong(doc.ExtraFields, "lock_posting_id");

        if (oldLockPostingId is > 0)
        {
            var oldPosting = await context.Db.Queryable<InvPosting>()
                .Where(p => p.Id == oldLockPostingId.Value)
                .Select(p => new { p.Id, p.IsReversed })
                .FirstAsync(ct);

            if (oldPosting is { IsReversed: false })
            {
                await postingKernel.PostAsync(new PostingBatchRequest
                {
                    IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:unlock_resave:{Guid.NewGuid():N}",
                    SourcePage = doc.DocType,
                    SourceId = doc.Id,
                    SourceNo = doc.DocNo,
                    Action = "unlock_resave",
                    Remark = $"报废单 {doc.DocNo} 修改重存释放原锁定",
                    Commands =
                    [
                        PostingCommand.Reverse(oldLockPostingId.Value, $"报废单 {doc.DocNo} 修改重存释放原锁定")
                    ]
                }, ct);
            }
        }

        if (doc.Lines.Count == 0)
        {
            return;
        }

        var headerReason = OtherScrapHelper.ReadString(doc.ExtraFields, "scrap_reason") ?? doc.Remark;
        var commands = new List<PostingCommand>(doc.Lines.Count);

        foreach (var line in doc.Lines)
        {
            if (string.Equals(line.SourcePage, "qm_nonconforming_review", StringComparison.OrdinalIgnoreCase)
                || string.Equals(line.SourcePage, "pur_iqc", StringComparison.OrdinalIgnoreCase))
            {
                // 来自 IQC/不合格品评审的报废单消费既有的 qc_unqualified 质量冻结锁，不重复加 AdminFreeze 锁
                continue;
            }

            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var locId = line.LocationId ?? 0;
            if (whId <= 0 || locId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行报废单必须指定有效的仓库和库位", 422, 422);
            }

            var dim = new InventoryDimensionKey(
                line.MaterialId,
                whId,
                locId,
                InventoryLotHelper.NormalizeLotNo(line.LotNo));

            var lineReason = OtherScrapHelper.ReadString(line.ExtraFields, "scrap_reason") ?? headerReason;
            commands.Add(PostingCommand.Lock(
                dim,
                line.Qty,
                InventoryLockReasons.AdminFreeze,
                detailReason: lineReason,
                remark: line.Remark ?? lineReason));
        }

        if (commands.Count == 0)
        {
            return;
        }

        var batch = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:lock:{Guid.NewGuid():N}",
            SourcePage = doc.DocType,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = "lock",
            Remark = headerReason,
            Commands = commands
        }, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await context.Db.Updateable<WmsScrapHeader>()
            .SetColumns(h => new WmsScrapHeader
            {
                LockPostingId = batch.PostingId,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        doc.ExtraFields["lock_posting_id"] = batch.PostingId;
    }

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        switch (context.Action)
        {
            case DocAction.Delete:
                await HandleBeforeDeleteAsync(context, ct);
                break;

            case DocAction.Audit:
                await HandleBeforeExecuteAsync(context, ct);
                break;

            case DocAction.Unaudit:
                await EnsureNoClosedLinkedNcAsync(context, "报废单", ct);
                await HandleBeforeUnexecuteAsync(context, ct);
                break;
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Audit or DocAction.Unaudit))
        {
            return;
        }

        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false)
            || !db.DbMaintenance.IsAnyTable("inv_lock", false))
        {
            return;
        }

        var doc = context.Document;
        var reviewIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, "qm_nonconforming_review", StringComparison.OrdinalIgnoreCase) && l.SourceId is > 0)
            .Select(l => l.SourceId!.Value)
            .Distinct()
            .ToList();
        var iqcLineIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, "pur_iqc", StringComparison.OrdinalIgnoreCase) && l.SourceLineId is > 0)
            .Select(l => l.SourceLineId!.Value)
            .Distinct()
            .ToList();

        var reviews = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == context.TenantId && !r.IsDeleted && r.LockId != null && r.LockId > 0)
            .Where(r => (r.ResultDocType == doc.DocType && r.ResultDocId == doc.Id)
                     || (reviewIdsFromLines.Count > 0 && reviewIdsFromLines.Contains(r.Id))
                     || (iqcLineIdsFromLines.Count > 0 && iqcLineIdsFromLines.Contains(r.IqcLineId)))
            .ToListAsync(ct);

        var lockIds = reviews.Where(r => r.LockId is > 0).Select(r => r.LockId!.Value).Distinct().ToList();
        if (lockIds.Count == 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (context.Action == DocAction.Audit)
        {
            await db.Updateable<InvLock>()
                .SetColumns(l => new InvLock
                {
                    Status = InventoryLockStatuses.Released,
                    ReleasedQty = l.Qty,
                    ReleasedBy = context.UserId,
                    ReleasedAt = now,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => lockIds.Contains(l.Id) && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
        else if (context.Action == DocAction.Unaudit)
        {
            await db.Updateable<InvLock>()
                .SetColumns(l => new InvLock
                {
                    Status = InventoryLockStatuses.Active,
                    ReleasedQty = 0m,
                    ReleasedBy = null,
                    ReleasedAt = null,
                    UpdatedBy = context.UserId,
                    UpdatedAt = now
                })
                .Where(l => lockIds.Contains(l.Id) && !l.IsDeleted)
                .ExecuteCommandAsync(ct);
        }
    }

    private static async Task EnsureNoClosedLinkedNcAsync(
        DocumentExtensionContext context,
        string docLabel,
        CancellationToken ct)
    {
        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("qm_nonconforming_review", false)
            || !db.DbMaintenance.IsAnyTable("qm_nc", false))
        {
            return;
        }

        var doc = context.Document;
        var reviewIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, "qm_nonconforming_review", StringComparison.OrdinalIgnoreCase) && l.SourceId is > 0)
            .Select(l => l.SourceId!.Value)
            .Distinct()
            .ToList();
        var iqcLineIdsFromLines = doc.Lines
            .Where(l => string.Equals(l.SourcePage, "pur_iqc", StringComparison.OrdinalIgnoreCase) && l.SourceLineId is > 0)
            .Select(l => l.SourceLineId!.Value)
            .Distinct()
            .ToList();

        var reviews = await db.Queryable<QmNonconformingReview>()
            .Where(r => r.TenantId == context.TenantId && !r.IsDeleted)
            .Where(r => (r.ResultDocType == doc.DocType && r.ResultDocId == doc.Id)
                     || (reviewIdsFromLines.Count > 0 && reviewIdsFromLines.Contains(r.Id))
                     || (iqcLineIdsFromLines.Count > 0 && iqcLineIdsFromLines.Contains(r.IqcLineId)))
            .ToListAsync(ct);

        if (reviews.Count == 0)
        {
            return;
        }

        var reviewIds = reviews.Select(r => r.Id).Distinct().ToList();
        var lockIds = reviews.Where(r => r.LockId is > 0).Select(r => r.LockId!.Value).Distinct().ToList();

        var closedNc = await db.Queryable<QmNonconformance>()
            .Where(n => n.TenantId == context.TenantId
                     && !n.IsDeleted
                     && n.Status == QmsNcStatuses.Closed
                     && ((n.ReviewId != null && reviewIds.Contains(n.ReviewId.Value))
                         || (lockIds.Count > 0 && n.FreezeLockId != null && lockIds.Contains(n.FreezeLockId.Value))))
            .OrderBy(n => n.Id)
            .FirstAsync(ct);

        if (closedNc is not null)
        {
            throw new BizException(
                $"关联质量异常单「{closedNc.NcNo}」已关闭，禁止反审核{docLabel}「{doc.DocNo}」，请先确认异常处理闭环状态",
                422,
                422);
        }
    }

    private async Task HandleBeforeDeleteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var doc = context.Document;
        var header = await context.Db.Queryable<WmsScrapHeader>()
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .Select(h => new { h.LockPostingId })
            .FirstAsync(ct);

        var lockPostingId = header?.LockPostingId ?? OtherScrapHelper.ReadLong(doc.ExtraFields, "lock_posting_id");
        if (lockPostingId is not > 0)
        {
            return;
        }

        var posting = await context.Db.Queryable<InvPosting>()
            .Where(p => p.Id == lockPostingId.Value)
            .Select(p => new { p.Id, p.IsReversed })
            .FirstAsync(ct);

        if (posting is { IsReversed: false })
        {
            await postingKernel.PostAsync(new PostingBatchRequest
            {
                IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:delete_unlock:{Guid.NewGuid():N}",
                SourcePage = doc.DocType,
                SourceId = doc.Id,
                SourceNo = doc.DocNo,
                Action = "delete_unlock",
                Remark = $"删除报废草稿单 {doc.DocNo} 释放锁定",
                Commands =
                [
                    PostingCommand.Reverse(lockPostingId.Value, $"删除报废草稿单 {doc.DocNo} 释放锁定")
                ]
            }, ct);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await context.Db.Updateable<WmsScrapHeader>()
            .SetColumns(h => new WmsScrapHeader
            {
                LockPostingId = null,
                UpdatedBy = context.UserId,
                UpdatedAt = now
            })
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .ExecuteCommandAsync(ct);

        doc.ExtraFields["lock_posting_id"] = null;
    }

    private async Task HandleBeforeExecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var doc = context.Document;
        if (doc.PostingId is > 0 || doc.Lines.All(l => l.ExecutedQty >= l.Qty))
        {
            throw new BizException($"报废单「{doc.DocNo}」已执行过账，不能重复执行", 422, 422);
        }

        var dbHeader = await context.Db.Queryable<WmsScrapHeader>()
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .Select(h => new { h.DisposalMode, h.ScrapReason })
            .FirstAsync(ct);

        var disposalMode = ScrapDisposalModes.Normalize(
            OtherScrapHelper.ReadString(doc.ExtraFields, "disposal_mode") ?? dbHeader?.DisposalMode);
        if (!ScrapDisposalModes.IsValid(disposalMode))
        {
            throw new BizException("报废处置方式无效，无法执行报废过账", 422, 422);
        }

        var headerReason = OtherScrapHelper.ReadString(doc.ExtraFields, "scrap_reason")
            ?? dbHeader?.ScrapReason
            ?? doc.Remark;
        var headerToLocId = OtherScrapHelper.ReadLong(doc.ExtraFields, "to_location_id");

        var commands = new List<PostingCommand>();
        var isTransferIn = string.Equals(disposalMode, ScrapDisposalModes.ScrapTransferIn, StringComparison.OrdinalIgnoreCase);

        foreach (var line in doc.Lines)
        {
            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var locId = line.LocationId ?? 0;
            if (whId <= 0 || locId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行报废单必须指定有效的仓库与库位", 422, 422);
            }

            var lot = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            var fromDim = new InventoryDimensionKey(line.MaterialId, whId, locId, lot);
            var lineReason = OtherScrapHelper.ReadString(line.ExtraFields, "scrap_reason")
                ?? headerReason
                ?? line.Remark;

            var barcodeSpecs = await ResolveBarcodeSpecsAsync(context.Db, context.TenantId, doc.GetBarcodesForLine(line.Id), ct);

            if (isTransferIn)
            {
                var toWhId = line.ToWarehouseId ?? doc.ToWarehouseId ?? 0;
                var toLocId = line.ToLocationId ?? headerToLocId ?? 0;
                if (toWhId <= 0 || toLocId <= 0)
                {
                    throw new BizException($"第 {line.Sort} 行报废转废仓必须指定有效的目标仓库与目标库位", 422, 422);
                }

                var toDim = new InventoryDimensionKey(line.MaterialId, toWhId, toLocId, lot);
                var lockReason = string.Equals(line.SourcePage, "qm_nonconforming_review", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(line.SourcePage, "pur_iqc", StringComparison.OrdinalIgnoreCase)
                    ? InventoryLockReasons.QcUnqualified
                    : InventoryLockReasons.AdminFreeze;
                commands.Add(PostingCommand.Unlock(
                    fromDim,
                    line.Qty,
                    lockId: null,
                    lockReason: lockReason,
                    detailReason: lineReason,
                    remark: lineReason));
                commands.Add(PostingCommand.Move(
                    fromDim,
                    toDim,
                    line.Qty,
                    InventoryChangeTypes.ScrapTransferIn,
                    barcodes: barcodeSpecs.Count > 0 ? barcodeSpecs : null,
                    targetChangeType: InventoryChangeTypes.ScrapTransferIn,
                    sourceLineId: line.Id,
                    remark: lineReason));
            }
            else
            {
                commands.Add(PostingCommand.Out(
                    fromDim,
                    line.Qty,
                    InventoryChangeTypes.ScrapOutbound,
                    barcodes: barcodeSpecs.Count > 0 ? barcodeSpecs : null,
                    fromLockReasons:
                    [
                        InventoryLockReasons.AdminFreeze,
                        InventoryLockReasons.QcUnqualified,
                        InventoryLockReasons.Other
                    ],
                    sourceLineId: line.Id,
                    isScrap: true,
                    remark: lineReason));
            }
        }

        var batch = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:audit:{Guid.NewGuid():N}",
            SourcePage = doc.DocType,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = "audit",
            Remark = context.Opinion ?? context.Reason ?? headerReason,
            Commands = commands
        }, ct);

        doc.PostingId = batch.PostingId;
        doc.ReversedPostingId = null;

        foreach (var line in doc.Lines)
        {
            line.ExecutedQty = line.Qty;
            line.PostingId = batch.PostingId;
        }

        context.PostingResult = batch;
    }

    private async Task HandleBeforeUnexecuteAsync(DocumentExtensionContext context, CancellationToken ct)
    {
        var doc = context.Document;
        if (doc.PostingId is not > 0)
        {
            throw new BizException($"报废单「{doc.DocNo}」尚未过账，无法反审核", 422, 422);
        }

        var revBatch = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{doc.DocType}:{doc.Id}:unaudit:{Guid.NewGuid():N}",
            SourcePage = doc.DocType,
            SourceId = doc.Id,
            SourceNo = doc.DocNo,
            Action = "reverse",
            Remark = context.Opinion ?? context.Reason ?? $"反审核报废单 {doc.DocNo}",
            Commands =
            [
                PostingCommand.Reverse(
                    doc.PostingId.Value,
                    context.Opinion ?? context.Reason ?? $"反审核报废单 {doc.DocNo}")
            ]
        }, ct);

        doc.ReversedPostingId = revBatch.PostingId;
        doc.PostingId = null;

        foreach (var line in doc.Lines)
        {
            line.ExecutedQty = 0m;
            line.PostingId = null;
        }

        context.PostingResult = revBatch;
    }

    private async Task<List<BarcodePostingSpec>> ResolveBarcodeSpecsAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyList<DocumentBarcodeRecord> records,
        CancellationToken ct)
    {
        if (records.Count == 0)
        {
            return [];
        }

        var specs = new List<BarcodePostingSpec>(records.Count);
        foreach (var rec in records)
        {
            if (rec.BarcodeId is > 0)
            {
                specs.Add(new BarcodePostingSpec(rec.BarcodeId.Value, rec.Qty > 0m ? rec.Qty : null));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                var bc = await db.Queryable<BcBarcode>()
                    .Where(b => b.Code == rec.BarcodeCode.Trim())
                    .FirstAsync(ct);
                if (bc is not null)
                {
                    if (string.Equals(bc.Kind, BarcodeKinds.Container, StringComparison.OrdinalIgnoreCase) && containerService is not null)
                    {
                        var container = await db.Queryable<BcContainer>().Where(c => c.Code == bc.Code).FirstAsync(ct);
                        if (container is not null)
                        {
                            var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, container.Id, ct);
                            specs.AddRange(expanded.Select(x => new BarcodePostingSpec(x.Id, x.Qty)));
                            continue;
                        }
                    }

                    specs.Add(new BarcodePostingSpec(bc.Id, rec.Qty > 0m ? rec.Qty : bc.Qty));
                    continue;
                }
            }

            if (rec.ContainerId is > 0 && containerService is not null)
            {
                var expanded = await containerService.ExpandContainerBarcodesAsync(tenantId, rec.ContainerId.Value, ct);
                specs.AddRange(expanded.Select(x => new BarcodePostingSpec(x.Id, x.Qty)));
            }
        }

        return specs;
    }
}
