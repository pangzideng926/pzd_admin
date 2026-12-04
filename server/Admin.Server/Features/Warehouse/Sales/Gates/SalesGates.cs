using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Engine.Services;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Sales.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Sales.Gates;

internal static class SalesGateHelper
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

    public static bool ReadBool(IReadOnlyDictionary<string, object?>? dict, string key, bool fallback = false)
    {
        if (dict is null || !TryGetValueIgnoreCase(dict, key, out var val) || val is null || val is DBNull)
        {
            return fallback;
        }

        return val switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            decimal d => d != 0m,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var n) => n != 0,
            JsonElement { ValueKind: JsonValueKind.String } je => ParseBoolString(je.GetString(), fallback),
            string s => ParseBoolString(s, fallback),
            _ => fallback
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
        string? treePath = null;
        long? categoryId = null;

        if (materialId > 0)
        {
            var material = await db.Queryable<MdMaterial>()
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

    public static async Task<bool> ReadBoolParamAsync(
        IParamResolver paramResolver,
        IParamSnapshot? snapshot,
        string key,
        ParamResolveContext ctx,
        bool fallback,
        CancellationToken ct)
    {
        try
        {
            var raw = snapshot is not null
                ? snapshot.GetRaw(key, ctx)
                : await paramResolver.GetRawAsync(key, ctx, ct);

            return ParseBoolString(raw, fallback);
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return fallback;
        }
    }

    public static decimal ComputeRequestedLineQty(DocumentGateContext context, DocumentLine line)
    {
        var remainingOnLine = Math.Max(0m, line.Qty - line.ExecutedQty);
        if (context.Stage is DocGateStage.Execute or DocGateStage.Audit && context.ActionPayload is not null)
        {
            var targetLineId = ReadLong(context.ActionPayload, "lineId");
            if (targetLineId is > 0)
            {
                if (targetLineId.Value != line.Id)
                {
                    return 0m;
                }

                var partialQty = ReadDecimal(context.ActionPayload, "qty");
                return partialQty.HasValue ? Math.Max(0m, partialQty.Value) : remainingOnLine;
            }
        }

        return remainingOnLine;
    }

    private static bool ParseBoolString(string? raw, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.Equals(trimmed, "0", StringComparison.Ordinal)
            || string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return fallback;
    }
}

