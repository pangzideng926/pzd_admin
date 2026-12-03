using System.Data;
using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.Inventory.Services;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using Microsoft.AspNetCore.Http;
using MiniExcelLibs;
using SqlSugar;

namespace Admin.Server.Features.Mes.Completion.Services;

/// <summary>
/// 生产谱系追溯、召回影响报告及受影响库存一键冻结服务实现（S7 B7-02 / B7-03）。
/// </summary>
public sealed class MesGenealogyService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IInventoryPostingKernel postingKernel,
    IDataScopeContext? dataScopeContext = null,
    TimeProvider? timeProvider = null) : IMesGenealogyService
{
    private const int MaxTraceDepth = 20;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record TraceDimension(long MaterialId, string LotNo, string? BarcodeCode);
    private sealed record ChildConsumptionItem(
        long MaterialId,
        string LotNo,
        string? BarcodeCode,
        decimal Qty,
        string ConsumptionType,
        string ConsumptionDocNo);

    public async Task<IReadOnlyList<GenealogyLinkDto>> RecordFromCompletionAsync(
        MesCompletionReceipt receipt,
        IReadOnlyList<GeneratedBarcodeInfoDto> generatedBarcodes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var tenantId = receipt.TenantId > 0
            ? receipt.TenantId
            : MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);

        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var existing = await db.Queryable<MesGenealogy>()
            .Where(g => g.TenantId == tenantId
                        && !g.IsDeleted
                        && !g.IsReversed
                        && g.CompletionReceiptId == receipt.Id)
            .OrderBy(g => g.Id)
            .ToListAsync(ct);

        if (existing.Count > 0)
        {
            return await MapLinkDtosAsync(tenantId, existing.Select(x => (x, 1)).ToList(), ct);
        }

        var childConsumptions = await CollectWorkOrderChildConsumptionsAsync(tenantId, receipt.WorkOrderId, ct);
        if (childConsumptions.Count == 0)
        {
            return [];
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? receipt.AuditedBy ?? receipt.CreatedBy;
        var parentLotNo = InventoryLotHelper.NormalizeLotNo(receipt.LotNo);

        var parentTargets = generatedBarcodes.Count > 0
            ? generatedBarcodes.Select(b => (BarcodeCode: (string?)b.Code, Qty: b.Qty)).ToList()
            : [(BarcodeCode: (string?)null, Qty: receipt.Qty)];

        var entities = new List<MesGenealogy>(parentTargets.Count * childConsumptions.Count);
        foreach (var parent in parentTargets)
        {
            foreach (var child in childConsumptions)
            {
                entities.Add(new MesGenealogy
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CompletionReceiptId = receipt.Id,
                    WorkOrderId = receipt.WorkOrderId,
                    WoNo = receipt.WoNo,
                    ParentMaterialId = receipt.MaterialId,
                    ParentLotNo = parentLotNo,
                    ParentBarcodeCode = parent.BarcodeCode,
                    ParentQty = parent.Qty,
                    ChildMaterialId = child.MaterialId,
                    ChildLotNo = child.LotNo,
                    ChildBarcodeCode = child.BarcodeCode,
                    ChildQty = child.Qty,
                    ConsumptionType = child.ConsumptionType,
                    ConsumptionDocNo = child.ConsumptionDocNo,
                    IsReversed = false,
                    LinkedAt = now,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                });
            }
        }

        foreach (var chunk in entities.Chunk(100))
        {
            await db.Insertable(chunk.ToList()).ExecuteCommandAsync(ct);
        }

        return await MapLinkDtosAsync(tenantId, entities.Select(x => (x, 1)).ToList(), ct);
    }

    public async Task MarkReversedByCompletionAsync(long completionReceiptId, CancellationToken ct = default)
    {
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        if (completionReceiptId <= 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var userId = currentUser.UserId ?? 0;

        await db.Updateable<MesGenealogy>()
            .SetColumns(g => new MesGenealogy
            {
                IsReversed = true,
                UpdatedBy = userId,
                UpdatedAt = now
            })
            .Where(g => g.TenantId == tenantId && !g.IsDeleted && g.CompletionReceiptId == completionReceiptId && !g.IsReversed)
            .ExecuteCommandAsync(ct);
    }

    public async Task<GenealogyForwardTraceResultDto> ForwardTraceAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var (rootMatId, rootLotNo, rootBarcode) = await NormalizeAndEnrichQueryAsync(tenantId, query, ct);
        var (nodes, linksWithDepth) = await TraverseForwardAsync(tenantId, rootMatId, rootLotNo, rootBarcode, ct);

        var affectedDimensions = CollectAffectedDimensions(nodes, rootMatId, rootLotNo, rootBarcode);
        var inStockItems = await QueryAffectedInStockAsync(tenantId, affectedDimensions, ct);
        var wipWorkOrders = await QueryAffectedWipWorkOrdersAsync(tenantId, affectedDimensions, linksWithDepth.Select(x => x.Link.WorkOrderId).ToList(), ct);
        var shippedDeliveries = await QueryAffectedSalesDeliveriesAsync(tenantId, affectedDimensions, ct);

        var matMap = await LoadMaterialMapAsync(
            tenantId,
            nodes.Select(n => n.MaterialId).Concat(rootMatId.HasValue ? [rootMatId.Value] : []).Distinct().ToList(),
            ct);
        MdMaterial? rootMat = rootMatId.HasValue && matMap.TryGetValue(rootMatId.Value, out var rm) ? rm : null;

        return new GenealogyForwardTraceResultDto
        {
            RootMaterialId = rootMatId,
            RootMaterialCode = rootMat?.Code,
            RootMaterialName = rootMat?.Name,
            RootLotNo = rootLotNo,
            RootBarcodeCode = rootBarcode,
            Nodes = nodes,
            Links = await MapLinkDtosAsync(tenantId, linksWithDepth, ct),
            InStockItems = inStockItems,
            WipWorkOrders = wipWorkOrders,
            ShippedDeliveries = shippedDeliveries
        };
    }

    public async Task<GenealogyBackwardTraceResultDto> BackwardTraceAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var (targetMatId, targetLotNo, targetBarcode) = await NormalizeAndEnrichQueryAsync(tenantId, query, ct);
        var (nodes, linksWithDepth) = await TraverseBackwardAsync(tenantId, targetMatId, targetLotNo, targetBarcode, ct);

        var affectedDimensions = CollectAffectedDimensions(nodes, targetMatId, targetLotNo, targetBarcode);
        var purchaseSources = await QueryPurchaseSourcesAsync(tenantId, affectedDimensions, ct);

        var matMap = await LoadMaterialMapAsync(
            tenantId,
            nodes.Select(n => n.MaterialId).Concat(targetMatId.HasValue ? [targetMatId.Value] : []).Distinct().ToList(),
            ct);
        MdMaterial? targetMat = targetMatId.HasValue && matMap.TryGetValue(targetMatId.Value, out var tm) ? tm : null;

        return new GenealogyBackwardTraceResultDto
        {
            TargetMaterialId = targetMatId,
            TargetMaterialCode = targetMat?.Code,
            TargetMaterialName = targetMat?.Name,
            TargetLotNo = targetLotNo,
            TargetBarcodeCode = targetBarcode,
            Nodes = nodes,
            Links = await MapLinkDtosAsync(tenantId, linksWithDepth, ct),
            PurchaseSources = purchaseSources
        };
    }

    public async Task<RecallReportDto> GetRecallReportAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default)
    {
        var forward = await ForwardTraceAsync(query, ct);

        return new RecallReportDto
        {
            RootMaterialId = forward.RootMaterialId,
            RootMaterialCode = forward.RootMaterialCode,
            RootMaterialName = forward.RootMaterialName,
            RootLotNo = forward.RootLotNo,
            RootBarcodeCode = forward.RootBarcodeCode,
            GeneratedAt = _timeProvider.GetUtcNow().UtcDateTime,
            AffectedLotCount = forward.Nodes
                .Select(n => (n.MaterialId, n.LotNo))
                .Distinct()
                .Count(),
            TotalInStockOnHand = forward.InStockItems.Sum(x => x.OnHand),
            TotalInStockLocked = forward.InStockItems.Sum(x => x.Locked),
            TotalInStockAvailable = forward.InStockItems.Sum(x => x.Available),
            TotalWipQty = forward.WipWorkOrders.Sum(x => x.WipQty),
            TotalShippedQty = forward.ShippedDeliveries.Sum(x => x.Qty),
            AffectedNodes = forward.Nodes,
            Links = forward.Links,
            InStockItems = forward.InStockItems,
            WipWorkOrders = forward.WipWorkOrders,
            ShippedDeliveries = forward.ShippedDeliveries
        };
    }

    public async Task<(byte[] Content, string FileName)> ExportRecallReportAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default)
    {
        var report = await GetRecallReportAsync(query, ct);

        using var stockTable = new DataTable();
        stockTable.Columns.Add("仓库编码", typeof(string));
        stockTable.Columns.Add("仓库名称", typeof(string));
        stockTable.Columns.Add("库位编码", typeof(string));
        stockTable.Columns.Add("物料编码", typeof(string));
        stockTable.Columns.Add("物料名称", typeof(string));
        stockTable.Columns.Add("批次号", typeof(string));
        stockTable.Columns.Add("在库数量", typeof(decimal));
        stockTable.Columns.Add("已锁数量", typeof(decimal));
        stockTable.Columns.Add("预留数量", typeof(decimal));
        stockTable.Columns.Add("可用数量", typeof(decimal));

        foreach (var item in report.InStockItems)
        {
            var r = stockTable.NewRow();
            r["仓库编码"] = item.WarehouseCode;
            r["仓库名称"] = item.WarehouseName;
            r["库位编码"] = item.LocationCode;
            r["物料编码"] = item.MaterialCode;
            r["物料名称"] = item.MaterialName;
            r["批次号"] = item.LotNo;
            r["在库数量"] = item.OnHand;
            r["已锁数量"] = item.Locked;
            r["预留数量"] = item.Reserved;
            r["可用数量"] = item.Available;
            stockTable.Rows.Add(r);
        }

        using var wipTable = new DataTable();
        wipTable.Columns.Add("工单号", typeof(string));
        wipTable.Columns.Add("成品编码", typeof(string));
        wipTable.Columns.Add("成品名称", typeof(string));
        wipTable.Columns.Add("工单状态", typeof(string));
        wipTable.Columns.Add("计划数量", typeof(decimal));
        wipTable.Columns.Add("已完工数量", typeof(decimal));
        wipTable.Columns.Add("在制数量", typeof(decimal));

        foreach (var wo in report.WipWorkOrders)
        {
            var r = wipTable.NewRow();
            r["工单号"] = wo.WoNo;
            r["成品编码"] = wo.MaterialCode;
            r["成品名称"] = wo.MaterialName;
            r["工单状态"] = wo.Status;
            r["计划数量"] = wo.PlanQty;
            r["已完工数量"] = wo.CompletedQty;
            r["在制数量"] = wo.WipQty;
            wipTable.Rows.Add(r);
        }

        using var shippedTable = new DataTable();
        shippedTable.Columns.Add("销售发货单号", typeof(string));
        shippedTable.Columns.Add("发货日期", typeof(string));
        shippedTable.Columns.Add("客户编码", typeof(string));
        shippedTable.Columns.Add("客户名称", typeof(string));
        shippedTable.Columns.Add("物料编码", typeof(string));
        shippedTable.Columns.Add("物料名称", typeof(string));
        shippedTable.Columns.Add("批次号", typeof(string));
        shippedTable.Columns.Add("条码号", typeof(string));
        shippedTable.Columns.Add("发货数量", typeof(decimal));

        foreach (var del in report.ShippedDeliveries)
        {
            var r = shippedTable.NewRow();
            r["销售发货单号"] = del.DeliveryNo;
            r["发货日期"] = del.DeliveryDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
            r["客户编码"] = del.PartnerCode ?? string.Empty;
            r["客户名称"] = del.PartnerName ?? string.Empty;
            r["物料编码"] = del.MaterialCode;
            r["物料名称"] = del.MaterialName;
            r["批次号"] = del.LotNo;
            r["条码号"] = del.BarcodeCode ?? string.Empty;
            r["发货数量"] = del.Qty;
            shippedTable.Rows.Add(r);
        }

        var sheets = new Dictionary<string, object>
        {
            ["受影响在库库存"] = stockTable,
            ["受影响在制工单"] = wipTable,
            ["受影响已发货清单"] = shippedTable
        };

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, sheets);
        var fileName = $"mes-recall-report-{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx";
        return (ms.ToArray(), fileName);
    }

    public async Task<RecallFreezeResultDto> FreezeAffectedInventoryAsync(
        RecallFreezeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tenantId = MesCompletionHelper.ResolveTenantId(currentTenant, currentUser);
        await MesFeatureGuard.EnsureMesEnabledAsync(db, tenantId, ct);

        var traceQuery = new GenealogyTraceQuery
        {
            MaterialId = request.MaterialId,
            LotNo = request.LotNo,
            BarcodeCode = request.BarcodeCode
        };

        var report = await GetRecallReportAsync(traceQuery, ct);

        var freezeTargets = report.InStockItems
            .Where(item => item.Available > 0m)
            .OrderBy(item => item.MaterialId)
            .ThenBy(item => item.WarehouseId)
            .ThenBy(item => item.LocationId)
            .ThenBy(item => item.LotNo, StringComparer.Ordinal)
            .ToList();

        var alreadyLockedQty = report.InStockItems.Sum(x => x.Locked);

        if (freezeTargets.Count == 0)
        {
            return new RecallFreezeResultDto
            {
                PostingId = null,
                Duplicated = false,
                FrozenCount = 0,
                TotalFrozenQty = 0m,
                AlreadyLockedQty = alreadyLockedQty,
                Message = report.InStockItems.Count == 0
                    ? "未命中需要冻结的在库库存"
                    : "受影响在库可用库存已全部处于锁定/冻结状态，无需重复冻结",
                Items = []
            };
        }

        foreach (var item in freezeTargets)
        {
            MesCompletionHelper.EnsureWarehouseAccess(dataScopeContext, item.WarehouseId);
        }

        var reason = MesCompletionHelper.NormalizeOptional(request.Reason)
            ?? $"质量召回一键冻结（批次/条码：{report.RootLotNo ?? report.RootBarcodeCode ?? "-"}）";

        var commands = freezeTargets.Select(item => PostingCommand.Lock(
            key: new InventoryDimensionKey(item.MaterialId, item.WarehouseId, item.LocationId, item.LotNo),
            qty: item.Available,
            lockReason: InventoryLockReasons.QcUnqualified,
            detailReason: reason,
            remark: reason)).ToList();

        var sourceId = report.RootMaterialId is > 0
            ? report.RootMaterialId.Value
            : freezeTargets[0].BalanceId;

        var idempotencyKey = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? $"mes_recall_freeze:{tenantId}:{request.IdempotencyKey.Trim()}"
            : $"mes_recall_freeze:{tenantId}:{Guid.NewGuid():N}";

        var postResult = await postingKernel.PostAsync(new PostingBatchRequest
        {
            IdempotencyKey = idempotencyKey,
            SourcePage = "mes_genealogy_recall",
            SourceId = sourceId,
            SourceNo = report.RootLotNo ?? report.RootBarcodeCode ?? $"RECALL-{sourceId}",
            Action = "recall_freeze",
            SeqNo = 1,
            OccurredAt = _timeProvider.GetUtcNow().UtcDateTime,
            Remark = reason,
            Commands = commands
        }, ct);

        var frozenItems = new List<RecallFreezeItemDto>(freezeTargets.Count);
        for (var i = 0; i < freezeTargets.Count; i++)
        {
            var item = freezeTargets[i];
            var cmdRes = i < postResult.CommandResults.Count ? postResult.CommandResults[i] : null;
            frozenItems.Add(new RecallFreezeItemDto
            {
                LockId = cmdRes?.LockId,
                BalanceId = item.BalanceId,
                WarehouseId = item.WarehouseId,
                WarehouseCode = item.WarehouseCode,
                WarehouseName = item.WarehouseName,
                LocationId = item.LocationId,
                LocationCode = item.LocationCode,
                MaterialId = item.MaterialId,
                MaterialCode = item.MaterialCode,
                MaterialName = item.MaterialName,
                LotNo = item.LotNo,
                FrozenQty = item.Available
            });
        }

        return new RecallFreezeResultDto
        {
            PostingId = postResult.PostingId,
            Duplicated = postResult.Duplicated,
            FrozenCount = frozenItems.Count,
            TotalFrozenQty = frozenItems.Sum(x => x.FrozenQty),
            AlreadyLockedQty = alreadyLockedQty,
            Message = $"已冻结 {frozenItems.Count} 条在库库存记录，合计锁定 {frozenItems.Sum(x => x.FrozenQty):0.####}",
            Items = frozenItems
        };
    }

    // ==================== 谱系采集与递归引擎 ====================

    private async Task<List<ChildConsumptionItem>> CollectWorkOrderChildConsumptionsAsync(
        long tenantId,
        long workOrderId,
        CancellationToken ct)
    {
        var items = new List<ChildConsumptionItem>();

        var hasLedgerTables = db.DbMaintenance.IsAnyTable("inv_ledger", false)
                              && db.DbMaintenance.IsAnyTable("inv_ledger_barcode", false);

        // 1. 领/补料单明细（仅已审核且未反审核）
        if (db.DbMaintenance.IsAnyTable("mes_prod_issue", false)
            && db.DbMaintenance.IsAnyTable("mes_prod_issue_line", false))
        {
            var issues = await db.Queryable<MesProdIssue>()
                .Where(i => i.TenantId == tenantId
                            && !i.IsDeleted
                            && i.WorkOrderId == workOrderId
                            && i.DocStatus == MesMaterialDocStatuses.Audited)
                .OrderBy(i => i.Id)
                .ToListAsync(ct);

            if (issues.Count > 0)
            {
                var issueMap = issues.ToDictionary(i => i.Id);
                var issueIds = issues.Select(i => i.Id).ToList();
                var issueLines = await db.Queryable<MesProdIssueLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && issueIds.Contains(l.IssueId))
                    .OrderBy(l => l.IssueId)
                    .OrderBy(l => l.LineNo)
                    .ToListAsync(ct);

                var postingIds = issues.Where(i => i.PostingId is > 0).Select(i => i.PostingId!.Value).Distinct().ToList();
                var ledgerBarcodeLookup = hasLedgerTables && postingIds.Count > 0
                    ? await LoadLedgerBarcodeMapByPostingAsync(tenantId, postingIds, ct)
                    : new Dictionary<(long PostingId, long? SourceLineId, long MaterialId, string LotNo), List<(string BarcodeCode, decimal Qty)>>();

                foreach (var line in issueLines)
                {
                    if (!issueMap.TryGetValue(line.IssueId, out var issue))
                    {
                        continue;
                    }

                    var normLot = InventoryLotHelper.NormalizeLotNo(line.LotNo);
                    List<(string BarcodeCode, decimal Qty)>? lineBarcodes = null;
                    if (issue.PostingId is > 0)
                    {
                        ledgerBarcodeLookup.TryGetValue((issue.PostingId.Value, line.Id, line.MaterialId, normLot), out lineBarcodes);
                        if (lineBarcodes is null || lineBarcodes.Count == 0)
                        {
                            ledgerBarcodeLookup.TryGetValue((issue.PostingId.Value, null, line.MaterialId, normLot), out lineBarcodes);
                        }
                    }

                    if (lineBarcodes is { Count: > 0 })
                    {
                        foreach (var (bcCode, bcQty) in lineBarcodes)
                        {
                            items.Add(new ChildConsumptionItem(
                                line.MaterialId,
                                normLot,
                                bcCode,
                                bcQty,
                                MesGenealogyConsumptionTypes.Issue,
                                issue.IssueNo));
                        }
                    }
                    else
                    {
                        items.Add(new ChildConsumptionItem(
                            line.MaterialId,
                            normLot,
                            null,
                            line.Qty,
                            MesGenealogyConsumptionTypes.Issue,
                            issue.IssueNo));
                    }
                }
            }
        }

        // 2. 倒扣料追溯日志（仅未冲回且实际扣减 > 0）
        if (db.DbMaintenance.IsAnyTable("mes_backflush_log", false))
        {
            var bfLogs = await db.Queryable<MesBackflushLog>()
                .Where(b => b.TenantId == tenantId
                            && !b.IsDeleted
                            && b.WorkOrderId == workOrderId
                            && !b.IsReversed
                            && b.ReversalOfId == null
                            && b.DeductedQty > 0m)
                .OrderBy(b => b.Id)
                .ToListAsync(ct);

            if (bfLogs.Count > 0)
            {
                var bfPostingIds = bfLogs.Where(b => b.PostingId is > 0).Select(b => b.PostingId!.Value).Distinct().ToList();
                var bfBarcodeLookup = hasLedgerTables && bfPostingIds.Count > 0
                    ? await LoadLedgerBarcodeMapByPostingAsync(tenantId, bfPostingIds, ct)
                    : new Dictionary<(long PostingId, long? SourceLineId, long MaterialId, string LotNo), List<(string BarcodeCode, decimal Qty)>>();

                foreach (var log in bfLogs)
                {
                    var normLot = InventoryLotHelper.NormalizeLotNo(log.LotNo);
                    List<(string BarcodeCode, decimal Qty)>? logBarcodes = null;
                    if (log.PostingId is > 0)
                    {
                        if (log.WoMaterialId is > 0)
                        {
                            bfBarcodeLookup.TryGetValue((log.PostingId.Value, log.WoMaterialId, log.MaterialId, normLot), out logBarcodes);
                        }
                        if (logBarcodes is null || logBarcodes.Count == 0)
                        {
                            bfBarcodeLookup.TryGetValue((log.PostingId.Value, null, log.MaterialId, normLot), out logBarcodes);
                        }
                    }

                    if (logBarcodes is { Count: > 0 })
                    {
                        foreach (var (bcCode, bcQty) in logBarcodes)
                        {
                            items.Add(new ChildConsumptionItem(
                                log.MaterialId,
                                normLot,
                                bcCode,
                                bcQty,
                                MesGenealogyConsumptionTypes.Backflush,
                                log.BackflushNo));
                        }
                    }
                    else
                    {
                        items.Add(new ChildConsumptionItem(
                            log.MaterialId,
                            normLot,
                            null,
                            log.DeductedQty,
                            MesGenealogyConsumptionTypes.Backflush,
                            log.BackflushNo));
                    }
                }
            }
        }

        return items;
    }

    private async Task<Dictionary<(long PostingId, long? SourceLineId, long MaterialId, string LotNo), List<(string BarcodeCode, decimal Qty)>>>
        LoadLedgerBarcodeMapByPostingAsync(
            long tenantId,
            IReadOnlyList<long> postingIds,
            CancellationToken ct)
    {
        var result = new Dictionary<(long PostingId, long? SourceLineId, long MaterialId, string LotNo), List<(string BarcodeCode, decimal Qty)>>();
        if (postingIds.Count == 0)
        {
            return result;
        }

        var ledgers = await db.Queryable<InvLedger>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && postingIds.Contains(l.PostingId))
            .ToListAsync(ct);

        if (ledgers.Count == 0)
        {
            return result;
        }

        var ledgerMap = ledgers.ToDictionary(l => l.Id);
        var ledgerIds = ledgers.Select(l => l.Id).ToList();

        var ledgerBarcodes = await db.Queryable<InvLedgerBarcode>()
            .Where(lb => lb.TenantId == tenantId && !lb.IsDeleted && ledgerIds.Contains(lb.LedgerId))
            .ToListAsync(ct);

        foreach (var lb in ledgerBarcodes)
        {
            if (!ledgerMap.TryGetValue(lb.LedgerId, out var ledger))
            {
                continue;
            }

            var normLot = InventoryLotHelper.NormalizeLotNo(lb.LotNo);
            if (ledger.SourceLineId is > 0)
            {
                var exactKey = (ledger.PostingId, (long?)ledger.SourceLineId.Value, lb.MaterialId, normLot);
                if (!result.TryGetValue(exactKey, out var exactList))
                {
                    exactList = [];
                    result[exactKey] = exactList;
                }
                exactList.Add((lb.BarcodeCode, lb.Qty));
            }

            var fallbackKey = (ledger.PostingId, (long?)null, lb.MaterialId, normLot);
            if (!result.TryGetValue(fallbackKey, out var fbList))
            {
                fbList = [];
                result[fallbackKey] = fbList;
            }
            fbList.Add((lb.BarcodeCode, lb.Qty));
        }

        return result;
    }

    private async Task<(long? MaterialId, string? LotNo, string? BarcodeCode)> NormalizeAndEnrichQueryAsync(
        long tenantId,
        GenealogyTraceQuery query,
        CancellationToken ct)
    {
        var materialId = query.MaterialId is > 0 ? query.MaterialId : null;
        var lotNo = string.IsNullOrWhiteSpace(query.LotNo) ? null : query.LotNo.Trim();
        var barcodeCode = string.IsNullOrWhiteSpace(query.BarcodeCode) ? null : query.BarcodeCode.Trim();

        if (!materialId.HasValue && lotNo is null && barcodeCode is null)
        {
            throw new BizException("请至少提供批次号（lotNo）、条码号（barcodeCode）或物料 ID（materialId）之一", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        if (barcodeCode is not null && db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            var bc = await db.Queryable<BcBarcode>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.Code == barcodeCode)
                .FirstAsync(ct);

            if (bc is not null)
            {
                materialId ??= bc.MaterialId;
                if (lotNo is null && !string.IsNullOrWhiteSpace(bc.LotNo))
                {
                    lotNo = bc.LotNo.Trim();
                }
            }
        }

        return (materialId, lotNo, barcodeCode);
    }

    private async Task<(List<GenealogyBatchNodeDto> Nodes, List<(MesGenealogy Link, int Depth)> Links)> TraverseForwardAsync(
        long tenantId,
        long? rootMaterialId,
        string? rootLotNo,
        string? rootBarcodeCode,
        CancellationToken ct)
    {
        var allLinks = await db.Queryable<MesGenealogy>()
            .Where(g => g.TenantId == tenantId && !g.IsDeleted && !g.IsReversed)
            .OrderBy(g => g.Id)
            .ToListAsync(ct);

        var visitedFrontiers = new HashSet<(long MaterialId, string LotNo, string BarcodeCode)>();
        var queue = new Queue<(long? MaterialId, string? LotNo, string? BarcodeCode, int Depth)>();
        queue.Enqueue((rootMaterialId, rootLotNo, rootBarcodeCode, 0));

        var matchedLinkIds = new HashSet<long>();
        var resultLinks = new List<(MesGenealogy Link, int Depth)>();
        var discoveredNodes = new Dictionary<(long MaterialId, string LotNo, string BarcodeCode), int>();

        if (rootMaterialId.HasValue)
        {
            var normLot = InventoryLotHelper.NormalizeLotNo(rootLotNo);
            var bc = rootBarcodeCode ?? string.Empty;
            discoveredNodes[(rootMaterialId.Value, normLot, bc)] = 0;
        }

        while (queue.Count > 0)
        {
            var (matId, lotNo, bcCode, depth) = queue.Dequeue();
            if (depth >= MaxTraceDepth)
            {
                continue;
            }

            if (matId.HasValue)
            {
                var normKey = (matId.Value, InventoryLotHelper.NormalizeLotNo(lotNo), bcCode ?? string.Empty);
                if (!visitedFrontiers.Add(normKey))
                {
                    continue;
                }
            }

            var normSearchLot = lotNo is null ? null : InventoryLotHelper.NormalizeLotNo(lotNo);

            var childrenMatch = allLinks.Where(g =>
            {
                if (matId.HasValue && g.ChildMaterialId != matId.Value)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(bcCode))
                {
                    if (!string.IsNullOrWhiteSpace(g.ChildBarcodeCode))
                    {
                        if (!string.Equals(g.ChildBarcodeCode, bcCode, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                    else if (normSearchLot is not null)
                    {
                        if (!string.Equals(InventoryLotHelper.NormalizeLotNo(g.ChildLotNo), normSearchLot, StringComparison.Ordinal))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        return false;
                    }
                }
                else if (normSearchLot is not null)
                {
                    if (!string.Equals(InventoryLotHelper.NormalizeLotNo(g.ChildLotNo), normSearchLot, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                return true;
            }).ToList();

            foreach (var link in childrenMatch)
            {
                var nextDepth = depth + 1;
                var childKey = (link.ChildMaterialId, InventoryLotHelper.NormalizeLotNo(link.ChildLotNo), link.ChildBarcodeCode ?? string.Empty);
                if (!discoveredNodes.ContainsKey(childKey))
                {
                    discoveredNodes[childKey] = depth;
                }

                if (matchedLinkIds.Add(link.Id))
                {
                    resultLinks.Add((link, nextDepth));
                }

                var parentLot = InventoryLotHelper.NormalizeLotNo(link.ParentLotNo);
                var parentBc = link.ParentBarcodeCode ?? string.Empty;
                var parentKey = (link.ParentMaterialId, parentLot, parentBc);
                if (!discoveredNodes.ContainsKey(parentKey))
                {
                    discoveredNodes[parentKey] = nextDepth;
                }

                queue.Enqueue((link.ParentMaterialId, parentLot, link.ParentBarcodeCode, nextDepth));

                // 若下游投料仅按批号未扫条码，同步按同批号（无条码）继续向下匹配嵌套半成品 BOM
                if (!string.IsNullOrWhiteSpace(link.ParentBarcodeCode) && !string.IsNullOrWhiteSpace(parentLot))
                {
                    queue.Enqueue((link.ParentMaterialId, parentLot, null, nextDepth));
                }
            }
        }

        // 若起始查询未传 MaterialId，通过领料/倒扣/库存补充根节点以便后续查询在库/在制/发货
        if (!rootMaterialId.HasValue && discoveredNodes.Count == 0 && (rootLotNo is not null || rootBarcodeCode is not null))
        {
            var resolvedMatIds = await InferMaterialIdsForLotOrBarcodeAsync(tenantId, rootLotNo, rootBarcodeCode, ct);
            foreach (var mid in resolvedMatIds)
            {
                discoveredNodes[(mid, InventoryLotHelper.NormalizeLotNo(rootLotNo), rootBarcodeCode ?? string.Empty)] = 0;
            }
        }

        var nodes = await BuildBatchNodeDtosAsync(tenantId, discoveredNodes, ct);
        return (nodes, resultLinks);
    }

    private async Task<(List<GenealogyBatchNodeDto> Nodes, List<(MesGenealogy Link, int Depth)> Links)> TraverseBackwardAsync(
        long tenantId,
        long? targetMaterialId,
        string? targetLotNo,
        string? targetBarcodeCode,
        CancellationToken ct)
    {
        var allLinks = await db.Queryable<MesGenealogy>()
            .Where(g => g.TenantId == tenantId && !g.IsDeleted && !g.IsReversed)
            .OrderBy(g => g.Id)
            .ToListAsync(ct);

        var visitedFrontiers = new HashSet<(long MaterialId, string LotNo, string BarcodeCode)>();
        var queue = new Queue<(long? MaterialId, string? LotNo, string? BarcodeCode, int Depth)>();
        queue.Enqueue((targetMaterialId, targetLotNo, targetBarcodeCode, 0));

        var matchedLinkIds = new HashSet<long>();
        var resultLinks = new List<(MesGenealogy Link, int Depth)>();
        var discoveredNodes = new Dictionary<(long MaterialId, string LotNo, string BarcodeCode), int>();

        if (targetMaterialId.HasValue)
        {
            discoveredNodes[(targetMaterialId.Value, InventoryLotHelper.NormalizeLotNo(targetLotNo), targetBarcodeCode ?? string.Empty)] = 0;
        }

        while (queue.Count > 0)
        {
            var (matId, lotNo, bcCode, depth) = queue.Dequeue();
            if (depth >= MaxTraceDepth)
            {
                continue;
            }

            if (matId.HasValue)
            {
                var normKey = (matId.Value, InventoryLotHelper.NormalizeLotNo(lotNo), bcCode ?? string.Empty);
                if (!visitedFrontiers.Add(normKey))
                {
                    continue;
                }
            }

            var normSearchLot = lotNo is null ? null : InventoryLotHelper.NormalizeLotNo(lotNo);

            var parentMatches = allLinks.Where(g =>
            {
                if (matId.HasValue && g.ParentMaterialId != matId.Value)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(bcCode))
                {
                    if (!string.IsNullOrWhiteSpace(g.ParentBarcodeCode))
                    {
                        if (!string.Equals(g.ParentBarcodeCode, bcCode, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                    else if (normSearchLot is not null)
                    {
                        if (!string.Equals(InventoryLotHelper.NormalizeLotNo(g.ParentLotNo), normSearchLot, StringComparison.Ordinal))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        return false;
                    }
                }
                else if (normSearchLot is not null)
                {
                    if (!string.Equals(InventoryLotHelper.NormalizeLotNo(g.ParentLotNo), normSearchLot, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                return true;
            }).ToList();

            foreach (var link in parentMatches)
            {
                var nextDepth = depth + 1;
                var parentKey = (link.ParentMaterialId, InventoryLotHelper.NormalizeLotNo(link.ParentLotNo), link.ParentBarcodeCode ?? string.Empty);
                if (!discoveredNodes.ContainsKey(parentKey))
                {
                    discoveredNodes[parentKey] = depth;
                }

                if (matchedLinkIds.Add(link.Id))
                {
                    resultLinks.Add((link, nextDepth));
                }

                var childLot = InventoryLotHelper.NormalizeLotNo(link.ChildLotNo);
                var childKey = (link.ChildMaterialId, childLot, link.ChildBarcodeCode ?? string.Empty);
                if (!discoveredNodes.ContainsKey(childKey))
                {
                    discoveredNodes[childKey] = nextDepth;
                }

                queue.Enqueue((link.ChildMaterialId, childLot, link.ChildBarcodeCode, nextDepth));
                if (!string.IsNullOrWhiteSpace(link.ChildBarcodeCode) && !string.IsNullOrWhiteSpace(childLot))
                {
                    queue.Enqueue((link.ChildMaterialId, childLot, null, nextDepth));
                }
            }
        }

        if (!targetMaterialId.HasValue && discoveredNodes.Count == 0 && (targetLotNo is not null || targetBarcodeCode is not null))
        {
            var resolvedMatIds = await InferMaterialIdsForLotOrBarcodeAsync(tenantId, targetLotNo, targetBarcodeCode, ct);
            foreach (var mid in resolvedMatIds)
            {
                discoveredNodes[(mid, InventoryLotHelper.NormalizeLotNo(targetLotNo), targetBarcodeCode ?? string.Empty)] = 0;
            }
        }

        var nodes = await BuildBatchNodeDtosAsync(tenantId, discoveredNodes, ct);
        return (nodes, resultLinks);
    }

    private async Task<List<long>> InferMaterialIdsForLotOrBarcodeAsync(
        long tenantId,
        string? lotNo,
        string? barcodeCode,
        CancellationToken ct)
    {
        var ids = new HashSet<long>();
        var normLot = string.IsNullOrWhiteSpace(lotNo) ? null : InventoryLotHelper.NormalizeLotNo(lotNo);

        if (!string.IsNullOrWhiteSpace(barcodeCode) && db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            var bcMats = await db.Queryable<BcBarcode>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.Code == barcodeCode && b.MaterialId != null)
                .Select(b => b.MaterialId!.Value)
                .ToListAsync(ct);
            foreach (var id in bcMats) ids.Add(id);
        }

        if (normLot is not null)
        {
            if (db.DbMaintenance.IsAnyTable("inv_balance", false))
            {
                var balMats = await db.Queryable<InvBalance>()
                    .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.LotNo == normLot)
                    .Select(b => b.MaterialId)
                    .ToListAsync(ct);
                foreach (var id in balMats) ids.Add(id);
            }

            if (db.DbMaintenance.IsAnyTable("mes_prod_issue_line", false))
            {
                var issMats = await db.Queryable<MesProdIssueLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.LotNo == normLot)
                    .Select(l => l.MaterialId)
                    .ToListAsync(ct);
                foreach (var id in issMats) ids.Add(id);
            }

            if (db.DbMaintenance.IsAnyTable("mes_backflush_log", false))
            {
                var bfMats = await db.Queryable<MesBackflushLog>()
                    .Where(b => b.TenantId == tenantId && !b.IsDeleted && !b.IsReversed && b.LotNo == normLot)
                    .Select(b => b.MaterialId)
                    .ToListAsync(ct);
                foreach (var id in bfMats) ids.Add(id);
            }

            if (db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptLine, false))
            {
                var purMats = await db.Queryable<WmsPurReceiptLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.LotNo == normLot)
                    .Select(l => l.MaterialId)
                    .ToListAsync(ct);
                foreach (var id in purMats) ids.Add(id);
            }

            if (db.DbMaintenance.IsAnyTable(SalesTables.DeliveryLine, false))
            {
                var salMats = await db.Queryable<WmsSalDeliveryLine>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && l.LotNo == normLot)
                    .Select(l => l.MaterialId)
                    .ToListAsync(ct);
                foreach (var id in salMats) ids.Add(id);
            }
        }

        return ids.ToList();
    }

    private static List<TraceDimension> CollectAffectedDimensions(
        IReadOnlyList<GenealogyBatchNodeDto> nodes,
        long? seedMatId,
        string? seedLotNo,
        string? seedBarcodeCode)
    {
        var list = nodes.Select(n => new TraceDimension(
            n.MaterialId,
            InventoryLotHelper.NormalizeLotNo(n.LotNo),
            string.IsNullOrWhiteSpace(n.BarcodeCode) ? null : n.BarcodeCode)).ToList();

        if (seedMatId.HasValue || !string.IsNullOrWhiteSpace(seedLotNo) || !string.IsNullOrWhiteSpace(seedBarcodeCode))
        {
            list.Add(new TraceDimension(
                seedMatId ?? 0L,
                InventoryLotHelper.NormalizeLotNo(seedLotNo),
                string.IsNullOrWhiteSpace(seedBarcodeCode) ? null : seedBarcodeCode));
        }

        return list.Distinct().ToList();
    }

    private async Task<List<GenealogyInStockItemDto>> QueryAffectedInStockAsync(
        long tenantId,
        IReadOnlyList<TraceDimension> dimensions,
        CancellationToken ct)
    {
        if (dimensions.Count == 0 || !db.DbMaintenance.IsAnyTable("inv_balance", false))
        {
            return [];
        }

        var matIds = dimensions.Where(d => d.MaterialId > 0).Select(d => d.MaterialId).Distinct().ToList();
        var lots = dimensions.Select(d => d.LotNo).Distinct().ToList();

        var q = db.Queryable<InvBalance>()
            .Where(b => b.TenantId == tenantId && !b.IsDeleted && b.OnHand > 0m);

        if (MesCompletionHelper.TryGetRestrictedWarehouses(dataScopeContext, out var allowedWhIds))
        {
            q = allowedWhIds.Count == 0
                ? q.Where(_ => false)
                : q.Where(b => allowedWhIds.Contains(b.WarehouseId));
        }

        if (matIds.Count > 0)
        {
            q = q.Where(b => matIds.Contains(b.MaterialId));
        }

        if (lots.Count > 0)
        {
            q = q.Where(b => lots.Contains(b.LotNo));
        }

        var balances = await q.ToListAsync(ct);
        var matched = balances.Where(b => dimensions.Any(d =>
            (d.MaterialId <= 0 || d.MaterialId == b.MaterialId)
            && string.Equals(d.LotNo, InventoryLotHelper.NormalizeLotNo(b.LotNo), StringComparison.Ordinal)))
            .ToList();

        if (matched.Count == 0)
        {
            return [];
        }

        var matMap = await LoadMaterialMapAsync(tenantId, matched.Select(b => b.MaterialId).Distinct().ToList(), ct);
        var whMap = await LoadWarehouseMapAsync(tenantId, matched.Select(b => b.WarehouseId).Distinct().ToList(), ct);
        var locMap = await LoadLocationMapAsync(tenantId, matched.Select(b => b.LocationId).Distinct().ToList(), ct);

        return matched
            .OrderBy(b => b.WarehouseId)
            .ThenBy(b => b.MaterialId)
            .ThenBy(b => b.LotNo, StringComparer.Ordinal)
            .Select(b =>
            {
                matMap.TryGetValue(b.MaterialId, out var mat);
                whMap.TryGetValue(b.WarehouseId, out var wh);
                locMap.TryGetValue(b.LocationId, out var loc);

                return new GenealogyInStockItemDto
                {
                    BalanceId = b.Id,
                    WarehouseId = b.WarehouseId,
                    WarehouseCode = wh?.Code ?? string.Empty,
                    WarehouseName = wh?.Name ?? string.Empty,
                    LocationId = b.LocationId,
                    LocationCode = loc?.Code ?? string.Empty,
                    LocationName = loc?.Name ?? string.Empty,
                    MaterialId = b.MaterialId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    LotNo = b.LotNo,
                    OnHand = b.OnHand,
                    Locked = b.Locked,
                    Reserved = b.Reserved,
                    Available = b.Available
                };
            })
            .ToList();
    }

    private async Task<List<GenealogyWipWorkOrderDto>> QueryAffectedWipWorkOrdersAsync(
        long tenantId,
        IReadOnlyList<TraceDimension> dimensions,
        IReadOnlyList<long> genealogyWoIds,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("mes_work_order", false))
        {
            return [];
        }

        var woIds = new HashSet<long>(genealogyWoIds);
        var matIds = dimensions.Where(d => d.MaterialId > 0).Select(d => d.MaterialId).Distinct().ToList();
        var lots = dimensions.Select(d => d.LotNo).Distinct().ToList();

        if (lots.Count > 0 && db.DbMaintenance.IsAnyTable("mes_prod_issue", false) && db.DbMaintenance.IsAnyTable("mes_prod_issue_line", false))
        {
            var issueLineQuery = db.Queryable<MesProdIssueLine>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted && lots.Contains(l.LotNo));
            if (matIds.Count > 0)
            {
                issueLineQuery = issueLineQuery.Where(l => matIds.Contains(l.MaterialId));
            }
            var issueLines = await issueLineQuery.ToListAsync(ct);
            if (issueLines.Count > 0)
            {
                var issIds = issueLines.Select(l => l.IssueId).Distinct().ToList();
                var auditedIssues = await db.Queryable<MesProdIssue>()
                    .Where(i => i.TenantId == tenantId
                                && !i.IsDeleted
                                && issIds.Contains(i.Id)
                                && i.DocStatus == MesMaterialDocStatuses.Audited)
                    .ToListAsync(ct);
                foreach (var iss in auditedIssues)
                {
                    woIds.Add(iss.WorkOrderId);
                }
            }
        }

        if (lots.Count > 0 && db.DbMaintenance.IsAnyTable("mes_backflush_log", false))
        {
            var bfQuery = db.Queryable<MesBackflushLog>()
                .Where(b => b.TenantId == tenantId
                            && !b.IsDeleted
                            && !b.IsReversed
                            && b.ReversalOfId == null
                            && b.DeductedQty > 0m
                            && lots.Contains(b.LotNo));
            if (matIds.Count > 0)
            {
                bfQuery = bfQuery.Where(b => matIds.Contains(b.MaterialId));
            }
            var bfWoIds = await bfQuery.Select(b => b.WorkOrderId).ToListAsync(ct);
            foreach (var id in bfWoIds) woIds.Add(id);
        }

        if (woIds.Count == 0)
        {
            return [];
        }

        var woIdList = woIds.ToList();
        var workOrders = await db.Queryable<MesWorkOrder>()
            .Where(w => w.TenantId == tenantId && !w.IsDeleted && woIdList.Contains(w.Id))
            .OrderByDescending(w => w.Id)
            .ToListAsync(ct);

        var wipByWo = new Dictionary<long, decimal>();
        if (db.DbMaintenance.IsAnyTable("mes_wip_balance", false))
        {
            var wipRows = await db.Queryable<MesWipBalance>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && woIdList.Contains(b.WorkOrderId))
                .ToListAsync(ct);

            foreach (var grp in wipRows.GroupBy(b => b.WorkOrderId))
            {
                wipByWo[grp.Key] = grp.Sum(x => x.WipQty);
            }
        }

        // 仅保留仍在制（状态为 Released/InProgress/Paused）或仍有在制余额 WipQty > 0 的工单
        var activeWos = workOrders
            .Where(w =>
                w.Status is MesWorkOrderStatuses.Released or MesWorkOrderStatuses.InProgress or MesWorkOrderStatuses.Paused
                || wipByWo.GetValueOrDefault(w.Id, 0m) > 0m)
            .ToList();

        if (activeWos.Count == 0)
        {
            return [];
        }

        var woMatMap = await LoadMaterialMapAsync(tenantId, activeWos.Select(w => w.MaterialId).Distinct().ToList(), ct);

        return activeWos.Select(w =>
        {
            woMatMap.TryGetValue(w.MaterialId, out var mat);
            return new GenealogyWipWorkOrderDto
            {
                WorkOrderId = w.Id,
                WoNo = w.WoNo,
                MaterialId = w.MaterialId,
                MaterialCode = mat?.Code ?? string.Empty,
                MaterialName = mat?.Name ?? string.Empty,
                Status = w.Status,
                PlanQty = w.PlanQty,
                CompletedQty = w.CompletedQty,
                WipQty = wipByWo.GetValueOrDefault(w.Id, 0m)
            };
        }).ToList();
    }

    private async Task<List<GenealogyShippedDeliveryDto>> QueryAffectedSalesDeliveriesAsync(
        long tenantId,
        IReadOnlyList<TraceDimension> dimensions,
        CancellationToken ct)
    {
        if (dimensions.Count == 0
            || !db.DbMaintenance.IsAnyTable(SalesTables.DeliveryHeader, false)
            || !db.DbMaintenance.IsAnyTable(SalesTables.DeliveryLine, false))
        {
            return [];
        }

        var matIds = dimensions.Where(d => d.MaterialId > 0).Select(d => d.MaterialId).Distinct().ToList();
        var lots = dimensions.Select(d => d.LotNo).Where(l => !string.IsNullOrEmpty(l)).Distinct().ToList();
        var barcodeCodes = dimensions.Where(d => !string.IsNullOrWhiteSpace(d.BarcodeCode))
            .Select(d => d.BarcodeCode!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var candidateLineIds = new HashSet<long>();
        var lineBarcodes = new Dictionary<long, List<(string BarcodeCode, decimal Qty, string LotNo)>>();

        // 1. 直接按明细行匹配 (MaterialId, LotNo)
        var lineQuery = db.Queryable<WmsSalDeliveryLine>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted);
        if (matIds.Count > 0)
        {
            lineQuery = lineQuery.Where(l => matIds.Contains(l.MaterialId));
        }

        var candidateLines = await lineQuery.ToListAsync(ct);
        foreach (var line in candidateLines)
        {
            var normLot = InventoryLotHelper.NormalizeLotNo(line.LotNo);
            if (dimensions.Any(d =>
                (d.MaterialId <= 0 || d.MaterialId == line.MaterialId)
                && string.Equals(d.LotNo, normLot, StringComparison.Ordinal)))
            {
                candidateLineIds.Add(line.Id);
            }
        }

        // 2. 按销售发货条码表匹配 (BarcodeCode 或 MaterialId+LotNo)
        if (db.DbMaintenance.IsAnyTable(SalesTables.DeliveryBarcode, false))
        {
            var bcRows = await db.Queryable<WmsSalDeliveryBarcode>()
                .Where(b => b.TenantId == tenantId && !b.IsDeleted && !b.IsReversed)
                .WhereIF(matIds.Count > 0 && barcodeCodes.Count == 0, b => b.MaterialId != null && matIds.Contains(b.MaterialId.Value))
                .ToListAsync(ct);

            foreach (var b in bcRows)
            {
                var normLot = InventoryLotHelper.NormalizeLotNo(b.LotNo);
                var matched = dimensions.Any(d =>
                    (!string.IsNullOrWhiteSpace(d.BarcodeCode) && string.Equals(d.BarcodeCode, b.BarcodeCode, StringComparison.OrdinalIgnoreCase))
                    || ((d.MaterialId <= 0 || d.MaterialId == b.MaterialId) && lots.Contains(normLot)));

                if (matched && b.LineId is > 0)
                {
                    candidateLineIds.Add(b.LineId.Value);
                    if (!lineBarcodes.TryGetValue(b.LineId.Value, out var list))
                    {
                        list = [];
                        lineBarcodes[b.LineId.Value] = list;
                    }
                    list.Add((b.BarcodeCode, b.Qty, normLot));
                }
            }
        }

        // 3. 补充从 InvLedger (SalesOutbound) 关联条码追溯
        if (barcodeCodes.Count > 0
            && db.DbMaintenance.IsAnyTable("inv_ledger", false)
            && db.DbMaintenance.IsAnyTable("inv_ledger_barcode", false))
        {
            var ledgerIds = await db.Queryable<InvLedgerBarcode>()
                .Where(lb => lb.TenantId == tenantId && !lb.IsDeleted && barcodeCodes.Contains(lb.BarcodeCode))
                .Select(lb => lb.LedgerId)
                .ToListAsync(ct);

            if (ledgerIds.Count > 0)
            {
                var salesLedgers = await db.Queryable<InvLedger>()
                    .Where(l => l.TenantId == tenantId
                                && !l.IsDeleted
                                && ledgerIds.Contains(l.Id)
                                && l.ChangeType == InventoryChangeTypes.SalesOutbound
                                && l.SourcePage == SalesDocTypes.Delivery
                                && l.ReversalOfId == null)
                    .ToListAsync(ct);

                foreach (var sl in salesLedgers)
                {
                    if (sl.SourceLineId is > 0)
                    {
                        candidateLineIds.Add(sl.SourceLineId.Value);
                    }
                }
            }
        }

        if (candidateLineIds.Count == 0)
        {
            return [];
        }

        var lineIdList = candidateLineIds.ToList();
        var lines = await db.Queryable<WmsSalDeliveryLine>()
            .Where(l => l.TenantId == tenantId && !l.IsDeleted && lineIdList.Contains(l.Id))
            .ToListAsync(ct);

        var headerIds = lines.Select(l => l.HeaderId).Distinct().ToList();
        if (headerIds.Count == 0)
        {
            return [];
        }

        var headers = await db.Queryable<WmsSalDeliveryHeader>()
            .Where(h => h.TenantId == tenantId
                        && !h.IsDeleted
                        && headerIds.Contains(h.Id)
                        && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
            .OrderByDescending(h => h.Id)
            .ToListAsync(ct);

        if (headers.Count == 0)
        {
            return [];
        }

        var headerMap = headers.ToDictionary(h => h.Id);
        var partnerIds = headers.Where(h => h.PartnerId is > 0).Select(h => h.PartnerId!.Value).Distinct().ToList();
        var partnerMap = await LoadPartnerMapAsync(tenantId, partnerIds, ct);
        var matMap = await LoadMaterialMapAsync(tenantId, lines.Select(l => l.MaterialId).Distinct().ToList(), ct);
        var whIds = lines.Where(l => l.WarehouseId is > 0).Select(l => l.WarehouseId!.Value)
            .Concat(headers.Where(h => h.WarehouseId is > 0).Select(h => h.WarehouseId!.Value))
            .Distinct()
            .ToList();
        var whMap = await LoadWarehouseMapAsync(tenantId, whIds, ct);

        var result = new List<GenealogyShippedDeliveryDto>();
        foreach (var line in lines)
        {
            if (!headerMap.TryGetValue(line.HeaderId, out var hdr))
            {
                continue;
            }

            MdPartner? partner = hdr.PartnerId is > 0 && partnerMap.TryGetValue(hdr.PartnerId.Value, out var p) ? p : null;
            matMap.TryGetValue(line.MaterialId, out var mat);
            var whId = line.WarehouseId ?? hdr.WarehouseId;
            MdWarehouse? wh = whId is > 0 && whMap.TryGetValue(whId.Value, out var w) ? w : null;

            if (lineBarcodes.TryGetValue(line.Id, out var bcs) && bcs.Count > 0)
            {
                foreach (var (bcCode, bcQty, bcLot) in bcs)
                {
                    result.Add(new GenealogyShippedDeliveryDto
                    {
                        DeliveryId = hdr.Id,
                        DeliveryNo = hdr.DocNo,
                        DeliveryDate = hdr.DeliveryDate ?? hdr.AuditedAt,
                        PartnerId = hdr.PartnerId,
                        PartnerCode = partner?.Code,
                        PartnerName = partner?.Name,
                        MaterialId = line.MaterialId,
                        MaterialCode = mat?.Code ?? string.Empty,
                        MaterialName = mat?.Name ?? string.Empty,
                        LotNo = string.IsNullOrEmpty(bcLot) ? InventoryLotHelper.NormalizeLotNo(line.LotNo) : bcLot,
                        BarcodeCode = bcCode,
                        Qty = bcQty,
                        WarehouseId = whId,
                        WarehouseName = wh?.Name
                    });
                }
            }
            else
            {
                result.Add(new GenealogyShippedDeliveryDto
                {
                    DeliveryId = hdr.Id,
                    DeliveryNo = hdr.DocNo,
                    DeliveryDate = hdr.DeliveryDate ?? hdr.AuditedAt,
                    PartnerId = hdr.PartnerId,
                    PartnerCode = partner?.Code,
                    PartnerName = partner?.Name,
                    MaterialId = line.MaterialId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    LotNo = InventoryLotHelper.NormalizeLotNo(line.LotNo),
                    BarcodeCode = null,
                    Qty = line.Qty,
                    WarehouseId = whId,
                    WarehouseName = wh?.Name
                });
            }
        }

        return result
            .OrderByDescending(x => x.DeliveryId)
            .ThenBy(x => x.MaterialCode, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<GenealogyPurchaseSourceDto>> QueryPurchaseSourcesAsync(
        long tenantId,
        IReadOnlyList<TraceDimension> dimensions,
        CancellationToken ct)
    {
        if (dimensions.Count == 0)
        {
            return [];
        }

        var matIds = dimensions.Where(d => d.MaterialId > 0).Select(d => d.MaterialId).Distinct().ToList();
        var sources = new List<GenealogyPurchaseSourceDto>();

        // 1. 采购入库单 wms_pur_receipt + wms_pur_receipt_line
        if (db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptHeader, false)
            && db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptLine, false))
        {
            var lines = await db.Queryable<WmsPurReceiptLine>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted)
                .WhereIF(matIds.Count > 0, l => matIds.Contains(l.MaterialId))
                .ToListAsync(ct);

            var matchedLines = lines.Where(l => dimensions.Any(d =>
                (d.MaterialId <= 0 || d.MaterialId == l.MaterialId)
                && string.Equals(d.LotNo, InventoryLotHelper.NormalizeLotNo(l.LotNo), StringComparison.Ordinal)))
                .ToList();

            if (matchedLines.Count > 0)
            {
                var hdrIds = matchedLines.Select(l => l.HeaderId).Distinct().ToList();
                var hdrMap = (await db.Queryable<WmsPurReceiptHeader>()
                        .Where(h => h.TenantId == tenantId
                                    && !h.IsDeleted
                                    && hdrIds.Contains(h.Id)
                                    && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

                foreach (var l in matchedLines)
                {
                    if (!hdrMap.TryGetValue(l.HeaderId, out var hdr)) continue;
                    sources.Add(new GenealogyPurchaseSourceDto
                    {
                        SourceDocType = PurchaseDocTypes.Receipt,
                        HeaderId = hdr.Id,
                        DocNo = hdr.DocNo,
                        ReceiptDate = hdr.ReceiptDate ?? hdr.AuditedAt,
                        SupplierId = hdr.PartnerId,
                        MaterialId = l.MaterialId,
                        LotNo = InventoryLotHelper.NormalizeLotNo(l.LotNo),
                        Qty = l.Qty
                    });
                }
            }
        }

        // 2. 暂收入库单 wms_pur_temp_receipt + wms_pur_temp_receipt_line
        if (db.DbMaintenance.IsAnyTable(PurchaseTables.TempReceiptHeader, false)
            && db.DbMaintenance.IsAnyTable(PurchaseTables.TempReceiptLine, false))
        {
            var lines = await db.Queryable<WmsPurTempReceiptLine>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted)
                .WhereIF(matIds.Count > 0, l => matIds.Contains(l.MaterialId))
                .ToListAsync(ct);

            var matchedLines = lines.Where(l => dimensions.Any(d =>
                (d.MaterialId <= 0 || d.MaterialId == l.MaterialId)
                && string.Equals(d.LotNo, InventoryLotHelper.NormalizeLotNo(l.LotNo), StringComparison.Ordinal)))
                .ToList();

            if (matchedLines.Count > 0)
            {
                var hdrIds = matchedLines.Select(l => l.HeaderId).Distinct().ToList();
                var hdrMap = (await db.Queryable<WmsPurTempReceiptHeader>()
                        .Where(h => h.TenantId == tenantId
                                    && !h.IsDeleted
                                    && hdrIds.Contains(h.Id)
                                    && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

                foreach (var l in matchedLines)
                {
                    if (!hdrMap.TryGetValue(l.HeaderId, out var hdr)) continue;
                    sources.Add(new GenealogyPurchaseSourceDto
                    {
                        SourceDocType = PurchaseDocTypes.TempReceipt,
                        HeaderId = hdr.Id,
                        DocNo = hdr.DocNo,
                        ReceiptDate = hdr.ReceiptDate ?? hdr.AuditedAt,
                        SupplierId = hdr.PartnerId,
                        MaterialId = l.MaterialId,
                        LotNo = InventoryLotHelper.NormalizeLotNo(l.LotNo),
                        Qty = l.Qty
                    });
                }
            }
        }

        // 3. 采购暂收单 wms_pur_receive + wms_pur_receive_line
        if (db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveHeader, false)
            && db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveLine, false))
        {
            var lines = await db.Queryable<WmsPurReceiveLine>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted)
                .WhereIF(matIds.Count > 0, l => matIds.Contains(l.MaterialId))
                .ToListAsync(ct);

            var matchedLines = lines.Where(l => dimensions.Any(d =>
                (d.MaterialId <= 0 || d.MaterialId == l.MaterialId)
                && string.Equals(d.LotNo, InventoryLotHelper.NormalizeLotNo(l.LotNo), StringComparison.Ordinal)))
                .ToList();

            if (matchedLines.Count > 0)
            {
                var hdrIds = matchedLines.Select(l => l.HeaderId).Distinct().ToList();
                var hdrMap = (await db.Queryable<WmsPurReceiveHeader>()
                        .Where(h => h.TenantId == tenantId
                                    && !h.IsDeleted
                                    && hdrIds.Contains(h.Id)
                                    && (h.DocStatus == DocStatuses.Audited || h.DocStatus == DocStatuses.Closed))
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

                foreach (var l in matchedLines)
                {
                    if (!hdrMap.TryGetValue(l.HeaderId, out var hdr)) continue;
                    sources.Add(new GenealogyPurchaseSourceDto
                    {
                        SourceDocType = PurchaseDocTypes.Receive,
                        HeaderId = hdr.Id,
                        DocNo = hdr.DocNo,
                        ReceiptDate = hdr.ReceiveDate ?? hdr.AuditedAt,
                        SupplierId = hdr.PartnerId,
                        MaterialId = l.MaterialId,
                        LotNo = InventoryLotHelper.NormalizeLotNo(l.LotNo),
                        Qty = l.Qty
                    });
                }
            }
        }

        if (sources.Count == 0)
        {
            return [];
        }

        var partnerIds = sources.Where(s => s.SupplierId is > 0).Select(s => s.SupplierId!.Value).Distinct().ToList();
        var partnerMap = await LoadPartnerMapAsync(tenantId, partnerIds, ct);
        var matMap = await LoadMaterialMapAsync(tenantId, sources.Select(s => s.MaterialId).Distinct().ToList(), ct);

        return sources
            .Select(s =>
            {
                MdPartner? partner = s.SupplierId is > 0 && partnerMap.TryGetValue(s.SupplierId.Value, out var p) ? p : null;
                matMap.TryGetValue(s.MaterialId, out var mat);
                return new GenealogyPurchaseSourceDto
                {
                    SourceDocType = s.SourceDocType,
                    HeaderId = s.HeaderId,
                    DocNo = s.DocNo,
                    ReceiptDate = s.ReceiptDate,
                    SupplierId = s.SupplierId,
                    SupplierCode = partner?.Code,
                    SupplierName = partner?.Name,
                    MaterialId = s.MaterialId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    LotNo = s.LotNo,
                    BarcodeCode = s.BarcodeCode,
                    Qty = s.Qty
                };
            })
            .OrderByDescending(s => s.HeaderId)
            .ToList();
    }

    // ==================== DTO 映射与基础数据加载 ====================

    private async Task<List<GenealogyBatchNodeDto>> BuildBatchNodeDtosAsync(
        long tenantId,
        IReadOnlyDictionary<(long MaterialId, string LotNo, string BarcodeCode), int> nodeDepths,
        CancellationToken ct)
    {
        if (nodeDepths.Count == 0)
        {
            return [];
        }

        var matMap = await LoadMaterialMapAsync(tenantId, nodeDepths.Keys.Select(k => k.MaterialId).Distinct().ToList(), ct);
        return nodeDepths
            .OrderBy(kv => kv.Value)
            .ThenBy(kv => kv.Key.MaterialId)
            .ThenBy(kv => kv.Key.LotNo, StringComparer.Ordinal)
            .Select(kv =>
            {
                matMap.TryGetValue(kv.Key.MaterialId, out var mat);
                return new GenealogyBatchNodeDto
                {
                    MaterialId = kv.Key.MaterialId,
                    MaterialCode = mat?.Code ?? string.Empty,
                    MaterialName = mat?.Name ?? string.Empty,
                    LotNo = kv.Key.LotNo,
                    BarcodeCode = string.IsNullOrEmpty(kv.Key.BarcodeCode) ? null : kv.Key.BarcodeCode,
                    Depth = kv.Value
                };
            })
            .ToList();
    }

    private async Task<List<GenealogyLinkDto>> MapLinkDtosAsync(
        long tenantId,
        IReadOnlyList<(MesGenealogy Link, int Depth)> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var matIds = rows.SelectMany(r => new[] { r.Link.ParentMaterialId, r.Link.ChildMaterialId }).Distinct().ToList();
        var receiptIds = rows.Select(r => r.Link.CompletionReceiptId).Where(id => id > 0).Distinct().ToList();

        var matMap = await LoadMaterialMapAsync(tenantId, matIds, ct);
        var receiptMap = receiptIds.Count > 0
            ? (await db.Queryable<MesCompletionReceipt>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && receiptIds.Contains(r.Id))
                .ToListAsync(ct))
                .ToDictionary(r => r.Id)
            : new Dictionary<long, MesCompletionReceipt>();

        return rows.Select(item =>
        {
            var g = item.Link;
            matMap.TryGetValue(g.ParentMaterialId, out var pMat);
            matMap.TryGetValue(g.ChildMaterialId, out var cMat);
            receiptMap.TryGetValue(g.CompletionReceiptId, out var rec);

            return new GenealogyLinkDto
            {
                Id = g.Id,
                Depth = item.Depth,
                CompletionReceiptId = g.CompletionReceiptId,
                ReceiptNo = rec?.ReceiptNo,
                WorkOrderId = g.WorkOrderId,
                WoNo = g.WoNo,
                ParentMaterialId = g.ParentMaterialId,
                ParentMaterialCode = pMat?.Code ?? string.Empty,
                ParentMaterialName = pMat?.Name ?? string.Empty,
                ParentLotNo = g.ParentLotNo,
                ParentBarcodeCode = g.ParentBarcodeCode,
                ParentQty = g.ParentQty,
                ChildMaterialId = g.ChildMaterialId,
                ChildMaterialCode = cMat?.Code ?? string.Empty,
                ChildMaterialName = cMat?.Name ?? string.Empty,
                ChildLotNo = g.ChildLotNo,
                ChildBarcodeCode = g.ChildBarcodeCode,
                ChildQty = g.ChildQty,
                ConsumptionType = g.ConsumptionType,
                ConsumptionDocNo = g.ConsumptionDocNo,
                IsReversed = g.IsReversed,
                LinkedAt = g.LinkedAt
            };
        }).ToList();
    }

    private async Task<Dictionary<long, MdMaterial>> LoadMaterialMapAsync(
        long tenantId,
        IReadOnlyList<long> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0) return new();
        return (await db.Queryable<MdMaterial>()
                .Where(m => m.TenantId == tenantId && !m.IsDeleted && ids.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);
    }

    private async Task<Dictionary<long, MdWarehouse>> LoadWarehouseMapAsync(
        long tenantId,
        IReadOnlyList<long> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0) return new();
        return (await db.Queryable<MdWarehouse>()
                .Where(w => w.TenantId == tenantId && !w.IsDeleted && ids.Contains(w.Id))
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);
    }

    private async Task<Dictionary<long, MdLocation>> LoadLocationMapAsync(
        long tenantId,
        IReadOnlyList<long> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0) return new();
        return (await db.Queryable<MdLocation>()
                .Where(l => l.TenantId == tenantId && !l.IsDeleted && ids.Contains(l.Id))
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);
    }

    private async Task<Dictionary<long, MdPartner>> LoadPartnerMapAsync(
        long tenantId,
        IReadOnlyList<long> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0) return new();
        return (await db.Queryable<MdPartner>()
                .Where(p => p.TenantId == tenantId && !p.IsDeleted && ids.Contains(p.Id))
                .ToListAsync(ct))
            .ToDictionary(p => p.Id);
    }
}
