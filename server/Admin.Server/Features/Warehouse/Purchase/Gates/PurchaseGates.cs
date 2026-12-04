using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Gates;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Services;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Purchase.Gates;

internal static class PurchaseGateHelper
{
    public static decimal? ReadDecimal(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !TryGetValueIgnoreCase(dict, key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            decimal d => d,
            int i => i,
            long l => l,
            double dbl => Convert.ToDecimal(dbl, CultureInfo.InvariantCulture),
            float flt => Convert.ToDecimal(flt, CultureInfo.InvariantCulture),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDecimal(out var jd) => jd,
            JsonElement { ValueKind: JsonValueKind.String } je when decimal.TryParse(je.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd) => pd,
            string s when decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd) => pd,
            _ => null
        };
    }

    public static int? ReadInt(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !TryGetValueIgnoreCase(dict, key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            int i => i,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            decimal d when d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue => (int)d,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji) => ji,
            JsonElement { ValueKind: JsonValueKind.String } je when int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi) => pi,
            string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi) => pi,
            _ => null
        };
    }

    public static long? ReadLong(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !TryGetValueIgnoreCase(dict, key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            long l => l,
            int i => i,
            decimal d when d == Math.Truncate(d) => Convert.ToInt64(d),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var jl) => jl,
            JsonElement { ValueKind: JsonValueKind.String } je when long.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl) => pl,
            string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl) => pl,
            _ => null
        };
    }

    public static string? ReadString(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !TryGetValueIgnoreCase(dict, key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => string.IsNullOrWhiteSpace(je.GetString()) ? null : je.GetString()!.Trim(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement je => je.ToString(),
            _ => Convert.ToString(val, CultureInfo.InvariantCulture)
        };
    }

    public static bool TryGetValueIgnoreCase(
        IReadOnlyDictionary<string, object?> dict,
        string key,
        out object? value)
    {
        if (dict.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    public static string FormatQty(decimal value)
        => value.ToString("0.######", CultureInfo.InvariantCulture);

    public static async Task<string> FormatMaterialPrefixAsync(
        ISqlSugarClient db,
        long materialId,
        CancellationToken ct)
    {
        if (materialId <= 0)
        {
            return string.Empty;
        }

        string label;
        try
        {
            if (db.DbMaintenance.IsAnyTable("md_material", false))
            {
                var mat = await db.Queryable<MdMaterial>()
                    .Where(m => m.Id == materialId)
                    .Select(m => new { m.Code, m.Name })
                    .FirstAsync(ct);
                label = mat is not null
                    ? (string.IsNullOrWhiteSpace(mat.Name) ? mat.Code : $"{mat.Code} {mat.Name}".Trim())
                    : $"#{materialId}";
            }
            else
            {
                label = $"#{materialId}";
            }
        }
        catch
        {
            label = $"#{materialId}";
        }

        return $"物料「{label}」";
    }

    public static async Task<ParamResolveContext> BuildParamContextAsync(
        ISqlSugarClient db,
        long materialId,
        long? partnerId,
        long? warehouseId,
        CancellationToken ct)
    {
        MdMaterial? material = null;
        string? treePath = null;
        long? categoryId = null;

        if (materialId > 0)
        {
            material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == materialId)
                .FirstAsync(ct);

            if (material?.CategoryId is > 0)
            {
                categoryId = material.CategoryId.Value;
                var category = await db.Queryable<MdMaterialCategory>()
                    .Where(c => c.Id == categoryId.Value)
                    .Select(c => new { c.Id, c.TreePath })
                    .FirstAsync(ct);
                treePath = category?.TreePath;
            }
        }

        return new ParamResolveContext(
            MaterialId: materialId > 0 ? materialId : null,
            PartnerId: partnerId is > 0 ? partnerId : null,
            CategoryAncestorIds: categoryId is > 0 && string.IsNullOrWhiteSpace(treePath)
                ? [categoryId.Value]
                : null,
            WarehouseId: warehouseId is > 0 ? warehouseId : null,
            CategoryTreePath: treePath);
    }

    public static async Task<decimal> ReadDecimalParamAsync(
        IParamResolver paramResolver,
        IParamSnapshot? snapshot,
        string key,
        ParamResolveContext ctx,
        decimal fallback,
        CancellationToken ct)
    {
        try
        {
            var raw = snapshot is not null
                ? snapshot.GetRaw(key, ctx)
                : await paramResolver.GetRawAsync(key, ctx, ct);

            return decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val)
                ? val
                : fallback;
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return fallback;
        }
    }

    public static async Task<int> ReadIntParamAsync(
        IParamResolver paramResolver,
        IParamSnapshot? snapshot,
        string key,
        ParamResolveContext ctx,
        int fallback,
        CancellationToken ct)
    {
        try
        {
            var raw = snapshot is not null
                ? snapshot.GetRaw(key, ctx)
                : await paramResolver.GetRawAsync(key, ctx, ct);

            return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
                ? val
                : fallback;
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return fallback;
        }
    }

    /// <summary>
    /// 计算采购订单行当前实时净已入库数量（扣除来自入库单/暂收入库单及让步入库的退货量，不误扣未入库的 IQC 不合格退货）。
    /// </summary>
    public static async Task<decimal> ComputeOrderLineEffectiveExecutedAsync(
        ISqlSugarClient db,
        long tenantId,
        WmsPurOrderLine orderLine,
        CancellationToken ct)
    {
        var (effectiveExecuted, _) = await ComputeOrderLineEffectiveStateAsync(
            db, tenantId, orderLine, string.Empty, 0L, ct);
        return effectiveExecuted;
    }

    /// <summary>
    /// 计算采购订单行当前实时剩余可收/可入数量（含超收比例，扣除净已执行、兄弟未关闭单据占用，并释放退货与 IQC 拒收量）。
    /// </summary>
    public static async Task<(decimal AllowedTotal, decimal Remaining)> ComputeOrderLineRemainingAsync(
        ISqlSugarClient db,
        IParamResolver paramResolver,
        IParamSnapshot? snapshot,
        long tenantId,
        WmsPurOrderLine orderLine,
        WmsPurOrderHeader orderHeader,
        string currentDocType,
        long currentDocId,
        CancellationToken ct)
    {
        var paramCtx = await BuildParamContextAsync(
            db,
            orderLine.MaterialId,
            orderHeader.PartnerId,
            orderLine.WarehouseId ?? orderHeader.WarehouseId,
            ct);

        var overPct = Math.Max(0m, await ReadDecimalParamAsync(
            paramResolver,
            snapshot,
            PurchaseParamKeys.OverReceiptPercent,
            paramCtx,
            0m,
            ct));

        var allowedTotal = Math.Round(orderLine.Qty * (1m + overPct / 100m), 6, MidpointRounding.AwayFromZero);

        var (_, occupiedTotal) = await ComputeOrderLineEffectiveStateAsync(
            db, tenantId, orderLine, currentDocType, currentDocId, ct);

        return (allowedTotal, Math.Max(0m, allowedTotal - occupiedTotal));
    }

    /// <summary>
    /// 计算送货单行当前实时剩余可收/可入数量（含超收比例，扣除退货与 IQC 不合格拒收释放量）。
    /// </summary>
    public static async Task<(decimal AllowedTotal, decimal Remaining)> ComputeDeliveryLineRemainingAsync(
        ISqlSugarClient db,
        IParamResolver paramResolver,
        IParamSnapshot? snapshot,
        long tenantId,
        WmsPurDeliveryLine deliveryLine,
        WmsPurDeliveryHeader deliveryHeader,
        string currentDocType,
        long currentDocId,
        CancellationToken ct)
    {
        var paramCtx = await BuildParamContextAsync(
            db,
            deliveryLine.MaterialId,
            deliveryHeader.PartnerId,
            deliveryLine.WarehouseId ?? deliveryHeader.WarehouseId,
            ct);

        var overPct = Math.Max(0m, await ReadDecimalParamAsync(
            paramResolver,
            snapshot,
            PurchaseParamKeys.OverReceiptPercent,
            paramCtx,
            0m,
            ct));

        var allowedTotal = Math.Round(deliveryLine.Qty * (1m + overPct / 100m), 6, MidpointRounding.AwayFromZero);

        var occupiedTotal = await ComputeDeliveryLineEffectiveOccupiedAsync(
            db, tenantId, deliveryLine, currentDocType, currentDocId, ct);

        return (allowedTotal, Math.Max(0m, allowedTotal - occupiedTotal));
    }

    /// <summary>
    /// 计算暂收行共享池（<c>pool</c>）实时剩余数量：
    /// <c>receiveLine.Qty - receiveLine.ExecutedQty - 尚未回写的兄弟暂收入库/检验入库单据占用</c>。
    /// </summary>
    public static async Task<decimal> ComputeReceiveLinePoolRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        WmsPurReceiveLine receiveLine,
        string currentDocType,
        long currentDocId,
        CancellationToken ct)
    {
        var pendingTempReceipt = await SumPendingReceivePoolAsync<WmsPurTempReceiptLine, WmsPurTempReceiptHeader>(
            db,
            tenantId,
            receiveLine.Id,
            excludeHeaderId: string.Equals(currentDocType, PurchaseDocTypes.TempReceipt, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L,
            ct);

        var pendingInspectReceipt = await SumPendingInspectReceiptForReceiveAsync(
            db,
            tenantId,
            receiveLine.Id,
            excludeHeaderId: string.Equals(currentDocType, PurchaseDocTypes.Receipt, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L,
            ct);

        return Math.Max(0m, receiveLine.Qty - receiveLine.ExecutedQty - pendingTempReceipt - pendingInspectReceipt);
    }

    /// <summary>
    /// 计算检验单行实时剩余可检验入库数量：<c>iqcLine.QualifiedQty - iqcLine.ExecutedQty - 未回写兄弟入库占用</c>。
    /// </summary>
    public static async Task<decimal> ComputeIqcLineRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        WmsPurIqcLine iqcLine,
        long excludeReceiptHeaderId,
        CancellationToken ct)
    {
        var pendingReceipts = await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
            .Where((l, h) => l.TenantId == tenantId
                          && !l.IsDeleted
                          && !h.IsDeleted
                          && h.DocStatus != DocStatuses.Closed
                          && (h.ReceiptPath == null || h.ReceiptPath != "concession")
                          && !l.ChainWrittenBack
                          && l.SourcePage == PurchaseDocTypes.Iqc
                          && l.SourceLineId == iqcLine.Id
                          && l.HeaderId != excludeReceiptHeaderId)
            .Select((l, h) => l.Qty)
            .ToListAsync(ct);

        var pending = pendingReceipts.Sum();
        return Math.Max(0m, iqcLine.QualifiedQty - iqcLine.ExecutedQty - pending);
    }

    /// <summary>
    /// 采购流转拉单/下推统一跨路径剩余数量计算入口（供 <c>TransitionExecutionService</c> 与 <c>TransitionSideEffectHandler</c> 共用）。
    /// </summary>
    public static Task<decimal?> ComputeTransitionPullRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        string sourcePage,
        string targetPage,
        long sourceLineId,
        CancellationToken ct,
        string? excludeTargetPage = null,
        long? excludeTargetId = null)
    {
        var sp = sourcePage.Trim().ToLowerInvariant();
        var tp = targetPage.Trim().ToLowerInvariant();

        return sp switch
        {
            PurchaseDocTypes.Iqc when tp == PurchaseDocTypes.Receipt
                => ComputeIqcLinePullRemainingAsync(db, tenantId, sourceLineId, ct, excludeTargetPage, excludeTargetId),
            PurchaseDocTypes.Order when tp is PurchaseDocTypes.Delivery or PurchaseDocTypes.Receive or PurchaseDocTypes.Receipt
                => ComputeOrderLinePullRemainingAsync(db, tenantId, sourceLineId, ct, excludeTargetPage, excludeTargetId),
            PurchaseDocTypes.Delivery when tp is PurchaseDocTypes.Receive or PurchaseDocTypes.Receipt
                => ComputeDeliveryLinePullRemainingAsync(db, tenantId, sourceLineId, ct, excludeTargetPage, excludeTargetId),
            PurchaseDocTypes.Receive when tp is PurchaseDocTypes.TempReceipt or PurchaseDocTypes.Receipt
                => ComputeReceiveLinePullRemainingAsync(db, tenantId, sourceLineId, ct, excludeTargetPage, excludeTargetId),
            _ => Task.FromResult<decimal?>(null)
        };
    }

    /// <summary>
    /// 拉单候选专用的采购订单行跨路径剩余数量计算（扣除跨路径送货/暂收/入库净占用并释放退货及 IQC 拒收量，不含超收上浮，已收满返回 0）。
    /// </summary>
    public static async Task<decimal?> ComputeOrderLinePullRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        long orderLineId,
        CancellationToken ct,
        string? excludeTargetPage = null,
        long? excludeTargetId = null)
    {
        if (!db.DbMaintenance.IsAnyTable(PurchaseTables.OrderLine, false))
        {
            return null;
        }

        var orderLine = await db.Queryable<WmsPurOrderLine>()
            .Where(l => l.Id == orderLineId && l.TenantId == tenantId && !l.IsDeleted)
            .FirstAsync(ct);
        if (orderLine is null)
        {
            return null;
        }

        var (_, occupiedTotal) = await ComputeOrderLineEffectiveStateAsync(
            db, tenantId, orderLine, excludeTargetPage ?? string.Empty, excludeTargetId ?? 0L, ct);
        return Math.Max(0m, orderLine.Qty - occupiedTotal);
    }

    /// <summary>
    /// 拉单候选专用的采购送货单行跨路径剩余数量计算（扣除跨路径暂收/入库净占用并释放退货及 IQC 拒收量，不含超收上浮，已收满返回 0）。
    /// </summary>
    public static async Task<decimal?> ComputeDeliveryLinePullRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        long deliveryLineId,
        CancellationToken ct,
        string? excludeTargetPage = null,
        long? excludeTargetId = null)
    {
        if (!db.DbMaintenance.IsAnyTable(PurchaseTables.DeliveryLine, false))
        {
            return null;
        }

        var deliveryLine = await db.Queryable<WmsPurDeliveryLine>()
            .Where(l => l.Id == deliveryLineId && l.TenantId == tenantId && !l.IsDeleted)
            .FirstAsync(ct);
        if (deliveryLine is null)
        {
            return null;
        }

        var occupiedTotal = await ComputeDeliveryLineEffectiveOccupiedAsync(
            db, tenantId, deliveryLine, excludeTargetPage ?? string.Empty, excludeTargetId ?? 0L, ct);
        return Math.Max(0m, deliveryLine.Qty - occupiedTotal);
    }

    /// <summary>
    /// 拉单候选专用的采购暂收单行共享池实时剩余数量计算。
    /// </summary>
    public static async Task<decimal?> ComputeReceiveLinePullRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        long receiveLineId,
        CancellationToken ct,
        string? excludeTargetPage = null,
        long? excludeTargetId = null)
    {
        if (!db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveLine, false))
        {
            return null;
        }

        var receiveLine = await db.Queryable<WmsPurReceiveLine>()
            .Where(l => l.Id == receiveLineId && l.TenantId == tenantId && !l.IsDeleted)
            .FirstAsync(ct);
        if (receiveLine is null)
        {
            return null;
        }

        return await ComputeReceiveLinePoolRemainingAsync(
            db, tenantId, receiveLine, excludeTargetPage ?? string.Empty, excludeTargetId ?? 0L, ct);
    }

    /// <summary>
    /// 拉单候选与下推专用的来料检验单行剩余可入数量计算：严格以合格数量 <c>QualifiedQty</c> 为上限并叠加暂收共享池剩余约束。
    /// </summary>
    public static async Task<decimal?> ComputeIqcLinePullRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        long iqcLineId,
        CancellationToken ct,
        string? excludeTargetPage = null,
        long? excludeTargetId = null)
    {
        if (!db.DbMaintenance.IsAnyTable(PurchaseTables.IqcLine, false))
        {
            return null;
        }

        var iqcLine = await db.Queryable<WmsPurIqcLine>()
            .Where(l => l.Id == iqcLineId && l.TenantId == tenantId && !l.IsDeleted)
            .FirstAsync(ct);
        if (iqcLine is null)
        {
            return null;
        }

        var excludeRcpId = string.Equals(excludeTargetPage, PurchaseDocTypes.Receipt, StringComparison.OrdinalIgnoreCase)
            ? excludeTargetId ?? 0L
            : 0L;
        var remaining = await ComputeIqcLineRemainingAsync(db, tenantId, iqcLine, excludeReceiptHeaderId: excludeRcpId, ct);
        var receiveLineId = iqcLine.ReceiveLineId
            ?? (string.Equals(iqcLine.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                ? iqcLine.SourceLineId
                : null);

        if (receiveLineId is > 0 && db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveLine, false))
        {
            var receiveLine = await db.Queryable<WmsPurReceiveLine>()
                .Where(r => r.Id == receiveLineId.Value && r.TenantId == tenantId && !r.IsDeleted)
                .FirstAsync(ct);
            if (receiveLine is not null)
            {
                var poolRem = await ComputeReceiveLinePoolRemainingAsync(
                    db, tenantId, receiveLine, PurchaseDocTypes.Receipt, currentDocId: excludeRcpId, ct);
                remaining = Math.Min(remaining, poolRem);
            }
        }

        return Math.Max(0m, remaining);
    }

    public static async Task<decimal> ComputeIqcConcessionRemainingAsync(
        ISqlSugarClient db,
        long tenantId,
        WmsPurIqcLine iqcLine,
        long excludeReceiptHeaderId,
        CancellationToken ct)
    {
        var concessionReceipts = await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
            .Where((l, h) => l.TenantId == tenantId
                          && !l.IsDeleted
                          && !h.IsDeleted
                          && h.DocStatus != DocStatuses.Closed
                          && h.ReceiptPath == "concession"
                          && l.SourcePage == PurchaseDocTypes.Iqc
                          && l.SourceLineId == iqcLine.Id
                          && l.HeaderId != excludeReceiptHeaderId)
            .Select((l, h) => l.Qty)
            .ToListAsync(ct);

        var used = concessionReceipts.Sum();
        return Math.Max(0m, iqcLine.UnqualifiedQty - used);
    }

    private sealed record DownstreamOrderState(
        Dictionary<long, decimal> ReceiveNetOccupied,
        Dictionary<long, decimal> ReceiveReturnedFromReceipts,
        Dictionary<long, decimal> ReceiveIqcReleased,
        decimal UnreceiptedIqcReturned);

    private static async Task<(decimal EffectiveExecuted, decimal OccupiedTotal)> ComputeOrderLineEffectiveStateAsync(
        ISqlSugarClient db,
        long tenantId,
        WmsPurOrderLine orderLine,
        string currentDocType,
        long currentDocId,
        CancellationToken ct)
    {
        var excludeDlvHeaderId = string.Equals(currentDocType, PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L;
        var excludeRcvHeaderId = string.Equals(currentDocType, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L;
        var excludeRcpHeaderId = string.Equals(currentDocType, PurchaseDocTypes.Receipt, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L;

        var deliveryRows = db.DbMaintenance.IsAnyTable(PurchaseTables.DeliveryLine, false)
            ? await db.Queryable<WmsPurDeliveryLine, WmsPurDeliveryHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && l.SourcePage == PurchaseDocTypes.Order
                              && l.SourceLineId == orderLine.Id)
                .Select((l, h) => new { l.Id, l.HeaderId, h.DocStatus, l.Qty, l.ExecutedQty })
                .ToListAsync(ct)
            : [];

        var dlvLineIds = deliveryRows.Select(d => d.Id).Distinct().ToList();

        var receiveRows = db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveLine, false)
            ? await db.Queryable<WmsPurReceiveLine, WmsPurReceiveHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && ((l.SourcePage == PurchaseDocTypes.Order && l.SourceLineId == orderLine.Id)
                                  || (dlvLineIds.Count > 0
                                      && l.SourcePage == PurchaseDocTypes.Delivery
                                      && l.SourceLineId != null
                                      && dlvLineIds.Contains(l.SourceLineId.Value))))
                .Select((l, h) => new { l.Id, l.HeaderId, l.SourcePage, l.SourceLineId, h.DocStatus, l.Qty, l.ExecutedQty })
                .ToListAsync(ct)
            : [];

        var rcvInputs = receiveRows
            .Select(r => (r.Id, r.HeaderId, r.DocStatus, r.Qty, r.ExecutedQty))
            .ToList();

        var downstream = await ComputeDownstreamForReceivesAsync(
            db,
            tenantId,
            rcvInputs,
            excludeRcpHeaderId,
            ct);

        decimal dlvOccupied = 0m;
        foreach (var d in deliveryRows)
        {
            if (d.HeaderId == excludeDlvHeaderId)
            {
                continue;
            }

            var childReceives = receiveRows
                .Where(r => string.Equals(r.SourcePage, PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase)
                         && r.SourceLineId == d.Id)
                .ToList();

            var returnedUnderDlv = childReceives.Sum(r => downstream.ReceiveReturnedFromReceipts.GetValueOrDefault(r.Id))
                + await SumDirectReceiptReturnedAsync(db, tenantId, PurchaseDocTypes.Delivery, d.Id, ct);

            var iqcReleasedUnderDlv = childReceives.Sum(r => downstream.ReceiveIqcReleased.GetValueOrDefault(r.Id));
            var rawOcc = d.DocStatus == DocStatuses.Closed ? d.ExecutedQty : Math.Max(d.Qty, d.ExecutedQty);
            var netOcc = d.DocStatus == DocStatuses.Closed
                ? Math.Max(0m, rawOcc - returnedUnderDlv)
                : Math.Max(0m, rawOcc - returnedUnderDlv - iqcReleasedUnderDlv);

            dlvOccupied += netOcc;
        }

        var rcvOccupied = receiveRows
            .Where(r => string.Equals(r.SourcePage, PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase)
                     && r.SourceLineId == orderLine.Id
                     && r.HeaderId != excludeRcvHeaderId)
            .Sum(r => downstream.ReceiveNetOccupied.GetValueOrDefault(r.Id));

        var directReceiptRows = db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptLine, false)
            ? await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && l.SourcePage == PurchaseDocTypes.Order
                              && l.SourceLineId == orderLine.Id
                              && l.HeaderId != excludeRcpHeaderId)
                .Select((l, h) => new { h.DocStatus, l.Qty, l.ExecutedQty, l.ReturnedQty })
                .ToListAsync(ct)
            : [];

        var rcpOccupied = directReceiptRows.Sum(r =>
            Math.Max(0m, (r.DocStatus == DocStatuses.Closed ? r.ExecutedQty : Math.Max(r.Qty, r.ExecutedQty)) - r.ReturnedQty));

        var receiptedReturned = Math.Max(0m, orderLine.ReturnedQty - downstream.UnreceiptedIqcReturned);
        var effectiveExecuted = Math.Max(0m, orderLine.ExecutedQty - receiptedReturned);
        var occupiedTotal = Math.Max(effectiveExecuted, dlvOccupied + rcvOccupied + rcpOccupied);
        return (effectiveExecuted, occupiedTotal);
    }

    private static async Task<decimal> ComputeDeliveryLineEffectiveOccupiedAsync(
        ISqlSugarClient db,
        long tenantId,
        WmsPurDeliveryLine deliveryLine,
        string currentDocType,
        long currentDocId,
        CancellationToken ct)
    {
        var excludeRcvHeaderId = string.Equals(currentDocType, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L;
        var excludeRcpHeaderId = string.Equals(currentDocType, PurchaseDocTypes.Receipt, StringComparison.OrdinalIgnoreCase) ? currentDocId : 0L;

        var receiveRows = db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiveLine, false)
            ? await db.Queryable<WmsPurReceiveLine, WmsPurReceiveHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && l.SourcePage == PurchaseDocTypes.Delivery
                              && l.SourceLineId == deliveryLine.Id)
                .Select((l, h) => new { l.Id, l.HeaderId, h.DocStatus, l.Qty, l.ExecutedQty })
                .ToListAsync(ct)
            : [];

        var downstream = await ComputeDownstreamForReceivesAsync(
            db,
            tenantId,
            receiveRows.Select(r => (r.Id, r.HeaderId, r.DocStatus, r.Qty, r.ExecutedQty)).ToList(),
            excludeRcpHeaderId,
            ct);

        var childRcvOccupied = receiveRows
            .Where(r => r.HeaderId != excludeRcvHeaderId)
            .Sum(r => downstream.ReceiveNetOccupied.GetValueOrDefault(r.Id));

        var directReceiptRows = db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptLine, false)
            ? await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && l.SourcePage == PurchaseDocTypes.Delivery
                              && l.SourceLineId == deliveryLine.Id)
                .Select((l, h) => new { l.HeaderId, h.DocStatus, l.Qty, l.ExecutedQty, l.ReturnedQty })
                .ToListAsync(ct)
            : [];

        var childRcpOccupied = directReceiptRows
            .Where(r => r.HeaderId != excludeRcpHeaderId)
            .Sum(r => Math.Max(0m, (r.DocStatus == DocStatuses.Closed ? r.ExecutedQty : Math.Max(r.Qty, r.ExecutedQty)) - r.ReturnedQty));

        var totalReturnedOnDelivery = directReceiptRows.Sum(r => r.ReturnedQty)
            + receiveRows.Sum(r => downstream.ReceiveReturnedFromReceipts.GetValueOrDefault(r.Id));
        var effectiveExecuted = Math.Max(0m, deliveryLine.ExecutedQty - totalReturnedOnDelivery);

        return Math.Max(effectiveExecuted, childRcvOccupied + childRcpOccupied);
    }

    private static async Task<decimal> SumDirectReceiptReturnedAsync(
        ISqlSugarClient db,
        long tenantId,
        string sourcePage,
        long sourceLineId,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptLine, false))
        {
            return 0m;
        }

        var rows = await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
            .Where((l, h) => l.TenantId == tenantId
                          && !l.IsDeleted
                          && !h.IsDeleted
                          && l.SourcePage == sourcePage
                          && l.SourceLineId == sourceLineId)
            .Select((l, h) => l.ReturnedQty)
            .ToListAsync(ct);

        return rows.Sum();
    }

    private static async Task<DownstreamOrderState> ComputeDownstreamForReceivesAsync(
        ISqlSugarClient db,
        long tenantId,
        List<(long Id, long HeaderId, int DocStatus, decimal Qty, decimal ExecutedQty)> receiveRows,
        long excludeRcpHeaderId,
        CancellationToken ct)
    {
        var receiveNetOccupied = new Dictionary<long, decimal>(receiveRows.Count);
        var receiveReturnedFromReceipts = new Dictionary<long, decimal>(receiveRows.Count);
        var receiveIqcReleased = new Dictionary<long, decimal>(receiveRows.Count);
        var unreceiptedIqcReturned = 0m;

        var rcvLineIds = receiveRows.Select(r => r.Id).Distinct().ToList();
        if (rcvLineIds.Count == 0)
        {
            return new DownstreamOrderState(
                receiveNetOccupied,
                receiveReturnedFromReceipts,
                receiveIqcReleased,
                0m);
        }

        var iqcRows = db.DbMaintenance.IsAnyTable(PurchaseTables.IqcLine, false)
            ? await db.Queryable<WmsPurIqcLine, WmsPurIqcHeader>((q, h) => q.HeaderId == h.Id)
                .Where((q, h) => q.TenantId == tenantId
                              && !q.IsDeleted
                              && !h.IsDeleted
                              && ((q.ReceiveLineId != null && rcvLineIds.Contains(q.ReceiveLineId.Value))
                                  || (q.SourcePage == PurchaseDocTypes.Receive
                                      && q.SourceLineId != null
                                      && rcvLineIds.Contains(q.SourceLineId.Value))))
                .Select((q, h) => new
                {
                    q.Id,
                    q.ReceiveLineId,
                    q.SourcePage,
                    q.SourceLineId,
                    h.DocStatus,
                    q.UnqualifiedQty,
                    q.ReturnedQty
                })
                .ToListAsync(ct)
            : [];

        var iqcLineIds = iqcRows.Select(q => q.Id).Distinct().ToList();

        var tempReceiptRows = db.DbMaintenance.IsAnyTable(PurchaseTables.TempReceiptLine, false)
            ? await db.Queryable<WmsPurTempReceiptLine, WmsPurTempReceiptHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && ((l.ReceiveLineId != null && rcvLineIds.Contains(l.ReceiveLineId.Value))
                                  || (l.SourcePage == PurchaseDocTypes.Receive
                                      && l.SourceLineId != null
                                      && rcvLineIds.Contains(l.SourceLineId.Value))))
                .Select((l, h) => new
                {
                    l.Id,
                    l.ReceiveLineId,
                    l.SourcePage,
                    l.SourceLineId,
                    l.ReturnedQty
                })
                .ToListAsync(ct)
            : [];

        var receiptRows = db.DbMaintenance.IsAnyTable(PurchaseTables.ReceiptLine, false)
            ? await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == tenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && ((l.ReceiveLineId != null && rcvLineIds.Contains(l.ReceiveLineId.Value))
                                  || (l.SourcePage == PurchaseDocTypes.Receive
                                      && l.SourceLineId != null
                                      && rcvLineIds.Contains(l.SourceLineId.Value))
                                  || (iqcLineIds.Count > 0
                                      && ((l.IqcLineId != null && iqcLineIds.Contains(l.IqcLineId.Value))
                                          || (l.SourcePage == PurchaseDocTypes.Iqc
                                              && l.SourceLineId != null
                                              && iqcLineIds.Contains(l.SourceLineId.Value))))))
                .Select((l, h) => new
                {
                    l.Id,
                    l.HeaderId,
                    l.ReceiveLineId,
                    l.IqcLineId,
                    l.SourcePage,
                    l.SourceLineId,
                    l.Qty,
                    l.ExecutedQty,
                    l.ReturnedQty,
                    h.DocStatus,
                    h.ReceiptPath
                })
                .ToListAsync(ct)
            : [];

        var iqcToReceiveMap = new Dictionary<long, long>();
        var iqcReleasedMap = new Dictionary<long, decimal>();
        foreach (var q in iqcRows)
        {
            var rId = q.ReceiveLineId
                ?? (string.Equals(q.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                    ? q.SourceLineId
                    : null);
            if (rId is > 0)
            {
                iqcToReceiveMap[q.Id] = rId.Value;
            }

            if (q.DocStatus != DocStatuses.Audited)
            {
                continue;
            }

            var concessionRows = receiptRows
                .Where(rcp => string.Equals(rcp.ReceiptPath, "concession", StringComparison.OrdinalIgnoreCase)
                           && (rcp.IqcLineId == q.Id
                               || (string.Equals(rcp.SourcePage, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase)
                                   && rcp.SourceLineId == q.Id)))
                .ToList();

            var concessionOcc = concessionRows
                .Where(rcp => rcp.HeaderId != excludeRcpHeaderId)
                .Sum(rcp => rcp.DocStatus == DocStatuses.Closed ? rcp.ExecutedQty : Math.Max(rcp.Qty, rcp.ExecutedQty));

            var concessionExec = concessionRows.Sum(rcp => rcp.ExecutedQty);

            var unqualRejected = Math.Max(0m, q.UnqualifiedQty - concessionOcc);
            iqcReleasedMap[q.Id] = Math.Max(unqualRejected, q.ReturnedQty);
            unreceiptedIqcReturned += Math.Min(q.ReturnedQty, Math.Max(0m, q.UnqualifiedQty - concessionExec));
        }

        foreach (var rcv in receiveRows)
        {
            var returnedTemp = tempReceiptRows
                .Where(t => t.ReceiveLineId == rcv.Id
                         || (string.Equals(t.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                             && t.SourceLineId == rcv.Id))
                .Sum(t => t.ReturnedQty);

            var returnedRcp = receiptRows
                .Where(rcp =>
                    rcp.ReceiveLineId == rcv.Id
                    || (string.Equals(rcp.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                        && rcp.SourceLineId == rcv.Id)
                    || (rcp.IqcLineId is > 0 && iqcToReceiveMap.TryGetValue(rcp.IqcLineId.Value, out var m1) && m1 == rcv.Id)
                    || (string.Equals(rcp.SourcePage, PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase)
                        && rcp.SourceLineId is > 0
                        && iqcToReceiveMap.TryGetValue(rcp.SourceLineId.Value, out var m2)
                        && m2 == rcv.Id))
                .Sum(rcp => rcp.ReturnedQty);

            var returnedFromReceipts = returnedTemp + returnedRcp;
            var iqcReleased = iqcToReceiveMap
                .Where(kv => kv.Value == rcv.Id)
                .Sum(kv => iqcReleasedMap.GetValueOrDefault(kv.Key));

            receiveReturnedFromReceipts[rcv.Id] = returnedFromReceipts;
            receiveIqcReleased[rcv.Id] = iqcReleased;

            var rawOcc = rcv.DocStatus == DocStatuses.Closed ? rcv.ExecutedQty : Math.Max(rcv.Qty, rcv.ExecutedQty);
            receiveNetOccupied[rcv.Id] = rcv.DocStatus == DocStatuses.Closed
                ? Math.Max(0m, rawOcc - returnedFromReceipts)
                : Math.Max(0m, rawOcc - returnedFromReceipts - iqcReleased);
        }

        return new DownstreamOrderState(
            receiveNetOccupied,
            receiveReturnedFromReceipts,
            receiveIqcReleased,
            unreceiptedIqcReturned);
    }

    private static async Task<decimal> SumPendingReceivePoolAsync<TLine, THeader>(
        ISqlSugarClient db,
        long tenantId,
        long receiveLineId,
        long excludeHeaderId,
        CancellationToken ct)
        where TLine : Admin.Server.Features.Documents.Entities.WmsDocumentLineBase, new()
        where THeader : Admin.Server.Features.Documents.Entities.WmsDocumentHeaderBase, new()
    {
        // 只统计尚未完成入库审核回写（ExecutedQty == 0 且非关闭）的兄弟行，避免与 receiveLine.ExecutedQty 重复扣减
        var rows = await db.Queryable<TLine, THeader>((l, h) => l.HeaderId == h.Id)
            .Where((l, h) => l.TenantId == tenantId
                          && !l.IsDeleted
                          && !h.IsDeleted
                          && h.DocStatus != DocStatuses.Closed
                          && l.ExecutedQty <= 0m
                          && l.SourcePage == PurchaseDocTypes.Receive
                          && l.SourceLineId == receiveLineId
                          && l.HeaderId != excludeHeaderId)
            .Select((l, h) => l.Qty)
            .ToListAsync(ct);

        return rows.Sum();
    }

    private static async Task<decimal> SumPendingInspectReceiptForReceiveAsync(
        ISqlSugarClient db,
        long tenantId,
        long receiveLineId,
        long excludeHeaderId,
        CancellationToken ct)
    {
        var iqcLineIds = await db.Queryable<WmsPurIqcLine>()
            .Where(q => q.TenantId == tenantId
                     && !q.IsDeleted
                     && (q.ReceiveLineId == receiveLineId
                         || (q.SourcePage == PurchaseDocTypes.Receive && q.SourceLineId == receiveLineId)))
            .Select(q => q.Id)
            .ToListAsync(ct);

        var rows = await db.Queryable<WmsPurReceiptLine, WmsPurReceiptHeader>((l, h) => l.HeaderId == h.Id)
            .Where((l, h) => l.TenantId == tenantId
                          && !l.IsDeleted
                          && !h.IsDeleted
                          && h.DocStatus != DocStatuses.Closed
                          && !l.ChainWrittenBack
                          && l.HeaderId != excludeHeaderId
                          && (l.ReceiveLineId == receiveLineId
                              || (l.SourcePage == PurchaseDocTypes.Receive && l.SourceLineId == receiveLineId)
                              || (l.SourcePage == PurchaseDocTypes.Iqc && l.SourceLineId != null && iqcLineIds.Contains(l.SourceLineId.Value))))
            .Select((l, h) => l.Qty)
            .ToListAsync(ct);

        return rows.Sum();
    }
}

/// <summary>
/// 门禁 1：采购订单审核/关闭后数量、单价、供应商只读（<c>gate.pur_order_audited_readonly</c>）。
/// </summary>
public sealed class OrderAuditedReadonlyGate : IDocumentGate
{
    private const string ReadonlyMessage = "采购订单审核后数量、单价、供应商只读，要改请先关闭再新建";

    public string Code => PurchaseGateCodes.OrderAuditedReadonly;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.Id <= 0)
        {
            return;
        }

        var existingHeader = await context.Db.Queryable<WmsPurOrderHeader>()
            .Where(h => h.Id == doc.Id && h.TenantId == context.TenantId && !h.IsDeleted)
            .FirstAsync(ct);

        if (existingHeader is null)
        {
            return;
        }

        if (existingHeader.DocStatus is not (DocStatuses.Audited or DocStatuses.Closed))
        {
            return;
        }

        if (doc.PartnerId != existingHeader.PartnerId)
        {
            throw new BizException(ReadonlyMessage, 422, 422);
        }

        var existingLines = await context.Db.Queryable<WmsPurOrderLine>()
            .Where(l => l.HeaderId == doc.Id && l.TenantId == context.TenantId && !l.IsDeleted)
            .ToListAsync(ct);

        if (doc.Lines.Count != existingLines.Count)
        {
            throw new BizException(ReadonlyMessage, 422, 422);
        }

        var existingById = existingLines.ToDictionary(l => l.Id);
        foreach (var line in doc.Lines)
        {
            if (!existingById.TryGetValue(line.Id, out var oldLine))
            {
                throw new BizException(ReadonlyMessage, 422, 422);
            }

            if (line.MaterialId != oldLine.MaterialId || line.Qty != oldLine.Qty)
            {
                throw new BizException(ReadonlyMessage, 422, 422);
            }

            if (PurchaseGateHelper.TryGetValueIgnoreCase(line.ExtraFields, "unit_price", out _))
            {
                var newPrice = PurchaseGateHelper.ReadDecimal(line.ExtraFields, "unit_price");
                if (newPrice.HasValue && newPrice.Value != oldLine.UnitPrice)
                {
                    throw new BizException(ReadonlyMessage, 422, 422);
                }
            }
        }
    }
}