/// <summary>
/// 门禁 1：销售发货单可发数量校验（<c>gate.sal_delivery_shippable_limit</c>）。
/// 在行锁下按 Spec §12.3 计算：<c>可发数量 = 订单数量 − 已发(executed_qty) + 已退(returned_qty) − 其他未执行发货单关联未执行数量</c>
/// （排除当前 <c>sal_delivery</c>，仅统计 <c>DocStatus != Closed &amp;&amp; ExecutedQty &lt; Qty</c> 的发货单），
/// 未启用 <c>doc.allow_over_issue</c> 且超出可发数量则抛 422。
/// </summary>
public sealed class DeliveryShippableLimitGate(
    IDbLockManager dbLockManager,
    IParamResolver paramResolver,
    IQualityGate? qualityGate = null) : IDocumentGate
{
    public string Code => SalesGateCodes.DeliveryShippableLimit;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;

        if (context.Stage == DocGateStage.Audit && qualityGate is not null)
        {
            await EvaluateOqcGateAsync(context, qualityGate, ct);
        }

        if (doc.NoSource)
        {
            return;
        }

        var orderSourcedLines = doc.Lines
            .Where(l => l.SourceLineId is > 0
                     && string.Equals(l.SourcePage?.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (orderSourcedLines.Count == 0)
        {
            return;
        }

        var orderGroups = orderSourcedLines
            .GroupBy(l => l.SourceLineId!.Value)
            .OrderBy(g => g.Key)
            .ToList();

        var orderLineIds = orderGroups.Select(g => g.Key).ToList();
        await dbLockManager.LockRowsAsync(context.Db, SalesTables.OrderLine, orderLineIds, ct);

        var orderLines = (await context.Db.Queryable<WmsSalOrderLine>()
                .Where(l => orderLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var orderHeaderIds = orderLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
        var orderHeaders = orderHeaderIds.Count == 0
            ? new Dictionary<long, WmsSalOrderHeader>()
            : (await context.Db.Queryable<WmsSalOrderHeader>()
                    .Where(h => orderHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(h => h.Id);

        foreach (var grp in orderGroups)
        {
            if (!orderLines.TryGetValue(grp.Key, out var orderLine)
                || !orderHeaders.TryGetValue(orderLine.HeaderId, out var orderHeader))
            {
                throw new BizException($"来源销售订单明细行 {grp.Key} 不存在或已删除", 422, 422);
            }

            if (orderHeader.DocStatus == DocStatuses.Closed)
            {
                throw new BizException($"来源销售订单「{orderHeader.DocNo}」已关闭，不允许继续发货", 422, 422);
            }
            if (orderHeader.DocStatus != DocStatuses.Audited)
            {
                throw new BizException($"来源销售订单「{orderHeader.DocNo}」尚未审核，不允许继续发货", 422, 422);
            }

            var otherRows = await context.Db.Queryable<WmsSalDeliveryLine, WmsSalDeliveryHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == context.TenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && h.DocStatus != DocStatuses.Closed
                              && l.ExecutedQty < l.Qty
                              && l.SourcePage == SalesDocTypes.Order
                              && l.SourceLineId == orderLine.Id
                              && l.HeaderId != doc.Id)
                .Select((l, h) => new { l.Qty, l.ExecutedQty })
                .ToListAsync(ct);

            var otherUnexecuted = otherRows.Sum(r => Math.Max(0m, r.Qty - r.ExecutedQty));
            var shippable = Math.Max(0m, orderLine.Qty - orderLine.ExecutedQty + orderLine.ReturnedQty - otherUnexecuted);

            var requested = grp.Sum(l => SalesGateHelper.ComputeRequestedLineQty(context, l));
            if (requested <= shippable)
            {
                continue;
            }

            var paramCtx = await SalesGateHelper.BuildParamContextAsync(
                context.Db,
                orderLine.MaterialId,
                orderHeader.PartnerId,
                orderLine.WarehouseId ?? orderHeader.WarehouseId,
                ct);

            var allowOverIssue = await SalesGateHelper.ReadBoolParamAsync(
                paramResolver,
                context.ParamSnapshot,
                SalesParamKeys.AllowOverIssue,
                paramCtx,
                fallback: false,
                ct);

            if (!allowOverIssue)
            {
                var matPrefix = await SalesGateHelper.FormatMaterialPrefixAsync(context.Db, orderLine.MaterialId, ct);
                throw new BizException(
                    $"{matPrefix}超出销售订单「{orderHeader.DocNo}」可发数量，当前可发 {SalesGateHelper.FormatQty(shippable)}，本次请求 {SalesGateHelper.FormatQty(requested)}",
                    422,
                    422);
            }
        }
    }

    private static async Task EvaluateOqcGateAsync(
        DocumentGateContext context,
        IQualityGate qualityGate,
        CancellationToken ct)
    {
        var doc = context.Document;
        var hasStageTable = context.Db.DbMaintenance.IsAnyTable("qm_stage_inspection", false);

        Dictionary<long, long> sourceOrderIdsByLine = new();
        long? docSourceOrderId = null;

        if (hasStageTable)
        {
            var orderLineIds = doc.Lines
                .Where(l => l.SourceLineId is > 0
                            && string.Equals(l.SourcePage?.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase))
                .Select(l => l.SourceLineId!.Value)
                .Distinct()
                .ToList();

            if (orderLineIds.Count > 0)
            {
                var orderLines = await context.Db.Queryable<WmsSalOrderLine>()
                    .Where(l => orderLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                    .Select(l => new { l.Id, l.HeaderId })
                    .ToListAsync(ct);

                sourceOrderIdsByLine = orderLines.ToDictionary(x => x.Id, x => x.HeaderId);
            }

            if (!string.IsNullOrWhiteSpace(doc.SourceDocNo))
            {
                var sourceDocNo = doc.SourceDocNo.Trim();
                var headerId = await context.Db.Queryable<WmsSalOrderHeader>()
                    .Where(h => h.TenantId == context.TenantId && !h.IsDeleted && h.DocNo == sourceDocNo)
                    .Select(h => (long?)h.Id)
                    .FirstAsync(ct);
                if (headerId is > 0)
                {
                    docSourceOrderId = headerId;
                }
            }
        }

        static bool IsLotCompatible(string? inspLotNo, string lineLotNo)
        {
            if (string.IsNullOrWhiteSpace(inspLotNo))
            {
                return true;
            }

            return !string.IsNullOrEmpty(lineLotNo)
                && string.Equals(inspLotNo.Trim(), lineLotNo, StringComparison.OrdinalIgnoreCase);
        }

        static bool IsExactLotMatch(string? inspLotNo, string lineLotNo)
            => !string.IsNullOrEmpty(lineLotNo)
               && !string.IsNullOrWhiteSpace(inspLotNo)
               && string.Equals(inspLotNo.Trim(), lineLotNo, StringComparison.OrdinalIgnoreCase);

        foreach (var group in doc.Lines
                     .Where(l => l.MaterialId > 0)
                     .GroupBy(l => (l.MaterialId, LotNo: InventoryLotHelper.NormalizeLotNo(l.LotNo))))
        {
            var (materialId, lotNo) = group.Key;
            long? matchedInspectionId = null;

            if (hasStageTable)
            {
                var deliveryOqcCandidates = doc.Id > 0
                    ? await context.Db.Queryable<QmStageInspection>()
                        .Where(x => x.TenantId == context.TenantId
                                    && !x.IsDeleted
                                    && x.Stage == QmsStages.Oqc
                                    && x.MaterialId == materialId
                                    && x.SourceId == doc.Id
                                    && (x.SourcePage == null || x.SourcePage == SalesDocTypes.Delivery))
                        .OrderByDescending(x => x.Id)
                        .ToListAsync(ct)
                    : [];

                var compatibleDeliveryOqcs = deliveryOqcCandidates
                    .Where(x => IsLotCompatible(x.LotNo, lotNo))
                    .ToList();

                var passedDeliveryOqc = compatibleDeliveryOqcs
                    .Where(x => string.Equals(x.Result, QmsStageInspectResults.Pass, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(x => IsExactLotMatch(x.LotNo, lotNo))
                    .ThenByDescending(x => x.Id)
                    .FirstOrDefault();

                if (passedDeliveryOqc is not null)
                {
                    matchedInspectionId = passedDeliveryOqc.Id;
                }
                else if (compatibleDeliveryOqcs.Count == 0)
                {
                    var orderIds = new HashSet<long>();
                    foreach (var line in group)
                    {
                        var isOrderPage = string.IsNullOrWhiteSpace(line.SourcePage)
                            || string.Equals(line.SourcePage.Trim(), SalesDocTypes.Order, StringComparison.OrdinalIgnoreCase);
                        if (!isOrderPage)
                        {
                            continue;
                        }

                        if (line.SourceLineId is > 0 && sourceOrderIdsByLine.TryGetValue(line.SourceLineId.Value, out var headerId))
                        {
                            orderIds.Add(headerId);
                        }

                        if (line.SourceId is > 0)
                        {
                            orderIds.Add(line.SourceId.Value);
                        }
                    }

                    if (docSourceOrderId is > 0)
                    {
                        orderIds.Add(docSourceOrderId.Value);
                    }

                    if (orderIds.Count > 0)
                    {
                        var orderIdList = orderIds.ToList();
                        var orderOqcCandidates = await context.Db.Queryable<QmStageInspection>()
                            .Where(x => x.TenantId == context.TenantId
                                        && !x.IsDeleted
                                        && x.Stage == QmsStages.Oqc
                                        && x.MaterialId == materialId
                                        && x.Result == QmsStageInspectResults.Pass
                                        && x.SourceId != null
                                        && orderIdList.Contains(x.SourceId.Value)
                                        && (x.SourcePage == null || x.SourcePage == SalesDocTypes.Order))
                            .OrderByDescending(x => x.Id)
                            .ToListAsync(ct);

                        var passedOrderOqc = orderOqcCandidates
                            .Where(x => IsLotCompatible(x.LotNo, lotNo))
                            .OrderByDescending(x => IsExactLotMatch(x.LotNo, lotNo))
                            .ThenByDescending(x => x.Id)
                            .FirstOrDefault();

                        matchedInspectionId = passedOrderOqc?.Id;
                    }
                }
            }

            var gateResult = await qualityGate.CheckAsync(new QualityGateCheckRequest
            {
                Stage = QmsStages.Oqc,
                MaterialId = materialId,
                LotNo = string.IsNullOrWhiteSpace(lotNo) ? null : lotNo,
                PartnerId = doc.PartnerId,
                SourcePage = SalesDocTypes.Delivery,
                SourceId = doc.Id > 0 ? doc.Id : null,
                SourceNo = doc.DocNo,
                InspectionId = matchedInspectionId,
                RequirePlan = false
            }, ct);

            if (!gateResult.Allowed)
            {
                throw new BizException(gateResult.Message, 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁 2：销售退货单来源与可退数量校验（<c>gate.sal_return_limit_and_source</c>）。
/// 有源退货必须关联原发货单（<c>sal_delivery</c>）并校验 <c>可退数量 = 原发货已执行数量 − 原发货已退数量 − 其他未执行退货单关联量</c>；
/// 无源退货（<c>no_source == true</c>）在 Audit/Execute 阶段需要 <c>lc:sal_return:action:audit_no_source</c> 权限或超管身份（否则 403）。
/// </summary>
public sealed class ReturnLimitAndSourceGate(
    IDbLockManager dbLockManager,
    IPermissionProvider permissionProvider,
    ICurrentUser? currentUser = null) : IDocumentGate
{
    public string Code => SalesGateCodes.ReturnLimitAndSource;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;

        if (doc.NoSource)
        {
            if (context.Stage is DocGateStage.Audit or DocGateStage.Execute && currentUser?.IsSuperAdmin != true)
            {
                var perms = context.UserId > 0
                    ? await permissionProvider.GetPermissionsAsync(context.UserId, context.TenantId, ct)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (!perms.Contains(SalesPermissions.ReturnAuditNoSource, StringComparer.OrdinalIgnoreCase))
                {
                    throw new BizException(
                        $"无源销售退货单审核需要独立权限 {SalesPermissions.ReturnAuditNoSource}",
                        403,
                        403);
                }
            }

            return;
        }

        var lineDeliveryRefs = new List<(DocumentLine Line, long DeliveryLineId)>(doc.Lines.Count);
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var explicitDeliveryLineId = SalesGateHelper.ReadLong(line.ExtraFields, "delivery_line_id");
            var sourceIsDelivery = string.Equals(line.SourcePage?.Trim(), SalesDocTypes.Delivery, StringComparison.OrdinalIgnoreCase)
                && line.SourceLineId is > 0;

            if (!string.IsNullOrWhiteSpace(line.SourcePage)
                && !string.Equals(line.SourcePage.Trim(), SalesDocTypes.Delivery, StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException($"第 {i + 1} 行销售退货单必须关联原销售发货单（{SalesDocTypes.Delivery}）", 422, 422);
            }

            var deliveryLineId = explicitDeliveryLineId is > 0
                ? explicitDeliveryLineId.Value
                : sourceIsDelivery
                    ? line.SourceLineId!.Value
                    : 0L;

            if (deliveryLineId <= 0)
            {
                // Save 阶段若未携带任何来源标识（如低代码通道创建无源退货单，Step 10 将自动标记 no_source = true），
                // 放行保存并在 Audit / Execute 阶段由无源权限或强制来源检查兜底拦截。
                if (context.Stage == DocGateStage.Save && line.SourceLineId is not > 0)
                {
                    continue;
                }

                throw new BizException($"第 {i + 1} 行销售退货单必须关联原销售发货单，无源退货请勾选无源标识", 422, 422);
            }

            lineDeliveryRefs.Add((line, deliveryLineId));
        }

        if (lineDeliveryRefs.Count == 0)
        {
            return;
        }

        var grouped = lineDeliveryRefs
            .GroupBy(x => x.DeliveryLineId)
            .OrderBy(g => g.Key)
            .ToList();

        var deliveryLineIds = grouped.Select(g => g.Key).ToList();
        await dbLockManager.LockRowsAsync(context.Db, SalesTables.DeliveryLine, deliveryLineIds, ct);

        var deliveryLines = (await context.Db.Queryable<WmsSalDeliveryLine>()
                .Where(l => deliveryLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var deliveryHeaderIds = deliveryLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
        var deliveryHeaders = deliveryHeaderIds.Count == 0
            ? new Dictionary<long, WmsSalDeliveryHeader>()
            : (await context.Db.Queryable<WmsSalDeliveryHeader>()
                    .Where(h => deliveryHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(h => h.Id);

        foreach (var grp in grouped)
        {
            var deliveryLineId = grp.Key;
            if (!deliveryLines.TryGetValue(deliveryLineId, out var deliveryLine)
                || !deliveryHeaders.TryGetValue(deliveryLine.HeaderId, out var deliveryHeader))
            {
                throw new BizException($"来源销售发货明细行 {deliveryLineId} 不存在或已删除", 422, 422);
            }

            if (deliveryHeader.DocStatus is not (DocStatuses.Audited or DocStatuses.Closed))
            {
                throw new BizException($"来源销售发货单「{deliveryHeader.DocNo}」尚未审核，不允许退货", 422, 422);
            }

            var returnable = deliveryLine.ExecutedQty - deliveryLine.ReturnedQty;

            var pendingRows = await context.Db.Queryable<WmsSalReturnLine, WmsSalReturnHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == context.TenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && h.DocStatus != DocStatuses.Closed
                              && l.ExecutedQty < l.Qty
                              && l.HeaderId != doc.Id
                              && (l.DeliveryLineId == deliveryLineId
                                  || (l.SourcePage == SalesDocTypes.Delivery && l.SourceLineId == deliveryLineId)))
                .Select((l, h) => new { l.Qty, l.ExecutedQty })
                .ToListAsync(ct);

            var pendingOccupied = pendingRows.Sum(r => Math.Max(0m, r.Qty - r.ExecutedQty));
            var effectiveReturnable = Math.Max(0m, returnable - pendingOccupied);
            var requested = grp.Sum(x => SalesGateHelper.ComputeRequestedLineQty(context, x.Line));

            if (requested > effectiveReturnable)
            {
                var matPrefix = await SalesGateHelper.FormatMaterialPrefixAsync(context.Db, deliveryLine.MaterialId, ct);
                throw new BizException(
                    $"{matPrefix}退货数量 {SalesGateHelper.FormatQty(requested)} 超出销售发货单「{deliveryHeader.DocNo}」可退数量 {SalesGateHelper.FormatQty(effectiveReturnable)}",
                    422,
                    422);
            }
        }
    }
}

/// <summary>
/// 门禁 3：销售退货单质量检验校验（<c>gate.sal_return_inspect</c>）。
/// 解析 <c>sales.return_inspect</c>（<c>Material/Partner/Global</c> 回退）或单头 <c>inspect_required == true</c>；
/// 需检时 <c>inspect_conclusion</c> 不能为 <c>pending</c> 且 <c>qualified_qty + unqualified_qty == qty</c>；
/// 当 <c>unqualified_qty &gt; 0</c> 且 <c>unqualified_mode == "defective_warehouse"</c> 时必须指定目标仓库与目标库位。
/// </summary>
public sealed class ReturnInspectGate(IParamResolver paramResolver) : IDocumentGate
{
    public string Code => SalesGateCodes.ReturnInspect;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var headerInspectRequired = SalesGateHelper.ReadBool(doc.ExtraFields, "inspect_required");

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;

            var paramInspectRequired = false;
            if (!headerInspectRequired)
            {
                var paramCtx = await SalesGateHelper.BuildParamContextAsync(
                    context.Db,
                    line.MaterialId,
                    doc.PartnerId,
                    line.WarehouseId ?? doc.WarehouseId,
                    ct);

                paramInspectRequired = await SalesGateHelper.ReadBoolParamAsync(
                    paramResolver,
                    context.ParamSnapshot,
                    SalesParamKeys.ReturnInspect,
                    paramCtx,
                    fallback: false,
                    ct);
            }

            var inspectRequired = headerInspectRequired || paramInspectRequired;
            var conclusion = SalesGateHelper.ReadString(line.ExtraFields, "inspect_conclusion");
            var unqualifiedMode = SalesGateHelper.ReadString(line.ExtraFields, "unqualified_mode")
                ?? SalesReturnUnqualifiedModes.Lock;

            if (inspectRequired)
            {
                if (string.IsNullOrWhiteSpace(conclusion)
                    || string.Equals(conclusion, SalesReturnInspectConclusions.Pending, StringComparison.OrdinalIgnoreCase)
                    || !SalesReturnInspectConclusions.Concluded.Contains(conclusion))
                {
                    throw new BizException($"第 {rowNo} 行退货需检验，检验结论不能为 pending（待检）", 422, 422);
                }

                if (line.QualifiedQty < 0m || line.UnqualifiedQty < 0m)
                {
                    throw new BizException($"第 {rowNo} 行合格数量与不合格数量不能为负数", 422, 422);
                }

                if (line.QualifiedQty + line.UnqualifiedQty != line.Qty)
                {
                    throw new BizException(
                        $"第 {rowNo} 行合格数量（{SalesGateHelper.FormatQty(line.QualifiedQty)}）与不合格数量（{SalesGateHelper.FormatQty(line.UnqualifiedQty)}）之和必须等于退货数量（{SalesGateHelper.FormatQty(line.Qty)}）",
                        422,
                        422);
                }
            }

            if (line.UnqualifiedQty > 0m)
            {
                if (string.Equals(unqualifiedMode, SalesReturnUnqualifiedModes.DefectiveWarehouse, StringComparison.OrdinalIgnoreCase))
                {
                    var toWhId = line.ToWarehouseId ?? doc.ToWarehouseId;
                    var toLocId = line.ToLocationId;
                    if (toWhId is not > 0 || toLocId is not > 0)
                    {
                        throw new BizException(
                            $"第 {rowNo} 行不合格处理方式为不良品仓时，必须指定目标仓库（to_warehouse_id）和目标库位（to_location_id）",
                            422,
                            422);
                    }
                }
                else if (!string.Equals(unqualifiedMode, SalesReturnUnqualifiedModes.Lock, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BizException($"第 {rowNo} 行不支持的不合格处理方式 '{unqualifiedMode}'", 422, 422);
                }
            }
        }
    }
}
