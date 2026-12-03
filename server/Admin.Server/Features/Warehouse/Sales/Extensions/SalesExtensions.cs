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
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Queries;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Admin.Server.Features.Warehouse.Sales.Gates;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Sales.Extensions;

internal static class SalesExtensionHelper
{
    public static int ComputeLineProgress(decimal qty, decimal executedQty)
    {
        if (qty <= 0m)
        {
            return executedQty > 0m ? DocProgresses.Completed : DocProgresses.NotStarted;
        }
        if (executedQty <= 0m)
        {
            return DocProgresses.NotStarted;
        }
        return executedQty < qty ? DocProgresses.Partial : DocProgresses.Completed;
    }

    public static int ComputeHeaderProgress(IEnumerable<WmsDocumentLineBase> lines)
    {
        var list = lines.ToList();
        if (list.Count == 0)
        {
            return DocProgresses.NotStarted;
        }

        var allNotStarted = true;
        var allCompleted = true;
        foreach (var line in list)
        {
            var p = ComputeLineProgress(line.Qty, line.ExecutedQty);
            if (p != DocProgresses.NotStarted) allNotStarted = false;
            if (p != DocProgresses.Completed) allCompleted = false;
        }

        return allNotStarted
            ? DocProgresses.NotStarted
            : allCompleted
                ? DocProgresses.Completed
                : DocProgresses.Partial;
    }

    public static List<(DocumentLine Line, decimal Qty)> SelectExecutableLines(
        DocumentAggregate doc,
        long? lineId,
        IReadOnlyDictionary<string, object?>? payload)
    {
        var result = new List<(DocumentLine, decimal)>();
        if (lineId is > 0)
        {
            var line = doc.Lines.FirstOrDefault(l => l.Id == lineId.Value)
                ?? throw new BizException($"目标明细行 {lineId.Value} 不存在", 404, 404);

            var remaining = line.Qty - line.ExecutedQty;
            var reqQty = SalesGateHelper.ReadDecimal(payload, "qty") ?? remaining;
            if (reqQty <= 0m)
            {
                throw new BizException("目标明细行已全部执行，剩余可执行数量为 0", 422, 422);
            }
            if (reqQty > remaining)
            {
                throw new BizException($"执行数量 {SalesGateHelper.FormatQty(reqQty)} 超出明细行剩余数量 {SalesGateHelper.FormatQty(remaining)}", 422, 422);
            }

            result.Add((line, reqQty));
            return result;
        }

        foreach (var line in doc.Lines)
        {
            var remaining = line.Qty - line.ExecutedQty;
            if (remaining > 0m)
            {
                result.Add((line, remaining));
            }
        }

        if (result.Count == 0)
        {
            throw new BizException($"单据「{doc.DocNo}」没有可执行的明细行", 422, 422);
        }

        return result;
    }