/// <summary>
/// 门禁 8：供应商被质量管理暂停准入时禁止审核采购订单（<c>gate.pur_order_supplier_not_suspended</c>）。
/// </summary>
public sealed class OrderSupplierNotSuspendedGate(
    ISupplierQualityService? supplierQualityService = null) : IDocumentGate
{
    public string Code => PurchaseGateCodes.OrderSupplierNotSuspended;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        if (supplierQualityService is null || context.Stage != DocGateStage.Audit)
        {
            return;
        }

        var partnerId = context.Document.PartnerId;
        if (partnerId is not > 0 || !context.Db.DbMaintenance.IsAnyTable("qm_supplier_quality", false))
        {
            return;
        }

        if (await supplierQualityService.IsSupplierSuspendedAsync(context.TenantId, partnerId.Value, ct))
        {
            throw new BizException("该供应商已被质量管理暂停准入，禁止审核采购订单", 422, 422);
        }
    }
}

/// <summary>
/// 门禁 2：采购超收校验（<c>gate.pur_over_receipt_check</c>），按 <c>inv.over_receipt_percent</c>
/// （<c>Material &gt; Partner &gt; Category &gt; Global</c>）实时锁行重算剩余并拦截超额。
/// </summary>
public sealed class OverReceiptCheckGate(
    IDbLockManager dbLockManager,
    IParamResolver paramResolver) : IDocumentGate
{
    public string Code => PurchaseGateCodes.OverReceiptCheck;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.NoSource)
        {
            return;
        }

        var sourcedLines = doc.Lines
            .Where(l => l.SourceLineId is > 0 && !string.IsNullOrWhiteSpace(l.SourcePage))
            .ToList();

        if (sourcedLines.Count == 0)
        {
            return;
        }

        var orderGroups = sourcedLines
            .Where(l => string.Equals(l.SourcePage!.Trim(), PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.SourceLineId!.Value)
            .OrderBy(g => g.Key)
            .ToList();

        if (orderGroups.Count > 0)
        {
            var orderLineIds = orderGroups.Select(g => g.Key).ToList();
            await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.OrderLine, orderLineIds, ct);

            var orderLines = (await context.Db.Queryable<WmsPurOrderLine>()
                    .Where(l => orderLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

            var orderHeaderIds = orderLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
            var orderHeaders = orderHeaderIds.Count == 0
                ? new Dictionary<long, WmsPurOrderHeader>()
                : (await context.Db.Queryable<WmsPurOrderHeader>()
                        .Where(h => orderHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

            foreach (var grp in orderGroups)
            {
                if (!orderLines.TryGetValue(grp.Key, out var orderLine)
                    || !orderHeaders.TryGetValue(orderLine.HeaderId, out var orderHeader))
                {
                    throw new BizException($"来源采购订单明细行 {grp.Key} 不存在或已删除", 422, 422);
                }

                if (orderHeader.DocStatus == DocStatuses.Closed)
                {
                    throw new BizException($"来源采购订单「{orderHeader.DocNo}」已关闭，不允许继续收货或入库", 422, 422);
                }
                if (orderHeader.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"来源采购订单「{orderHeader.DocNo}」尚未审核，不允许继续收货或入库", 422, 422);
                }

                var (_, remaining) = await PurchaseGateHelper.ComputeOrderLineRemainingAsync(
                    context.Db,
                    paramResolver,
                    context.ParamSnapshot,
                    context.TenantId,
                    orderLine,
                    orderHeader,
                    doc.DocType,
                    doc.Id,
                    ct);

                var requested = grp.Sum(l => l.Qty);
                if (requested > remaining)
                {
                    var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, orderLine.MaterialId, ct);
                    throw new BizException(
                        $"{matPrefix}超出采购订单「{orderHeader.DocNo}」允许收货数量，当前剩余可收 {PurchaseGateHelper.FormatQty(remaining)}，本次请求 {PurchaseGateHelper.FormatQty(requested)}",
                        422,
                        422);
                }
            }
        }

        var deliveryGroups = sourcedLines
            .Where(l => string.Equals(l.SourcePage!.Trim(), PurchaseDocTypes.Delivery, StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.SourceLineId!.Value)
            .OrderBy(g => g.Key)
            .ToList();

        if (deliveryGroups.Count > 0)
        {
            var deliveryLineIds = deliveryGroups.Select(g => g.Key).ToList();
            await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.DeliveryLine, deliveryLineIds, ct);

            var deliveryLines = (await context.Db.Queryable<WmsPurDeliveryLine>()
                    .Where(l => deliveryLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

            var deliveryHeaderIds = deliveryLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
            var deliveryHeaders = deliveryHeaderIds.Count == 0
                ? new Dictionary<long, WmsPurDeliveryHeader>()
                : (await context.Db.Queryable<WmsPurDeliveryHeader>()
                        .Where(h => deliveryHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

            foreach (var grp in deliveryGroups)
            {
                if (!deliveryLines.TryGetValue(grp.Key, out var deliveryLine)
                    || !deliveryHeaders.TryGetValue(deliveryLine.HeaderId, out var deliveryHeader))
                {
                    throw new BizException($"来源送货单明细行 {grp.Key} 不存在或已删除", 422, 422);
                }

                if (deliveryHeader.DocStatus == DocStatuses.Closed)
                {
                    throw new BizException($"来源送货单「{deliveryHeader.DocNo}」已关闭，不允许继续收货或入库", 422, 422);
                }
                if (deliveryHeader.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"来源送货单「{deliveryHeader.DocNo}」尚未审核，不允许继续收货或入库", 422, 422);
                }

                var (_, remaining) = await PurchaseGateHelper.ComputeDeliveryLineRemainingAsync(
                    context.Db,
                    paramResolver,
                    context.ParamSnapshot,
                    context.TenantId,
                    deliveryLine,
                    deliveryHeader,
                    doc.DocType,
                    doc.Id,
                    ct);

                var requested = grp.Sum(l => l.Qty);
                if (requested > remaining)
                {
                    var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, deliveryLine.MaterialId, ct);
                    throw new BizException(
                        $"{matPrefix}超出送货单「{deliveryHeader.DocNo}」允许收货数量，当前剩余可收 {PurchaseGateHelper.FormatQty(remaining)}，本次请求 {PurchaseGateHelper.FormatQty(requested)}",
                        422,
                        422);
                }
            }
        }
    }
}

/// <summary>
/// 门禁 3：检验方式路径门禁（<c>gate.pur_inspect_mode_path</c>）：
/// 采购入库单（<c>pur_receipt</c>）来源非 <c>pur_iqc</c> 时，严控物料 422 拦截，需检物料发出提示警告。
/// </summary>
public sealed class InspectModePathGate : IDocumentGate
{
    public string Code => PurchaseGateCodes.InspectModePath;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var matIds = doc.Lines.Select(l => l.MaterialId).Where(id => id > 0).Distinct().ToList();
        if (matIds.Count == 0)
        {
            return;
        }

        var matMap = (await context.Db.Queryable<MdMaterial>()
                .Where(m => matIds.Contains(m.Id))
                .ToListAsync(ct))
            .ToDictionary(m => m.Id);

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (!matMap.TryGetValue(line.MaterialId, out var mat))
            {
                continue;
            }

            if (string.Equals(line.SourcePage?.Trim(), PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var mode = MaterialInspectModes.Normalize(mat.InspectMode);
            if (string.Equals(mode, MaterialInspectModes.Strict, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("严控物料必须先走暂收与来料检验（P5），禁止直接采购入库", 422, 422);
            }

            if (string.Equals(mode, MaterialInspectModes.Required, StringComparison.OrdinalIgnoreCase))
            {
                context.Warnings.Add($"第 {i + 1} 行物料「{mat.Code}」：需检物料建议先暂收检验");
            }
        }
    }
}

/// <summary>
/// 门禁 4：入库上限与暂收共用池校验（<c>gate.pur_receipt_limit_and_pool</c>）：
/// 按来源行升序加锁后，校验 P5（<c>min(iqc合格剩余, 暂收行剩余)</c>）、P3/P4（暂收行剩余）及 P1/P2 上限。
/// </summary>
public sealed class ReceiptLimitAndPoolGate(
    IDbLockManager dbLockManager,
    IParamResolver paramResolver) : IDocumentGate
{
    public string Code => PurchaseGateCodes.ReceiptLimitAndPool;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.NoSource)
        {
            return;
        }

        var sourcedLines = doc.Lines
            .Where(l => l.SourceLineId is > 0 && !string.IsNullOrWhiteSpace(l.SourcePage))
            .ToList();

        if (sourcedLines.Count == 0)
        {
            return;
        }

        // 1. P5：pur_receipt 来源为 pur_iqc
        var isConcession = string.Equals(
            PurchaseGateHelper.ReadString(doc.ExtraFields, "receipt_path"),
            "concession",
            StringComparison.OrdinalIgnoreCase);

        var iqcGroups = sourcedLines
            .Where(l => string.Equals(l.SourcePage!.Trim(), PurchaseDocTypes.Iqc, StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.SourceLineId!.Value)
            .OrderBy(g => g.Key)
            .ToList();

        if (iqcGroups.Count > 0)
        {
            var iqcLineIds = iqcGroups.Select(g => g.Key).ToList();
            await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.IqcLine, iqcLineIds, ct);

            var iqcLines = (await context.Db.Queryable<WmsPurIqcLine>()
                    .Where(l => iqcLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

            var iqcHeaderIds = iqcLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
            var iqcHeaders = iqcHeaderIds.Count == 0
                ? new Dictionary<long, WmsPurIqcHeader>()
                : (await context.Db.Queryable<WmsPurIqcHeader>()
                        .Where(h => iqcHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

            var receiveLineIds = iqcLines.Values
                .Select(l => l.ReceiveLineId ?? (string.Equals(l.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? l.SourceLineId : null))
                .Where(id => id is > 0)
                .Select(id => id!.Value)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            var receiveLines = new Dictionary<long, WmsPurReceiveLine>();
            if (receiveLineIds.Count > 0)
            {
                await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.ReceiveLine, receiveLineIds, ct);
                receiveLines = (await context.Db.Queryable<WmsPurReceiveLine>()
                        .Where(r => receiveLineIds.Contains(r.Id) && r.TenantId == context.TenantId && !r.IsDeleted)
                        .ToListAsync(ct))
                    .ToDictionary(r => r.Id);
            }

            // 按暂收池分组汇总本次总请求，防止同一张入库单多行指向同一暂收行超池
            var requestedByReceivePool = new Dictionary<long, decimal>();
            foreach (var grp in iqcGroups)
            {
                if (!iqcLines.TryGetValue(grp.Key, out var iqcLine)
                    || !iqcHeaders.TryGetValue(iqcLine.HeaderId, out var iqcHeader))
                {
                    throw new BizException($"来源来料检验单明细行 {grp.Key} 不存在或已删除", 422, 422);
                }

                if (iqcHeader.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"来料检验单「{iqcHeader.DocNo}」尚未审核，不允许执行检验入库", 422, 422);
                }

                var iqcRemaining = isConcession
                    ? await PurchaseGateHelper.ComputeIqcConcessionRemainingAsync(
                        context.Db, context.TenantId, iqcLine, doc.Id, ct)
                    : await PurchaseGateHelper.ComputeIqcLineRemainingAsync(
                        context.Db, context.TenantId, iqcLine, doc.Id, ct);

                var requested = grp.Sum(l => l.Qty);
                var recLineId = iqcLine.ReceiveLineId
                    ?? (string.Equals(iqcLine.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) ? iqcLine.SourceLineId : null);

                var effectiveLimit = iqcRemaining;
                if (recLineId is > 0 && receiveLines.TryGetValue(recLineId.Value, out var receiveLine))
                {
                    var receiveRemaining = await PurchaseGateHelper.ComputeReceiveLinePoolRemainingAsync(
                        context.Db, context.TenantId, receiveLine, doc.DocType, doc.Id, ct);
                    effectiveLimit = Math.Min(iqcRemaining, receiveRemaining);

                    requestedByReceivePool[recLineId.Value] = requestedByReceivePool.GetValueOrDefault(recLineId.Value) + requested;
                    if (requestedByReceivePool[recLineId.Value] > receiveRemaining)
                    {
                        var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, iqcLine.MaterialId, ct);
                        throw new BizException(
                            $"{matPrefix}超出暂收行共享池剩余数量（暂收剩余 {PurchaseGateHelper.FormatQty(receiveRemaining)}，检验合格剩余 {PurchaseGateHelper.FormatQty(iqcRemaining)}），本次合计请求 {PurchaseGateHelper.FormatQty(requestedByReceivePool[recLineId.Value])}",
                            422,
                            422);
                    }
                }

                if (requested > effectiveLimit)
                {
                    var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, iqcLine.MaterialId, ct);
                    throw new BizException(
                        $"{matPrefix}超出检验单「{iqcHeader.DocNo}」允许入库上限（当前上限 {PurchaseGateHelper.FormatQty(effectiveLimit)}，本次请求 {PurchaseGateHelper.FormatQty(requested)}）",
                        422,
                        422);
                }
            }
        }

        // 2. P3/P4：pur_temp_receipt（或直接来源为 pur_receive 的行）
        var receiveGroups = sourcedLines
            .Where(l => string.Equals(l.SourcePage!.Trim(), PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase))
            .GroupBy(l => l.SourceLineId!.Value)
            .OrderBy(g => g.Key)
            .ToList();

        if (receiveGroups.Count > 0)
        {
            var recLineIds = receiveGroups.Select(g => g.Key).ToList();
            await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.ReceiveLine, recLineIds, ct);

            var recLines = (await context.Db.Queryable<WmsPurReceiveLine>()
                    .Where(l => recLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(l => l.Id);

            var recHeaderIds = recLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
            var recHeaders = recHeaderIds.Count == 0
                ? new Dictionary<long, WmsPurReceiveHeader>()
                : (await context.Db.Queryable<WmsPurReceiveHeader>()
                        .Where(h => recHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                        .ToListAsync(ct))
                    .ToDictionary(h => h.Id);

            foreach (var grp in receiveGroups)
            {
                if (!recLines.TryGetValue(grp.Key, out var receiveLine)
                    || !recHeaders.TryGetValue(receiveLine.HeaderId, out var receiveHeader))
                {
                    throw new BizException($"来源暂收单明细行 {grp.Key} 不存在或已删除", 422, 422);
                }

                if (receiveHeader.DocStatus == DocStatuses.Closed)
                {
                    throw new BizException($"来源暂收单「{receiveHeader.DocNo}」已关闭，不允许继续入库", 422, 422);
                }
                if (receiveHeader.DocStatus != DocStatuses.Audited)
                {
                    throw new BizException($"来源暂收单「{receiveHeader.DocNo}」尚未审核，不允许执行暂收入库", 422, 422);
                }

                var receiveRemaining = await PurchaseGateHelper.ComputeReceiveLinePoolRemainingAsync(
                    context.Db, context.TenantId, receiveLine, doc.DocType, doc.Id, ct);

                var requested = grp.Sum(l => l.Qty);
                if (requested > receiveRemaining)
                {
                    var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, receiveLine.MaterialId, ct);
                    throw new BizException(
                        $"{matPrefix}超出暂收单「{receiveHeader.DocNo}」剩余可入数量（当前暂收池剩余 {PurchaseGateHelper.FormatQty(receiveRemaining)}，本次请求 {PurchaseGateHelper.FormatQty(requested)}）",
                        422,
                        422);
                }

                // 若该暂收行有上游订单/送货单，复核其自身未超上游总容差
                if (receiveLine.SourceLineId is > 0 && string.Equals(receiveLine.SourcePage, PurchaseDocTypes.Order, StringComparison.OrdinalIgnoreCase))
                {
                    await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.OrderLine, [receiveLine.SourceLineId.Value], ct);
                    var ordLine = await context.Db.Queryable<WmsPurOrderLine>()
                        .Where(o => o.Id == receiveLine.SourceLineId.Value && o.TenantId == context.TenantId && !o.IsDeleted)
                        .FirstAsync(ct);
                    if (ordLine is not null)
                    {
                        var ordHeader = await context.Db.Queryable<WmsPurOrderHeader>()
                            .Where(h => h.Id == ordLine.HeaderId && h.TenantId == context.TenantId && !h.IsDeleted)
                            .FirstAsync(ct);
                        if (ordHeader is not null)
                        {
                            var paramCtx = await PurchaseGateHelper.BuildParamContextAsync(
                                context.Db, ordLine.MaterialId, ordHeader.PartnerId, ordLine.WarehouseId ?? ordHeader.WarehouseId, ct);
                            var overPct = Math.Max(0m, await PurchaseGateHelper.ReadDecimalParamAsync(
                                paramResolver, context.ParamSnapshot, PurchaseParamKeys.OverReceiptPercent, paramCtx, 0m, ct));
                            var allowedTotal = Math.Round(ordLine.Qty * (1m + overPct / 100m), 6, MidpointRounding.AwayFromZero);
                            var effectiveExecuted = await PurchaseGateHelper.ComputeOrderLineEffectiveExecutedAsync(
                                context.Db, context.TenantId, ordLine, ct);
                            if (effectiveExecuted + requested > allowedTotal)
                            {
                                var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, ordLine.MaterialId, ct);
                                throw new BizException(
                                    $"{matPrefix}超出采购订单「{ordHeader.DocNo}」允许收货上限（上限 {PurchaseGateHelper.FormatQty(allowedTotal)}，已入 {PurchaseGateHelper.FormatQty(effectiveExecuted)}）",
                                    422,
                                    422);
                            }
                        }
                    }
                }
            }
        }
    }
}

/// <summary>
/// 门禁 5：已生成来料检验单的暂收行及需检/严检物料禁止走暂收入库（<c>gate.pur_temp_receipt_no_iqc</c>）。
/// </summary>
public sealed class TempReceiptNoIqcGate : IDocumentGate
{
    public string Code => PurchaseGateCodes.TempReceiptNoIqc;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var matMap = await DocumentGateHelper.LoadMaterialsByLinesAsync(context.Db, doc, null, ct);

        var lineReceiveIds = new long?[doc.Lines.Count];
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var l = doc.Lines[i];
            lineReceiveIds[i] = PurchaseGateHelper.ReadLong(l.ExtraFields, "receive_line_id")
                                ?? (string.Equals(l.SourcePage?.Trim(), PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase)
                                    ? l.SourceLineId
                                    : null);
        }

        var receiveLineIds = lineReceiveIds
            .Where(id => id is > 0)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var receiveLineMap = receiveLineIds.Count == 0
            ? new Dictionary<long, WmsPurReceiveLine>()
            : (await context.Db.Queryable<WmsPurReceiveLine>()
                    .Where(r => receiveLineIds.Contains(r.Id) && r.TenantId == context.TenantId && !r.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(r => r.Id);

        var activeIqcReceiveLineIds = new HashSet<long>();
        if (receiveLineIds.Count > 0)
        {
            var iqcLinks = await context.Db.Queryable<WmsPurIqcLine, WmsPurIqcHeader>((q, h) => q.HeaderId == h.Id)
                .Where((q, h) => q.TenantId == context.TenantId
                              && !q.IsDeleted
                              && !h.IsDeleted
                              && ((q.ReceiveLineId != null && receiveLineIds.Contains(q.ReceiveLineId.Value))
                                  || (q.SourcePage == PurchaseDocTypes.Receive && q.SourceLineId != null && receiveLineIds.Contains(q.SourceLineId.Value))))
                .Select((q, h) => new { q.ReceiveLineId, q.SourcePage, q.SourceLineId })
                .ToListAsync(ct);

            foreach (var link in iqcLinks)
            {
                if (link.ReceiveLineId is > 0)
                {
                    activeIqcReceiveLineIds.Add(link.ReceiveLineId.Value);
                }
                if (string.Equals(link.SourcePage, PurchaseDocTypes.Receive, StringComparison.OrdinalIgnoreCase) && link.SourceLineId is > 0)
                {
                    activeIqcReceiveLineIds.Add(link.SourceLineId.Value);
                }
            }
        }

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;
            matMap.TryGetValue(line.MaterialId, out var mat);
            var matLabel = mat is not null ? $"「{mat.Code} {mat.Name}」" : $"（ID: {line.MaterialId}）";

            var recLineId = lineReceiveIds[i];
            var hasIqc = false;
            if (recLineId is > 0)
            {
                if (receiveLineMap.TryGetValue(recLineId.Value, out var recLine)
                    && (recLine.HasIqc || recLine.IqcId is > 0 || recLine.IqcLineId is > 0))
                {
                    hasIqc = true;
                }
                else if (activeIqcReceiveLineIds.Contains(recLineId.Value))
                {
                    hasIqc = true;
                }
            }

            if (hasIqc)
            {
                throw new BizException(
                    $"第 {rowNo} 行物料{matLabel}已生成来料检验单的暂收行只能走检验入库，不能走暂收入库（为需检物料，不允许暂收入库，请先完成来料检验(IQC)）",
                    422,
                    422);
            }

            if (mat is not null
                && (string.Equals(mat.InspectMode, MaterialInspectModes.Required, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(mat.InspectMode, MaterialInspectModes.Strict, StringComparison.OrdinalIgnoreCase)))
            {
                throw new BizException(
                    $"第 {rowNo} 行物料{matLabel}为需检物料，不允许暂收入库，请先完成来料检验(IQC)",
                    422,
                    422);
            }
        }
    }
}

/// <summary>
/// 门禁 6：来料检验单数量校验（合格+不合格&lt;=报检，审核时须相等）、不合格必填不良信息与复检次数校验（<c>gate.pur_iqc_qty_and_recheck</c>）。
/// </summary>
public sealed class IqcQtyAndRecheckGate(IParamResolver paramResolver) : IDocumentGate
{
    public string Code => PurchaseGateCodes.IqcQtyAndRecheck;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var headerDefectCategoryId = PurchaseGateHelper.ReadLong(doc.ExtraFields, "defect_category_id");
        var headerDefectId = PurchaseGateHelper.ReadLong(doc.ExtraFields, "defect_id");
        var headerDefectDesc = PurchaseGateHelper.ReadString(doc.ExtraFields, "defect_desc");
        var headerRecheckCount = PurchaseGateHelper.ReadInt(doc.ExtraFields, "recheck_count") ?? 0;

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;

            if (line.QualifiedQty < 0m || line.UnqualifiedQty < 0m)
            {
                throw new BizException($"第 {rowNo} 行合格数量与不合格数量不能为负数", 422, 422);
            }

            var judgedTotal = line.QualifiedQty + line.UnqualifiedQty;
            if (judgedTotal > line.Qty)
            {
                throw new BizException(
                    $"第 {rowNo} 行合格数量与不合格数量之和（{PurchaseGateHelper.FormatQty(judgedTotal)}）不能超过报检数量（{PurchaseGateHelper.FormatQty(line.Qty)}）",
                    422,
                    422);
            }

            if (context.Stage == DocGateStage.Audit && judgedTotal != line.Qty)
            {
                throw new BizException(
                    $"第 {rowNo} 行审核时合格数量与不合格数量之和（{PurchaseGateHelper.FormatQty(judgedTotal)}）必须等于报检数量（{PurchaseGateHelper.FormatQty(line.Qty)}）",
                    422,
                    422);
            }

            if (line.UnqualifiedQty > 0m)
            {
                var lineDefectCat = PurchaseGateHelper.ReadLong(line.ExtraFields, "defect_category_id") ?? headerDefectCategoryId;
                var lineDefectId = PurchaseGateHelper.ReadLong(line.ExtraFields, "defect_id") ?? headerDefectId;
                var lineDefectDesc = PurchaseGateHelper.ReadString(line.ExtraFields, "defect_desc") ?? headerDefectDesc;

                var hasDefectOnHeaderOrLine = lineDefectCat is > 0
                    || lineDefectId is > 0
                    || !string.IsNullOrWhiteSpace(lineDefectDesc)
                    || !string.IsNullOrWhiteSpace(line.Remark);

                if (!hasDefectOnHeaderOrLine && line.Id > 0)
                {
                    hasDefectOnHeaderOrLine = await context.Db.Queryable<WmsPurIqcItem>()
                        .Where(item => item.LineId == line.Id
                                    && item.TenantId == context.TenantId
                                    && !item.IsDeleted
                                    && item.Result == PurchaseIqcItemResults.Unqualified
                                    && (item.DefectCategoryId > 0 || item.DefectId > 0 || (item.Remark != null && item.Remark != "")))
                        .AnyAsync(ct);
                }

                if (!hasDefectOnHeaderOrLine)
                {
                    throw new BizException($"第 {rowNo} 行存在不合格数量，必须填写不良分类、不良项或不良说明", 422, 422);
                }
            }

            var recheckCount = PurchaseGateHelper.ReadInt(line.ExtraFields, "recheck_count") ?? headerRecheckCount;
            if (recheckCount > 0)
            {
                var paramCtx = await PurchaseGateHelper.BuildParamContextAsync(
                    context.Db, line.MaterialId, doc.PartnerId, line.WarehouseId ?? doc.WarehouseId, ct);
                var maxRecheck = await PurchaseGateHelper.ReadIntParamAsync(
                    paramResolver, context.ParamSnapshot, PurchaseParamKeys.RecheckMaxTimes, paramCtx, 2, ct);

                if (recheckCount > maxRecheck)
                {
                    throw new BizException(
                        $"第 {rowNo} 行复检次数 {recheckCount} 超过参数允许的最大复检次数 {maxRecheck}",
                        422,
                        422);
                }
            }
        }
    }
}

