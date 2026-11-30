using System.Globalization;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.OtherScrap.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.OtherScrap.Gates;

internal static class OtherScrapHelper
{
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
                .Select(m => new { m.Id, m.CategoryId })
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

            var normalized = raw.Trim();
            return string.Equals(normalized, "1", StringComparison.Ordinal)
                   || string.Equals(normalized, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return fallback;
        }
    }
}

/// <summary>
/// 门禁：其他出入库来源申请行上限校验（<c>gate.oth_apply_limit</c>）。
/// 有 <c>source_line_id</c> 时校验累计已执行 + 其他未执行单据关联量 + 本次 &lt;= 申请行数量（除非 <c>doc.allow_over_issue == true</c>），否则 422；
/// 无来源申请允许直接办理（申请不是必经）。
/// </summary>
public sealed class OthApplyLimitGate(
    IDbLockManager dbLockManager,
    IParamResolver paramResolver) : IDocumentGate
{
    public string Code => OtherScrapGateCodes.OthApplyLimit;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var isInbound = string.Equals(doc.DocType, OtherScrapDocTypes.OthIn, StringComparison.OrdinalIgnoreCase);
        var isOutbound = string.Equals(doc.DocType, OtherScrapDocTypes.OthOut, StringComparison.OrdinalIgnoreCase);
        if ((!isInbound && !isOutbound) || doc.NoSource)
        {
            return;
        }

        var expectedApplyType = isInbound ? OtherScrapDocTypes.OthInApply : OtherScrapDocTypes.OthOutApply;
        var sourcedLines = doc.Lines
            .Where(l => l.SourceLineId is > 0
                     && (string.IsNullOrWhiteSpace(l.SourcePage)
                         || string.Equals(l.SourcePage.Trim(), expectedApplyType, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (sourcedLines.Count == 0)
        {
            return;
        }

        var groups = sourcedLines
            .GroupBy(l => l.SourceLineId!.Value)
            .OrderBy(g => g.Key)
            .ToList();

        var applyLineIds = groups.Select(g => g.Key).ToList();

        if (isInbound)
        {
            await ValidateLimitAsync<WmsOthInApplyLine, WmsOthInApplyHeader, WmsOthInLine, WmsOthInHeader>(
                context,
                OtherScrapTables.OthInApplyLine,
                expectedApplyType,
                applyLineIds,
                groups,
                ct);
        }
        else
        {
            await ValidateLimitAsync<WmsOthOutApplyLine, WmsOthOutApplyHeader, WmsOthOutLine, WmsOthOutHeader>(
                context,
                OtherScrapTables.OthOutApplyLine,
                expectedApplyType,
                applyLineIds,
                groups,
                ct);
        }
    }

    private async Task ValidateLimitAsync<TApplyLine, TApplyHeader, TExecLine, TExecHeader>(
        DocumentGateContext context,
        string applyLineTable,
        string expectedApplyType,
        List<long> applyLineIds,
        List<IGrouping<long, DocumentLine>> groups,
        CancellationToken ct)
        where TApplyLine : WmsDocumentLineBase, new()
        where TApplyHeader : WmsDocumentHeaderBase, new()
        where TExecLine : WmsDocumentLineBase, new()
        where TExecHeader : WmsDocumentHeaderBase, new()
    {
        var db = context.Db;
        var doc = context.Document;

        await dbLockManager.LockRowsAsync(db, applyLineTable, applyLineIds, ct);

        var applyLines = (await db.Queryable<TApplyLine>()
                .Where(l => applyLineIds.Contains(l.Id) && l.TenantId == context.TenantId && !l.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        var applyHeaderIds = applyLines.Values.Select(l => l.HeaderId).Distinct().OrderBy(id => id).ToList();
        var applyHeaders = applyHeaderIds.Count == 0
            ? new Dictionary<long, TApplyHeader>()
            : (await db.Queryable<TApplyHeader>()
                    .Where(h => applyHeaderIds.Contains(h.Id) && h.TenantId == context.TenantId && !h.IsDeleted)
                    .ToListAsync(ct))
                .ToDictionary(h => h.Id);

        foreach (var grp in groups)
        {
            if (!applyLines.TryGetValue(grp.Key, out var applyLine)
                || !applyHeaders.TryGetValue(applyLine.HeaderId, out var applyHeader))
            {
                throw new BizException($"来源申请单明细行 {grp.Key} 不存在或已删除", 422, 422);
            }

            if (applyHeader.DocStatus == DocStatuses.Closed)
            {
                throw new BizException($"来源申请单「{applyHeader.DocNo}」已关闭，不允许继续办理", 422, 422);
            }
            if (applyHeader.DocStatus != DocStatuses.Audited)
            {
                throw new BizException($"来源申请单「{applyHeader.DocNo}」尚未审核，不允许办理", 422, 422);
            }

            var paramCtx = await OtherScrapHelper.BuildParamContextAsync(
                db,
                applyLine.MaterialId,
                doc.PartnerId,
                applyLine.WarehouseId ?? applyHeader.WarehouseId,
                ct);

            var allowOverIssue = await OtherScrapHelper.ReadBoolParamAsync(
                paramResolver,
                context.ParamSnapshot,
                OtherScrapParamKeys.DocAllowOverIssue,
                paramCtx,
                false,
                ct);

            if (allowOverIssue)
            {
                continue;
            }

            var pendingRows = await db.Queryable<TExecLine, TExecHeader>((l, h) => l.HeaderId == h.Id)
                .Where((l, h) => l.TenantId == context.TenantId
                              && !l.IsDeleted
                              && !h.IsDeleted
                              && h.DocStatus != DocStatuses.Closed
                              && l.HeaderId != doc.Id
                              && l.SourceLineId == applyLine.Id
                              && (l.SourcePage == null || l.SourcePage == "" || l.SourcePage == expectedApplyType)
                              && l.ExecutedQty < l.Qty)
                .Select((l, h) => new { l.Qty, l.ExecutedQty })
                .ToListAsync(ct);

            var otherPending = pendingRows.Sum(r => Math.Max(0m, r.Qty - r.ExecutedQty));
            var currentRequested = grp.Sum(l => Math.Max(0m, l.Qty - l.ExecutedQty));
            var totalPlanned = applyLine.ExecutedQty + otherPending + currentRequested;

            if (totalPlanned > applyLine.Qty)
            {
                var remaining = Math.Max(0m, applyLine.Qty - applyLine.ExecutedQty - otherPending);
                throw new BizException(
                    $"超出申请单「{applyHeader.DocNo}」允许执行数量，当前剩余可执行 {OtherScrapHelper.FormatQty(remaining)}，本次请求 {OtherScrapHelper.FormatQty(currentRequested)}",
                    422,
                    422);
            }
        }
    }
}

/// <summary>
/// 门禁：报废单字段与处置目标仓位校验（<c>gate.scrap_validate</c>）。
/// </summary>
public sealed class ScrapValidateGate : IDocumentGate
{
    public string Code => OtherScrapGateCodes.ScrapValidate;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;

        var scrapType = OtherScrapHelper.ReadString(doc.ExtraFields, "scrap_type");
        if (!ScrapTypes.IsValid(scrapType))
        {
            throw new BizException(
                "报废类型（scrap_type）必填，且必须为 quality_defect / expired / damaged / obsolete / other",
                422,
                422);
        }

        var disposalMode = OtherScrapHelper.ReadString(doc.ExtraFields, "disposal_mode");
        if (!ScrapDisposalModes.IsValid(disposalMode))
        {
            throw new BizException(
                "报废处置方式（disposal_mode）必填，且必须为 scrap_out 或 scrap_transfer_in",
                422,
                422);
        }

        var headerReason = OtherScrapHelper.ReadString(doc.ExtraFields, "scrap_reason");
        if (string.IsNullOrWhiteSpace(headerReason)
            && doc.Lines.Any(l => string.IsNullOrWhiteSpace(OtherScrapHelper.ReadString(l.ExtraFields, "scrap_reason"))))
        {
            throw new BizException("报废原因（scrap_reason）不能为空", 422, 422);
        }

        var normMode = ScrapDisposalModes.Normalize(disposalMode);
        if (!string.Equals(normMode, ScrapDisposalModes.ScrapTransferIn, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var headerToLocId = OtherScrapHelper.ReadLong(doc.ExtraFields, "to_location_id");
        var targetPairs = new List<(int RowNo, long? FromWhId, long? FromLocId, long ToWhId, long ToLocId)>(doc.Lines.Count);
        var toWhIds = new HashSet<long>();
        var toLocIds = new HashSet<long>();

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var toWhId = line.ToWarehouseId ?? doc.ToWarehouseId;
            var toLocId = line.ToLocationId ?? headerToLocId;

            if (toWhId is not > 0 || toLocId is not > 0)
            {
                throw new BizException(
                    $"第 {i + 1} 行报废转废仓（scrap_transfer_in）必须指定有效的目标仓库（to_warehouse_id）与目标库位（to_location_id）",
                    422,
                    422);
            }

            targetPairs.Add((i + 1, line.WarehouseId ?? doc.WarehouseId, line.LocationId, toWhId.Value, toLocId.Value));
            toWhIds.Add(toWhId.Value);
            toLocIds.Add(toLocId.Value);
        }

        var whMap = (await context.Db.Queryable<MdWarehouse>()
                .Where(w => toWhIds.Contains(w.Id) && !w.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(w => w.Id);

        var locMap = (await context.Db.Queryable<MdLocation>()
                .Where(l => toLocIds.Contains(l.Id) && !l.IsDeleted)
                .ToListAsync(ct))
            .ToDictionary(l => l.Id);

        foreach (var (rowNo, fromWhId, fromLocId, toWhId, toLocId) in targetPairs)
        {
            if (!whMap.TryGetValue(toWhId, out var wh))
            {
                throw new BizException($"第 {rowNo} 行目标仓库（ID: {toWhId}）不存在", 422, 422);
            }
            if (wh.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"第 {rowNo} 行目标仓库「{wh.Code}」已停用", 422, 422);
            }

            if (!locMap.TryGetValue(toLocId, out var loc))
            {
                throw new BizException($"第 {rowNo} 行目标库位（ID: {toLocId}）不存在", 422, 422);
            }
            if (loc.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"第 {rowNo} 行目标库位「{loc.Code}」已停用", 422, 422);
            }
            if (loc.WarehouseId != toWhId)
            {
                throw new BizException($"第 {rowNo} 行目标库位「{loc.Code}」不属于目标仓库「{wh.Code}」", 422, 422);
            }

            if (fromWhId == toWhId && fromLocId == toLocId)
            {
                throw new BizException($"第 {rowNo} 行报废转入目标仓位不能与来源仓位相同", 422, 422);
            }
        }
    }
}