    public static async Task SyncLinksOnCloseOrReopenAsync(
        DocumentExtensionContext context,
        string targetPage,
        DateTime now,
        CancellationToken ct)
    {
        var db = context.Db;
        if (!db.DbMaintenance.IsAnyTable("lc_doc_link", false))
        {
            return;
        }

        var doc = context.Document;
        if (context.Action == DocAction.Close)
        {
            foreach (var line in doc.Lines)
            {
                if (line.ExecutedQty <= 0m)
                {
                    await db.Updateable<LcDocLink>()
                        .SetColumns(l => new LcDocLink { IsActive = false, UpdatedBy = context.UserId, UpdatedAt = now })
                        .Where(l => l.TenantId == context.TenantId
                                 && !l.IsDeleted
                                 && l.ToPage == targetPage
                                 && l.ToId == doc.Id
                                 && l.ToLineId == line.Id
                                 && l.IsActive)
                        .ExecuteCommandAsync(ct);
                }
                else if (line.ExecutedQty < line.Qty)
                {
                    await db.Updateable<LcDocLink>()
                        .SetColumns(l => new LcDocLink { Qty = line.ExecutedQty, UpdatedBy = context.UserId, UpdatedAt = now })
                        .Where(l => l.TenantId == context.TenantId
                                 && !l.IsDeleted
                                 && l.ToPage == targetPage
                                 && l.ToId == doc.Id
                                 && l.ToLineId == line.Id
                                 && l.IsActive)
                        .ExecuteCommandAsync(ct);
                }
            }
        }
        else if (context.Action == DocAction.Reopen)
        {
            foreach (var line in doc.Lines)
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => new LcDocLink { IsActive = true, Qty = line.Qty, UpdatedBy = context.UserId, UpdatedAt = now })
                    .Where(l => l.TenantId == context.TenantId
                             && !l.IsDeleted
                             && l.ToPage == targetPage
                             && l.ToId == doc.Id
                             && l.ToLineId == line.Id
                             && !l.IsSuperseded)
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    public static async Task RecordWritebackLogsForLinksAsync(
        ISqlSugarClient db,
        long tenantId,
        long userId,
        string targetPage,
        long targetId,
        string writebackPage,
        IReadOnlyList<(long WritebackRecordId, long WritebackLineId, string FieldName, decimal OldVal, decimal NewVal)> updates,
        DateTime now,
        CancellationToken ct,
        IReadOnlyDictionary<long, long>? fallbackTargetLineBySrcLine = null)
    {
        if (updates.Count == 0
            || !db.DbMaintenance.IsAnyTable("lc_doc_link", false)
            || !db.DbMaintenance.IsAnyTable("lc_writeback_log", false))
        {
            return;
        }

        // 兼容 RevokeLine 等在 AfterAction 前已将链路置为 IsActive=false 的场景，按 IsActive 降序优先匹配有效链路
        var links = await db.Queryable<LcDocLink>()
            .Where(l => l.TenantId == tenantId
                     && !l.IsDeleted
                     && !l.IsSuperseded
                     && l.ToPage == targetPage
                     && l.ToId == targetId
                     && l.FromPage == writebackPage)
            .OrderByDescending(l => l.IsActive)
            .OrderByDescending(l => l.Id)
            .ToListAsync(ct);

        var linkBySrcLine = links
            .Where(l => l.FromLineId is > 0)
            .GroupBy(l => l.FromLineId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        // 兼容 autoAudit 在 SaveAsync 内部早于 InsertSourceDocLinksAsync 执行的场景：兜底从 lc_transition 解析 RuleCode
        string? fallbackRuleCode = null;
        if (linkBySrcLine.Count == 0 && db.DbMaintenance.IsAnyTable("lc_transition", false))
        {
            var trans = await db.Queryable<LcTransition>()
                .Where(t => !t.IsDeleted && t.Enabled && t.SourcePage == writebackPage && t.TargetPage == targetPage)
                .OrderBy(t => t.Id)
                .FirstAsync(ct);
            fallbackRuleCode = trans?.Code;
        }

        if (linkBySrcLine.Count == 0 && string.IsNullOrWhiteSpace(fallbackRuleCode))
        {
            return;
        }

        var logs = new List<LcWritebackLog>(updates.Count);
        foreach (var (wbRecId, wbLineId, fieldName, oldVal, newVal) in updates)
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
                UniqueKey = $"ext:{targetPage}:{targetId}:{targetLineId ?? 0}:{ruleCode}:{writebackPage}:{wbLineId}:{fieldName}:{Guid.NewGuid():N}",
                RuleCode = ruleCode ?? string.Empty,
                TargetPage = targetPage,
                TargetId = targetId,
                TargetLineId = targetLineId,
                WritebackPage = writebackPage,
                WritebackDetail = "lines",
                WritebackRecordId = wbRecId,
                WritebackLineId = wbLineId,
                WritebackField = fieldName,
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

/// <summary>
/// 扩展点 0：销售订单（<c>sal_order</c>）在启用 <c>inv.enable_reservation</c> 时：
/// 审核/重开时按 FIFO 推荐维度自动建立 <c>inv_reservation</c>（可用不足拒绝 422）；
/// 反审核/关闭/删除/撤回明细时自动释放对应剩余预留；参数关闭时保持 100% 透传。
/// </summary>
public sealed class SalesOrderReservationExtension(
    IFifoService fifoService,
    IInventoryReservationService reservationService,
    IUomConversionService uomConversionService) : IDocumentExtension
{
    public string Code => SalesExtensionCodes.OrderReservation;

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        var doc = context.Document;

        if (context.Action is DocAction.Unaudit or DocAction.Close or DocAction.Delete)
        {
            await reservationService.ReleaseBySourceAsync(
                SalesDocTypes.Order,
                doc.Id,
                sourceLineId: null,
                remark: $"销售订单 {doc.DocNo} {context.Action} 自动释放预留",
                ct);
            return;
        }

        if (context.Action == DocAction.RevokeLine)
        {
            if (context.LineId is > 0)
            {
                await reservationService.ReleaseBySourceAsync(
                    SalesDocTypes.Order,
                    doc.Id,
                    sourceLineId: context.LineId.Value,
                    remark: $"销售订单 {doc.DocNo} 撤回明细行自动释放预留",
                    ct);
            }
            return;
        }

        if (context.Action is not (DocAction.Audit or DocAction.Reopen))
        {
            return;
        }

        var db = context.Db;
        foreach (var line in doc.Lines)
        {
            var remaining = Math.Max(0m, line.Qty - line.ExecutedQty);
            if (remaining <= 0m)
            {
                continue;
            }

            var whId = line.WarehouseId ?? doc.WarehouseId;
            if (!await reservationService.IsReservationEnabledAsync(context.TenantId, whId, ct))
            {
                continue;
            }

            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == line.MaterialId)
                .FirstAsync(ct)
                ?? throw new BizException($"第 {line.Sort} 行物料不存在", 404, 404);

            var stockQty = line.UomId is > 0 && line.UomId.Value != material.StockUomId
                ? await uomConversionService.ConvertQtyAsync(material.Id, line.UomId.Value, material.StockUomId, remaining, ct)
                : remaining;

            var recommend = await fifoService.RecommendAsync(
                new FifoRecommendQuery
                {
                    MaterialId = material.Id,
                    WarehouseId = whId,
                    LocationId = line.LocationId,
                    LotNo = line.LotNo,
                    RequiredQty = stockQty,
                    IncludeBarcodes = false
                },
                ct);

            if (recommend.TotalAvailable < stockQty)
            {
                throw new BizException(
                    $"第 {line.Sort} 行可用库存不足，无法预留：当前可用 {SalesGateHelper.FormatQty(recommend.TotalAvailable)}，需要 {SalesGateHelper.FormatQty(stockQty)}",
                    422,
                    422);
            }

            var need = stockQty;
            var requests = new List<ReserveStockRequest>();
            foreach (var cand in recommend.Candidates)
            {
                if (need <= 0m) break;
                var take = cand.RecommendedQty > 0m ? Math.Min(need, cand.RecommendedQty) : Math.Min(need, cand.Available);
                if (take <= 0m) continue;

                requests.Add(new ReserveStockRequest
                {
                    MaterialId = material.Id,
                    WarehouseId = cand.WarehouseId,
                    LocationId = cand.LocationId,
                    LotNo = cand.LotNo,
                    Qty = take,
                    SourcePage = SalesDocTypes.Order,
                    SourceId = doc.Id,
                    SourceLineId = line.Id,
                    SourceNo = doc.DocNo,
                    Remark = $"销售订单 {doc.DocNo} 审核预留"
                });
                need -= take;
            }

            if (requests.Count > 0)
            {
                await reservationService.ReserveBatchAsync(requests, ct);
            }
        }
    }
}

/// <summary>
/// 扩展点 1：销售发货单（<c>sal_delivery</c>）执行出库后回写来源销售订单 <c>executed_qty</c>，
/// 重算订单行与单头进度，全部完成时自动关闭订单（<c>doc_status = Closed, auto_closed = true</c>）；
/// 反执行或撤销明细时冲回 <c>executed_qty</c> 并在 <c>auto_closed == true</c> 时恢复为 <c>Audited</c>；
/// 并在启用预留时消耗来源订单预留及在反审时按订单状态恢复或释放预留。
/// </summary>
public sealed class SalesDeliveryWritebackExtension(
    IDbLockManager dbLockManager,
    IInventoryReservationService? reservationService = null,
    IReservationExecutionHintAccessor? reservationHintAccessor = null,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string BeforeQtyKey = "SalDelivery.BeforeExecutedQty";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => SalesExtensionCodes.DeliveryWriteback;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Audit or DocAction.Unaudit or DocAction.RevokeLine))
        {
            return;
        }

