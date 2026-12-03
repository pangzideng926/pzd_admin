using System.Globalization;
using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Stocktake.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.Gates;

internal static class StocktakeFieldHelper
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

    public static bool ReadBool(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !TryGetValueIgnoreCase(dict, key, out var val) || val is null || val is DBNull)
        {
            return false;
        }

        return val switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var l) => l != 0,
            JsonElement { ValueKind: JsonValueKind.String } je =>
                string.Equals(je.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                || je.GetString()?.Trim() == "1",
            string s => string.Equals(s.Trim(), "true", StringComparison.OrdinalIgnoreCase) || s.Trim() == "1",
            _ => false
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

    public static async Task<long> ResolveAdjustStocktakeIdAsync(
        ISqlSugarClient db,
        DocumentAggregate doc,
        long tenantId,
        CancellationToken ct)
    {
        var fromExtra = ReadLong(doc.ExtraFields, "stocktake_id");
        if (fromExtra is > 0)
        {
            return fromExtra.Value;
        }

        long? diffDocId = ReadLong(doc.ExtraFields, "diff_doc_id");
        if (doc.Id > 0 && db.DbMaintenance.IsAnyTable(StocktakeTables.AdjustHeader, false))
        {
            var hdr = await db.Queryable<WmsStkAdjustHeader>()
                .Where(a => a.Id == doc.Id && a.TenantId == tenantId && !a.IsDeleted)
                .Select(a => new { a.StocktakeId, a.DiffDocId })
                .FirstAsync(ct);

            if (hdr?.StocktakeId is > 0)
            {
                return hdr.StocktakeId;
            }

            if (diffDocId is not > 0 && hdr?.DiffDocId is > 0)
            {
                diffDocId = hdr.DiffDocId.Value;
            }
        }

        if (diffDocId is not > 0)
        {
            diffDocId = doc.Lines
                .FirstOrDefault(l => string.Equals(l.SourcePage, StocktakeDocTypes.Diff, StringComparison.OrdinalIgnoreCase) && l.SourceId is > 0)
                ?.SourceId;
        }

        if (diffDocId is > 0 && db.DbMaintenance.IsAnyTable(StocktakeTables.DiffHeader, false))
        {
            var diffHdr = await db.Queryable<WmsStkDiffHeader>()
                .Where(d => d.Id == diffDocId.Value && d.TenantId == tenantId && !d.IsDeleted)
                .Select(d => new { d.StocktakeId })
                .FirstAsync(ct);

            if (diffHdr?.StocktakeId is > 0)
            {
                return diffHdr.StocktakeId;
            }
        }

        return 0;
    }

    public static List<long> ParseLocationIds(DocumentAggregate doc)
    {
        var ids = new HashSet<long>();
        var raw = ReadString(doc.ExtraFields, "location_ids_json");

        if (!string.IsNullOrWhiteSpace(raw))
        {
            if (raw.StartsWith('['))
            {
                try
                {
                    using var jdoc = JsonDocument.Parse(raw);
                    if (jdoc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in jdoc.RootElement.EnumerateArray())
                        {
                            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n) && n > 0)
                            {
                                ids.Add(n);
                            }
                            else if (el.ValueKind == JsonValueKind.String
                                     && long.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)
                                     && p > 0)
                            {
                                ids.Add(p);
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    throw new BizException("盘点库位列表 location_ids_json 格式无效", 422, 422);
                }
            }
            else
            {
                foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                    {
                        ids.Add(parsed);
                    }
                }
            }
        }

        if (ids.Count == 0)
        {
            foreach (var line in doc.Lines)
            {
                if (line.LocationId is > 0)
                {
                    ids.Add(line.LocationId.Value);
                }
            }
        }

        return ids.OrderBy(id => id).ToList();
    }

    public static async Task<decimal> ReadRecountThresholdAsync(
        IParamResolver paramResolver,
        IParamSnapshot? snapshot,
        long? warehouseId,
        CancellationToken ct)
    {
        var ctx = new ParamResolveContext(WarehouseId: warehouseId is > 0 ? warehouseId : null);
        try
        {
            var raw = snapshot is not null
                ? snapshot.GetRaw(StocktakeParamKeys.RecountThreshold, ctx)
                : await paramResolver.GetRawAsync(StocktakeParamKeys.RecountThreshold, ctx, ct);

            return decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var val)
                ? Math.Max(0m, val)
                : 0m;
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            return 0m;
        }
    }
}