/// <summary>
/// 门禁 7：采购退货单可退量（禁止超退）及无源审核权限校验（<c>gate.pur_return_limit</c>）。
/// </summary>
public sealed class ReturnLimitGate(
    IDbLockManager dbLockManager,
    IPermissionProvider permissionProvider,
    ICurrentUser? currentUser = null) : IDocumentGate
{
    public string Code => PurchaseGateCodes.ReturnLimit;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;

        if (doc.NoSource && context.Stage is DocGateStage.Audit or DocGateStage.Execute)
        {
            if (currentUser?.IsSuperAdmin != true)
            {
                var perms = context.UserId > 0
                    ? await permissionProvider.GetPermissionsAsync(context.UserId, context.TenantId, ct)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (!perms.Contains(PurchasePermissions.ReturnAuditNoSource, StringComparer.OrdinalIgnoreCase))
                {
                    throw new BizException(
                        $"无源采购退货单审核需要独立权限 {PurchasePermissions.ReturnAuditNoSource}",
                        403,
                        403);
                }
            }
        }

        if (doc.NoSource)
        {
            return;
        }

        var sourcedLines = doc.Lines
            .Where(l => l.SourceLineId is > 0 && !string.IsNullOrWhiteSpace(l.SourcePage))
            .ToList();

        if (sourcedLines.Count == 0)
        {
            return;
        }

        var grouped = sourcedLines
            .GroupBy(l => (SourcePage: l.SourcePage!.Trim().ToLowerInvariant(), SourceLineId: l.SourceLineId!.Value))
            .OrderBy(g => g.Key.SourcePage, StringComparer.Ordinal)
            .ThenBy(g => g.Key.SourceLineId)
            .ToList();

        foreach (var grp in grouped)
        {
            var (sourcePage, sourceLineId) = grp.Key;
            decimal returnable;
            long srcMaterialId;

            switch (sourcePage)
            {
                case PurchaseDocTypes.Receipt:
                {
                    await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.ReceiptLine, [sourceLineId], ct);
                    var src = await context.Db.Queryable<WmsPurReceiptLine>()
                        .Where(l => l.Id == sourceLineId && l.TenantId == context.TenantId && !l.IsDeleted)
                        .FirstAsync(ct)
                        ?? throw new BizException($"来源采购入库行 {sourceLineId} 不存在或已删除", 422, 422);
                    returnable = src.ExecutedQty - src.ReturnedQty;
                    srcMaterialId = src.MaterialId;
                    break;
                }

                case PurchaseDocTypes.TempReceipt:
                {
                    await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.TempReceiptLine, [sourceLineId], ct);
                    var src = await context.Db.Queryable<WmsPurTempReceiptLine>()
                        .Where(l => l.Id == sourceLineId && l.TenantId == context.TenantId && !l.IsDeleted)
                        .FirstAsync(ct)
                        ?? throw new BizException($"来源暂收入库行 {sourceLineId} 不存在或已删除", 422, 422);
                    returnable = src.ExecutedQty - src.ReturnedQty;
                    srcMaterialId = src.MaterialId;
                    break;
                }

                case PurchaseDocTypes.Iqc:
                {
                    await dbLockManager.LockRowsAsync(context.Db, PurchaseTables.IqcLine, [sourceLineId], ct);
                    var src = await context.Db.Queryable<WmsPurIqcLine>()
                        .Where(l => l.Id == sourceLineId && l.TenantId == context.TenantId && !l.IsDeleted)
                        .FirstAsync(ct)
                        ?? throw new BizException($"来源来料检验行 {sourceLineId} 不存在或已删除", 422, 422);
                    returnable = Math.Max(src.UnqualifiedQty, src.ExecutedQty) - src.ReturnedQty;
                    srcMaterialId = src.MaterialId;
                    break;
                }

                default:
                    continue;
            }

            // 扣除其他尚未执行的采购退货单对同一来源行的占用
            var pendingReturnRows = await context.Db.Queryable<WmsPurReturnLine, WmsPurReturnHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == context.TenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && h.DocStatus != DocStatuses.Closed
                              && l.ExecutedQty < l.Qty
                              && l.SourcePage == sourcePage
                              && l.SourceLineId == sourceLineId
                              && l.HeaderId != doc.Id)
                .Select((l, h) => new { l.Qty, l.ExecutedQty })
                .ToListAsync(ct);

            var pendingOccupied = pendingReturnRows.Sum(r => Math.Max(0m, r.Qty - r.ExecutedQty));
            var effectiveReturnable = Math.Max(0m, returnable - pendingOccupied);
            var requested = grp.Sum(l => l.Qty);

            if (requested > effectiveReturnable)
            {
                var matPrefix = await PurchaseGateHelper.FormatMaterialPrefixAsync(context.Db, srcMaterialId, ct);
                throw new BizException(
                    $"{matPrefix}退货数量 {PurchaseGateHelper.FormatQty(requested)} 超出可退数量 {PurchaseGateHelper.FormatQty(effectiveReturnable)}，禁止超退",
                    422,
                    422);
            }
        }
    }
}