        if (context.Action == DocAction.Audit && reservationHintAccessor is not null)
        {
            var hints = new Dictionary<long, ReservationConsumeHint>();
            var missingHeaderLineIds = context.Document.Lines
                .Where(l => l.SourceLineId is > 0
                         && string.Equals(l.SourcePage?.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase)
                         && l.SourceId is not > 0)
                .Select(l => l.SourceLineId!.Value)
                .Distinct()
                .ToList();

            Dictionary<long, long> orderHeaderByLineId = [];
            if (missingHeaderLineIds.Count > 0)
            {
                orderHeaderByLineId = (await context.Db.Queryable<WmsSalOrderLine>()
                        .Where(ol => missingHeaderLineIds.Contains(ol.Id) && ol.TenantId == context.TenantId && !ol.IsDeleted)
                        .Select(ol => new { ol.Id, ol.HeaderId })
                        .ToListAsync(ct))
                    .ToDictionary(x => x.Id, x => x.HeaderId);
            }

            foreach (var line in context.Document.Lines)
            {
                if (line.SourceLineId is > 0
                    && string.Equals(line.SourcePage?.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase))
                {
                    var sourceOrderId = line.SourceId is > 0
                        ? line.SourceId.Value
                        : orderHeaderByLineId.GetValueOrDefault(line.SourceLineId.Value);

                    if (sourceOrderId > 0)
                    {
                        hints[line.Id] = new ReservationConsumeHint(SalesDocTypes.Order, sourceOrderId, line.SourceLineId.Value);
                    }
                }
            }

            if (hints.Count > 0)
            {
                reservationHintAccessor.SetHints(context.Document.DocType, context.Document.Id, hints);
            }
        }