/// <summary>
/// 门禁 1：盘点计划单校验（<c>gate.stk_plan_validate</c>）：
/// 校验盘点仓库必填且启用、<c>scope</c> 为 <c>full</c>/<c>partial</c>（抽盘时至少指定一个属于该仓库的有效库位），
/// 允许空行 Save/Audit，并拦截负数盘点数量。
/// </summary>
public sealed class StocktakePlanValidateGate : IDocumentGate
{
    public string Code => StocktakeGateCodes.PlanValidate;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.WarehouseId is not > 0)
        {
            throw new BizException("盘点计划单必须指定盘点仓库", 422, 422);
        }

        var warehouseId = doc.WarehouseId.Value;
        if (context.Db.DbMaintenance.IsAnyTable("md_warehouse", false))
        {
            var wh = await context.Db.Queryable<MdWarehouse>()
                .Where(w => w.Id == warehouseId)
                .FirstAsync(ct)
                ?? throw new BizException("盘点仓库不存在", 422, 422);

            if (wh.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"盘点仓库「{wh.Code}」已停用", 422, 422);
            }
        }

        var scopeRaw = StocktakeFieldHelper.ReadString(doc.ExtraFields, "scope");
        if (!StocktakeScopes.IsValid(scopeRaw))
        {
            throw new BizException("盘点范围 scope 必须为 full 或 partial", 422, 422);
        }

        var scope = StocktakeScopes.Normalize(scopeRaw);
        if (string.Equals(scope, StocktakeScopes.Partial, StringComparison.Ordinal))
        {
            var locationIds = StocktakeFieldHelper.ParseLocationIds(doc);
            if (locationIds.Count == 0)
            {
                throw new BizException("抽盘模式（partial）必须至少指定一个盘点库位", 422, 422);
            }

            if (context.Db.DbMaintenance.IsAnyTable("md_location", false))
            {
                var locations = (await context.Db.Queryable<MdLocation>()
                        .Where(l => locationIds.Contains(l.Id))
                        .ToListAsync(ct))
                    .ToDictionary(l => l.Id);

                foreach (var locId in locationIds)
                {
                    if (!locations.TryGetValue(locId, out var loc))
                    {
                        throw new BizException($"盘点库位 {locId} 不存在", 422, 422);
                    }

                    if (loc.Status != MasterDataStatus.Enabled)
                    {
                        throw new BizException($"盘点库位「{loc.Code}」已停用", 422, 422);
                    }

                    if (loc.WarehouseId != warehouseId)
                    {
                        throw new BizException($"盘点库位「{loc.Code}」不属于所选盘点仓库", 422, 422);
                    }
                }
            }
        }

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;

            if (line.WarehouseId is > 0 && line.WarehouseId.Value != warehouseId)
            {
                throw new BizException($"第 {rowNo} 行仓库必须与盘点计划单表头仓库一致", 422, 422);
            }

            var firstCount = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "first_count_qty");
            if (firstCount is < 0m)
            {
                throw new BizException($"第 {rowNo} 行初盘数量不能为负数", 422, 422);
            }

            var recount = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "recount_qty");
            if (recount is < 0m)
            {
                throw new BizException($"第 {rowNo} 行复盘数量不能为负数", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁 2：盘点差异单审批校验（<c>gate.stk_diff_audit_validate</c>）：
/// 1) 每一条差异行 <c>diff_reason</c> 去空白后长度必须 &gt;= 4 个字符；
/// 2) 超过参数 <c>stocktake.recount_threshold</c> 或标记 <c>recount_required</c> 的行必须已填写 <c>recount_qty</c>。
/// </summary>
public sealed class StocktakeDiffAuditValidateGate(
    IParamResolver paramResolver) : IDocumentGate
{
    public string Code => StocktakeGateCodes.DiffAuditValidate;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        if (doc.Lines.Count == 0)
        {
            throw new BizException("盘点差异单明细行不能为空", 422, 422);
        }

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;

            var diffReason = StocktakeFieldHelper.ReadString(line.ExtraFields, "diff_reason");
            if (string.IsNullOrWhiteSpace(diffReason) || diffReason.Trim().Length < 4)
            {
                throw new BizException($"第 {rowNo} 行盘点差异原因必填且至少 4 个字", 422, 422);
            }

            var bookQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "book_qty") ?? 0m;
            var firstCountQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "first_count_qty");
            var recountQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "recount_qty");
            if (recountQty is < 0m)
            {
                throw new BizException($"第 {rowNo} 行复盘数量不能为负数", 422, 422);
            }

            var diffQty = StocktakeFieldHelper.ReadDecimal(line.ExtraFields, "diff_qty")
                ?? ((recountQty ?? firstCountQty ?? bookQty) - bookQty);

            var threshold = await StocktakeFieldHelper.ReadRecountThresholdAsync(
                paramResolver,
                context.ParamSnapshot,
                line.WarehouseId ?? doc.WarehouseId,
                ct);

            var recountRequired = StocktakeFieldHelper.ReadBool(line.ExtraFields, "recount_required");
            if ((recountRequired || (threshold > 0m && Math.Abs(diffQty) > threshold)) && !recountQty.HasValue)
            {
                throw new BizException($"第 {rowNo} 行差异超过复盘阈值，必须完成复盘后才能审批", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁 3：盘点调整单校验（<c>gate.stk_adjust_validate</c>）：
/// 校验 <c>stocktake_id &gt; 0</c>、每行 <c>diff_type</c> 为 <c>gain</c>/<c>loss</c>、调整数量 <c>qty &gt; 0</c> 且指定仓库库位。
/// </summary>
public sealed class StocktakeAdjustValidateGate : IDocumentGate
{
    public string Code => StocktakeGateCodes.AdjustValidate;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        var stocktakeId = await StocktakeFieldHelper.ResolveAdjustStocktakeIdAsync(
            context.Db, doc, context.TenantId, ct);
        if (stocktakeId <= 0)
        {
            throw new BizException("盘点调整单必须关联有效的盘点计划单（stocktake_id）", 422, 422);
        }

        doc.ExtraFields["stocktake_id"] = stocktakeId;

        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var rowNo = i + 1;

            var diffType = StocktakeFieldHelper.ReadString(line.ExtraFields, "diff_type");
            if (!StocktakeDiffTypes.IsAdjustmentType(diffType))
            {
                throw new BizException($"第 {rowNo} 行差异类型必须为 gain 或 loss", 422, 422);
            }

            if (line.Qty <= 0m)
            {
                throw new BizException($"第 {rowNo} 行调整数量必须大于 0", 422, 422);
            }

            var whId = line.WarehouseId ?? doc.WarehouseId ?? 0;
            var locId = line.LocationId ?? 0;
            if (whId <= 0 || locId <= 0)
            {
                throw new BizException($"第 {rowNo} 行盘点调整必须指定仓库与库位", 422, 422);
            }
        }
    }
}