        if (context.Action is DocAction.Unaudit or DocAction.RevokeLine)
        {
            var targetLineIds = context.Action == DocAction.RevokeLine && context.LineId is > 0
                ? new List<long> { context.LineId.Value }
                : context.Document.Lines.Select(l => l.Id).ToList();

            if (targetLineIds.Count > 0)
            {
                var hasReturnedInLines = context.Document.Lines
                    .Where(l => targetLineIds.Contains(l.Id))
                    .Any(l => l.ReturnedQty > 0m);

                var hasReturnDoc = await context.Db.Queryable<WmsSalReturnLine>()
                    .Where(r => r.TenantId == context.TenantId
                             && !r.IsDeleted
                             && ((r.DeliveryLineId != null && targetLineIds.Contains(r.DeliveryLineId.Value))
                                 || (r.SourcePage == SalesDocTypes.Delivery && r.SourceLineId != null && targetLineIds.Contains(r.SourceLineId.Value))))
                    .AnyAsync(ct);

                if (hasReturnedInLines || hasReturnDoc)
                {
                    throw new BizException("销售发货单已有后续退货记录，禁止反审核或撤销", 422, 422);
                }
            }
        }

        context.Items[BeforeQtyKey] = context.Document.Lines.ToDictionary(l => l.Id, l => l.ExecutedQty);
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action == DocAction.Audit)
        {
            reservationHintAccessor?.ClearHints(context.Document.DocType, context.Document.Id);
        }

        if (context.Action is DocAction.Close or DocAction.Reopen)
        {
            await SalesExtensionHelper.SyncLinksOnCloseOrReopenAsync(
                context, context.Document.DocType, _timeProvider.GetUtcNow().UtcDateTime, ct);
            return;
        }

        if (context.Action is not (DocAction.Audit or DocAction.Unaudit or DocAction.RevokeLine))
        {
            return;
        }

        var beforeMap = context.Items.TryGetValue(BeforeQtyKey, out var raw) && raw is Dictionary<long, decimal> map
            ? map
            : new Dictionary<long, decimal>();

        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var isReverse = context.Action is DocAction.Unaudit or DocAction.RevokeLine;

        var orderDeltas = new Dictionary<long, decimal>();
        var touchedDeliveryLineIds = new List<long>();

        foreach (var line in doc.Lines)
        {
            var before = beforeMap.GetValueOrDefault(line.Id);
            var delta = line.ExecutedQty - before;
            if (delta == 0m)
            {
                continue;
            }

            touchedDeliveryLineIds.Add(line.Id);

            if (line.SourceLineId is > 0
                && string.Equals(line.SourcePage?.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase))
            {
                orderDeltas[line.SourceLineId.Value] = orderDeltas.GetValueOrDefault(line.SourceLineId.Value) + delta;
            }
        }

        if (touchedDeliveryLineIds.Count > 0)
        {
            var flag = !isReverse;
            await db.Updateable<WmsSalDeliveryLine>()
                .SetColumns(l => new WmsSalDeliveryLine { ChainWrittenBack = flag, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(l => touchedDeliveryLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            foreach (var l in doc.Lines.Where(x => touchedDeliveryLineIds.Contains(x.Id)))
            {
                l.ExtraFields["chain_written_back"] = flag;
            }

            if (context.Action == DocAction.RevokeLine && db.DbMaintenance.IsAnyTable("lc_doc_link", false))
            {
                await db.Updateable<LcDocLink>()
                    .SetColumns(l => new LcDocLink { IsActive = false, UpdatedBy = context.UserId, UpdatedAt = now })
                    .Where(l => l.TenantId == context.TenantId
                             && !l.IsDeleted
                             && l.ToPage == doc.DocType
                             && l.ToId == doc.Id
                             && l.ToLineId != null
                             && touchedDeliveryLineIds.Contains(l.ToLineId.Value)
                             && l.IsActive)
                    .ExecuteCommandAsync(ct);
            }
        }

        if (orderDeltas.Count == 0)
        {
            return;
        }

        var orderLineIds = orderDeltas.Keys.OrderBy(id => id).ToList();
        await dbLockManager.LockRowsAsync(db, SalesTables.OrderLine, orderLineIds, ct);

        var orderLines = await db.Queryable<WmsSalOrderLine>()
            .Where(l => orderLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
            .ToListAsync(ct);

        var touchedHeaderIds = new HashSet<long>();
        var wbUpdates = new List<(long, long, string, decimal, decimal)>(orderLines.Count);
        foreach (var ol in orderLines)
        {
            var oldVal = ol.ExecutedQty;
            ol.ExecutedQty = Math.Max(0m, ol.ExecutedQty + orderDeltas[ol.Id]);
            ol.Progress = SalesExtensionHelper.ComputeLineProgress(ol.Qty, ol.ExecutedQty);
            ol.UpdatedBy = context.UserId;
            ol.UpdatedAt = now;
            await db.Updateable(ol)
                .UpdateColumns(x => new { x.ExecutedQty, x.Progress, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
            wbUpdates.Add((ol.HeaderId, ol.Id, "executed_qty", oldVal, ol.ExecutedQty));
            touchedHeaderIds.Add(ol.HeaderId);
        }

        var fallbackTargetLines = doc.Lines
            .Where(l => l.SourceLineId is > 0)
            .GroupBy(l => l.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => g.First().Id);

        await SalesExtensionHelper.RecordWritebackLogsForLinksAsync(
            db, context.TenantId, context.UserId, doc.DocType, doc.Id, SalesDocTypes.Order, wbUpdates, now, ct, fallbackTargetLines);

        if (touchedHeaderIds.Count == 0)
        {
            return;
        }

        var orderedHeaderIds = touchedHeaderIds.OrderBy(id => id).ToList();
        await dbLockManager.LockRowsAsync(db, SalesTables.OrderHeader, orderedHeaderIds, ct);

        foreach (var hid in orderedHeaderIds)
        {
            var orderHeader = await db.Queryable<WmsSalOrderHeader>()
                .Where(h => h.Id == hid && h.TenantId == context.TenantId && !h.IsDeleted)
                .FirstAsync(ct);
            if (orderHeader is null)
            {
                continue;
            }

            var allLines = await db.Queryable<WmsSalOrderLine>()
                .Where(l => l.HeaderId == hid && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);

            var progress = SalesExtensionHelper.ComputeHeaderProgress(allLines);
            orderHeader.Progress = progress;
            orderHeader.UpdatedBy = context.UserId;
            orderHeader.UpdatedAt = now;

            if (!isReverse
                && progress == DocProgresses.Completed
                && orderHeader.DocStatus == DocStatuses.Audited)
            {
                orderHeader.DocStatus = DocStatuses.Closed;
                orderHeader.ClosedBy = context.UserId;
                orderHeader.ClosedAt = now;
                orderHeader.AutoClosed = true;
            }
            else if (isReverse
                     && orderHeader.DocStatus == DocStatuses.Closed
                     && orderHeader.AutoClosed
                     && progress != DocProgresses.Completed)
            {
                orderHeader.DocStatus = DocStatuses.Audited;
                orderHeader.ClosedBy = null;
                orderHeader.ClosedAt = null;
                orderHeader.AutoClosed = false;
            }

            await db.Updateable(orderHeader)
                .UpdateColumns(x => new
                {
                    x.DocStatus,
                    x.Progress,
                    x.ClosedBy,
                    x.ClosedAt,
                    x.AutoClosed,
                    x.UpdatedBy,
                    x.UpdatedAt
                })
                .ExecuteCommandAsync(ct);

            if (reservationService is not null && orderHeader.DocStatus != DocStatuses.Audited)
            {
                await reservationService.ReleaseBySourceAsync(
                    SalesDocTypes.Order,
                    orderHeader.Id,
                    sourceLineId: null,
                    remark: $"销售订单 {orderHeader.DocNo} 非已审核状态释放预留",
                    ct);
            }
        }
    }
}

/// <summary>
/// 扩展点 2：销售退货单（<c>sal_return</c>）在 <c>Execute</c> 前按检验结果调用
/// <see cref="IInventoryPostingKernel.PostAsync"/> 原子入库（合格入可用，不合格入不良品仓可用或 <c>qc_unqualified</c> 锁定），
/// 并在 <c>Execute</c>/<c>Unexecute</c>/<c>RevokeLine</c> 后双向回写原发货行与上游订单行的 <c>returned_qty</c>。
/// </summary>
public sealed class SalesReturnPostingExtension(
    IDbLockManager dbLockManager,
    IInventoryPostingKernel postingKernel,
    IUomConversionService uomConversionService,
    TimeProvider? timeProvider = null) : IDocumentExtension
{
    private const string BeforeQtyKey = "SalReturn.BeforeExecutedQty";
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string Code => SalesExtensionCodes.ReturnPosting;

    public async Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is not (DocAction.Audit or DocAction.Unaudit or DocAction.RevokeLine))
        {
            return;
        }

        var doc = context.Document;
        context.Items[BeforeQtyKey] = doc.Lines.ToDictionary(l => l.Id, l => l.ExecutedQty);

        if (context.Action != DocAction.Audit)
        {
            return;
        }

        var targets = SalesExtensionHelper.SelectExecutableLines(doc, context.LineId, context.Payload);
        var db = context.Db;
        var commands = new List<PostingCommand>();
        var commandLineIndices = new List<int>();

        for (var i = 0; i < targets.Count; i++)
        {
            var (line, execQty) = targets[i];
            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var locId = line.LocationId ?? 0;
            if (whId <= 0 || locId <= 0)
            {
                throw new BizException($"第 {line.Sort} 行销售退货入库必须指定仓库与库位", 422, 422);
            }

            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == line.MaterialId)
                .FirstAsync(ct)
                ?? throw new BizException("物料不存在", 404, 404);

            var effectiveUomId = line.UomId is > 0 ? line.UomId.Value : material.StockUomId;
            var lotNo = InventoryLotHelper.NormalizeLotNo(line.LotNo);

            decimal rawQualQty;
            decimal rawUnqualQty;
            if (line.QualifiedQty <= 0m && line.UnqualifiedQty <= 0m)
            {
                rawQualQty = execQty;
                rawUnqualQty = 0m;
            }
            else if (execQty == line.Qty)
            {
                rawQualQty = line.QualifiedQty;
                rawUnqualQty = line.UnqualifiedQty;
            }
            else
            {
                rawQualQty = Math.Min(execQty, line.QualifiedQty);
                rawUnqualQty = execQty - rawQualQty;
            }

            var stockQualQty = rawQualQty > 0m && effectiveUomId != material.StockUomId
                ? await uomConversionService.ConvertQtyAsync(material.Id, effectiveUomId, material.StockUomId, rawQualQty, ct)
                : rawQualQty;

            var stockUnqualQty = rawUnqualQty > 0m && effectiveUomId != material.StockUomId
                ? await uomConversionService.ConvertQtyAsync(material.Id, effectiveUomId, material.StockUomId, rawUnqualQty, ct)
                : rawUnqualQty;

            var lineBarcodes = doc.GetBarcodesForLine(line.Id);
            var specs = await ResolveBarcodeSpecsAsync(db, lineBarcodes, ct);

            List<BarcodePostingSpec>? qualBarcodes = null;
            List<BarcodePostingSpec>? unqualBarcodes = null;
            if (specs.Count > 0)
            {
                if (stockQualQty > 0m && stockUnqualQty <= 0m)
                {
                    qualBarcodes = specs;
                }
                else if (stockUnqualQty > 0m && stockQualQty <= 0m)
                {
                    unqualBarcodes = specs;
                }
                else
                {
                    qualBarcodes = [];
                    unqualBarcodes = [];
                    var remQual = stockQualQty;
                    foreach (var sp in specs)
                    {
                        var spQty = sp.Qty ?? 0m;
                        if (remQual > 0m)
                        {
                            qualBarcodes.Add(sp);
                            remQual -= spQty;
                        }
                        else
                        {
                            unqualBarcodes.Add(sp);
                        }
                    }
                    if (qualBarcodes.Count == 0) qualBarcodes = null;
                    if (unqualBarcodes.Count == 0) unqualBarcodes = null;
                }
            }

            if (stockQualQty > 0m)
            {
                var normalDim = new InventoryDimensionKey(line.MaterialId, whId, locId, lotNo);
                commands.Add(PostingCommand.In(
                    normalDim,
                    stockQualQty,
                    InventoryChangeTypes.SalesReturnInbound,
                    barcodes: qualBarcodes,
                    lockReason: null,
                    detailReason: line.Remark ?? doc.Remark,
                    sourceLineId: line.Id,
                    qualityStatus: BarcodeQualityStatuses.Qualified,
                    remark: context.Opinion ?? context.Reason ?? line.Remark ?? doc.Remark));
                commandLineIndices.Add(i);
            }

            if (stockUnqualQty > 0m)
            {
                var unqualifiedMode = SalesGateHelper.ReadString(line.ExtraFields, "unqualified_mode")
                    ?? SalesReturnUnqualifiedModes.Lock;

                if (string.Equals(unqualifiedMode, SalesReturnUnqualifiedModes.DefectiveWarehouse, StringComparison.OrdinalIgnoreCase))
                {
                    var toWhId = line.ToWarehouseId ?? doc.ToWarehouseId ?? 0;
                    var toLocId = line.ToLocationId ?? 0;
                    if (toWhId <= 0 || toLocId <= 0)
                    {
                        throw new BizException($"第 {line.Sort} 行不良品仓退货必须指定目标仓库与目标库位", 422, 422);
                    }

                    var defectiveDim = new InventoryDimensionKey(line.MaterialId, toWhId, toLocId, lotNo);
                    commands.Add(PostingCommand.In(
                        defectiveDim,
                        stockUnqualQty,
                        InventoryChangeTypes.SalesReturnInbound,
                        barcodes: unqualBarcodes,
                        lockReason: null,
                        detailReason: line.Remark ?? doc.Remark ?? "销售退货不合格入不良品仓",
                        sourceLineId: line.Id,
                        qualityStatus: BarcodeQualityStatuses.Unqualified,
                        remark: context.Opinion ?? context.Reason ?? line.Remark ?? doc.Remark));
                    commandLineIndices.Add(i);
                }
                else
                {
                    var normalDim = new InventoryDimensionKey(line.MaterialId, whId, locId, lotNo);
                    commands.Add(PostingCommand.In(
                        normalDim,
                        stockUnqualQty,
                        InventoryChangeTypes.SalesReturnInbound,
                        barcodes: unqualBarcodes,
                        lockReason: InventoryLockReasons.QcUnqualified,
                        detailReason: line.Remark ?? doc.Remark ?? "销售退货检验不合格锁定",
                        sourceLineId: line.Id,
                        qualityStatus: BarcodeQualityStatuses.Unqualified,
                        remark: context.Opinion ?? context.Reason ?? line.Remark ?? doc.Remark));
                    commandLineIndices.Add(i);
                }
            }
        }

        if (commands.Count == 0)
        {
            return;
        }

        var batchResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = $"doc:{SalesDocTypes.Return}:{doc.Id}:audit:{doc.Version}:{Guid.NewGuid():N}",
            SourcePage = SalesDocTypes.Return,
            SourceId = doc.Id,
            SourceLineId = context.LineId,
            SourceNo = doc.DocNo,
            Action = "audit",
            Remark = context.Opinion ?? context.Reason ?? doc.Remark,
            Commands = commands
        }, ct);

        doc.PostingId = batchResult.PostingId;
        doc.ReversedPostingId = null;
        context.PostingResult = batchResult;

        for (var i = 0; i < targets.Count; i++)
        {
            var (line, execQty) = targets[i];
            line.ExecutedQty += execQty;
            line.PostingId = batchResult.PostingId;

            if (!SalesGateHelper.TryGetValueIgnoreCase(line.ExtraFields, "unqualified_mode", out _))
            {
                line.ExtraFields["unqualified_mode"] = SalesReturnUnqualifiedModes.Lock;
            }
            if (!SalesGateHelper.TryGetValueIgnoreCase(line.ExtraFields, "inspect_conclusion", out _))
            {
                line.ExtraFields["inspect_conclusion"] = SalesReturnInspectConclusions.Pending;
            }
            line.ExtraFields["chain_written_back"] = true;
        }

        for (var cIdx = 0; cIdx < commandLineIndices.Count && cIdx < batchResult.CommandResults.Count; cIdx++)
        {
            var lineIdx = commandLineIndices[cIdx];
            var line = targets[lineIdx].Line;
            var cmdRes = batchResult.CommandResults[cIdx];
            SyncBarcodeResults(doc, line.Id, cmdRes.BarcodeResults);
        }
    }

    public async Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
    {
        if (context.Action is DocAction.Close or DocAction.Reopen)
        {
            await SalesExtensionHelper.SyncLinksOnCloseOrReopenAsync(
                context, context.Document.DocType, _timeProvider.GetUtcNow().UtcDateTime, ct);
            return;
        }

        if (context.Action is not (DocAction.Audit or DocAction.Unaudit or DocAction.RevokeLine))
        {
            return;
        }

        var beforeMap = context.Items.TryGetValue(BeforeQtyKey, out var raw) && raw is Dictionary<long, decimal> map
            ? map
            : new Dictionary<long, decimal>();

        var db = context.Db;
        var doc = context.Document;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var isReverse = context.Action is DocAction.Unaudit or DocAction.RevokeLine;

        var deliveryDeltas = new Dictionary<long, decimal>();
        var touchedReturnLineIds = new List<long>();

        foreach (var line in doc.Lines)
        {
            var before = beforeMap.GetValueOrDefault(line.Id);
            var delta = line.ExecutedQty - before;
            if (delta == 0m)
            {
                continue;
            }

            touchedReturnLineIds.Add(line.Id);

            var deliveryLineId = SalesGateHelper.ReadLong(line.ExtraFields, "delivery_line_id")
                ?? (string.Equals(line.SourcePage?.Trim(), SalesDocTypes.Delivery, StringComparison.OrdinalIgnoreCase)
                    ? line.SourceLineId
                    : null);

            if (deliveryLineId is > 0)
            {
                deliveryDeltas[deliveryLineId.Value] = deliveryDeltas.GetValueOrDefault(deliveryLineId.Value) + delta;
            }
        }

        if (touchedReturnLineIds.Count > 0)
        {
            var flag = !isReverse;
            await db.Updateable<WmsSalReturnLine>()
                .SetColumns(l => new WmsSalReturnLine { ChainWrittenBack = flag, UpdatedBy = context.UserId, UpdatedAt = now })
                .Where(l => touchedReturnLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ExecuteCommandAsync(ct);

            foreach (var l in doc.Lines.Where(x => touchedReturnLineIds.Contains(x.Id)))
            {
                l.ExtraFields["chain_written_back"] = flag;
            }
        }

        if (deliveryDeltas.Count == 0)
        {
            return;
        }

        var deliveryLineIds = deliveryDeltas.Keys.OrderBy(id => id).ToList();
        await dbLockManager.LockRowsAsync(db, SalesTables.DeliveryLine, deliveryLineIds, ct);

        var deliveryLines = await db.Queryable<WmsSalDeliveryLine>()
            .Where(l => deliveryLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
            .ToListAsync(ct);

        var orderDeltas = new Dictionary<long, decimal>();
        var dlUpdates = new List<(long, long, string, decimal, decimal)>(deliveryLines.Count);
        foreach (var dl in deliveryLines)
        {
            var delta = deliveryDeltas[dl.Id];
            var oldVal = dl.ReturnedQty;
            dl.ReturnedQty = Math.Max(0m, dl.ReturnedQty + delta);
            dl.UpdatedBy = context.UserId;
            dl.UpdatedAt = now;
            await db.Updateable(dl)
                .UpdateColumns(x => new { x.ReturnedQty, x.UpdatedBy, x.UpdatedAt })
                .ExecuteCommandAsync(ct);
            dlUpdates.Add((dl.HeaderId, dl.Id, "returned_qty", oldVal, dl.ReturnedQty));

            if (dl.SourceLineId is > 0
                && string.Equals(dl.SourcePage?.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase))
            {
                orderDeltas[dl.SourceLineId.Value] = orderDeltas.GetValueOrDefault(dl.SourceLineId.Value) + delta;
            }
        }

        var fallbackReturnTargets = doc.Lines
            .Where(l => l.SourceLineId is > 0)
            .GroupBy(l => l.SourceLineId!.Value)
            .ToDictionary(g => g.Key, g => g.First().Id);

        await SalesExtensionHelper.RecordWritebackLogsForLinksAsync(
            db, context.TenantId, context.UserId, doc.DocType, doc.Id, SalesDocTypes.Delivery, dlUpdates, now, ct, fallbackReturnTargets);

        if (orderDeltas.Count > 0)
        {
            var orderLineIds = orderDeltas.Keys.OrderBy(id => id).ToList();
            await dbLockManager.LockRowsAsync(db, SalesTables.OrderLine, orderLineIds, ct);

            var orderLines = await db.Queryable<WmsSalOrderLine>()
                .Where(l => orderLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct);

            foreach (var ol in orderLines)
            {
                ol.ReturnedQty = Math.Max(0m, ol.ReturnedQty + orderDeltas[ol.Id]);
                ol.UpdatedBy = context.UserId;
                ol.UpdatedAt = now;
                await db.Updateable(ol)
                    .UpdateColumns(x => new { x.ReturnedQty, x.UpdatedBy, x.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    private static async Task<List<BarcodePostingSpec>> ResolveBarcodeSpecsAsync(
        ISqlSugarClient db,
        IReadOnlyList<DocumentBarcodeRecord> records,
        CancellationToken ct)
    {
        var specs = new List<BarcodePostingSpec>();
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
                    specs.Add(new BarcodePostingSpec(bc.Id, rec.Qty > 0m ? rec.Qty : bc.Qty));
                }
            }
        }
        return specs;
    }

    private static void SyncBarcodeResults(
        DocumentAggregate doc,
        long lineId,
        IReadOnlyList<BarcodePostingResult> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        var lineRecords = doc.GetBarcodesForLine(lineId);
        foreach (var br in results)
        {
            var rec = lineRecords.FirstOrDefault(r =>
                r.BarcodeId == br.BarcodeId || string.Equals(r.BarcodeCode, br.Code, StringComparison.Ordinal));
            if (rec is null)
            {
                continue;
            }

            rec.BarcodeId ??= br.BarcodeId;
            if (string.IsNullOrWhiteSpace(rec.BarcodeCode))
            {
                rec.BarcodeCode = br.Code;
            }
            rec.Action = BarcodePostingActions.Return;
            rec.IsReversed = false;
            rec.Progress = DocProgresses.Completed;
        }
    }
}
