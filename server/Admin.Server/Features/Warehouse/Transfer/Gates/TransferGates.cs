using System.Collections;
using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Transfer.Entities;
using Admin.Server.Features.Warehouse.Transfer.Extensions;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Transfer.Gates;

internal sealed record TransferConfirmLinePlan(
    DocumentLine Line,
    decimal ConfirmQty,
    decimal OutQty,
    decimal InQty,
    long? RequestedToLocationId);

internal static class TransferHelper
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
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var n) => n != 0,
            JsonElement { ValueKind: JsonValueKind.String } je => string.Equals(je.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || je.GetString()?.Trim() == "1",
            string s => string.Equals(s.Trim(), "true", StringComparison.OrdinalIgnoreCase) || s.Trim() == "1",
            _ => false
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

    public static Dictionary<long, decimal> ParseLineDecimalMap(
        IReadOnlyDictionary<string, object?>? payload,
        string key)
    {
        var result = new Dictionary<long, decimal>();
        if (payload is null || !TryGetValueIgnoreCase(payload, key, out var raw) || raw is null || raw is DBNull)
        {
            return result;
        }

        if (raw is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.String)
            {
                var json = je.GetString();
                if (!string.IsNullOrWhiteSpace(json))
                {
                    ParseJsonObjectDecimals(json!, result);
                }
                return result;
            }

            if (je.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in je.EnumerateObject())
                {
                    if (long.TryParse(prop.Name.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid)
                        && TryReadJsonDecimal(prop.Value, out var d))
                    {
                        result[lid] = d;
                    }
                }
                return result;
            }
        }

        if (raw is string rawStr)
        {
            if (!string.IsNullOrWhiteSpace(rawStr))
            {
                ParseJsonObjectDecimals(rawStr, result);
            }
            return result;
        }

        if (raw is IDictionary dict)
        {
            foreach (DictionaryEntry entry in dict)
            {
                var kStr = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (!long.TryParse(kStr?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid))
                {
                    continue;
                }

                if (TryConvertDecimal(entry.Value, out var d))
                {
                    result[lid] = d;
                }
            }
        }

        return result;
    }

    public static Dictionary<long, long> ParseLineLongMap(
        IReadOnlyDictionary<string, object?>? payload,
        string key)
    {
        var result = new Dictionary<long, long>();
        if (payload is null || !TryGetValueIgnoreCase(payload, key, out var raw) || raw is null || raw is DBNull)
        {
            return result;
        }

        if (raw is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.String)
            {
                var json = je.GetString();
                if (!string.IsNullOrWhiteSpace(json))
                {
                    ParseJsonObjectLongs(json!, result);
                }
                return result;
            }

            if (je.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in je.EnumerateObject())
                {
                    if (long.TryParse(prop.Name.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid)
                        && TryReadJsonLong(prop.Value, out var lv))
                    {
                        result[lid] = lv;
                    }
                }
                return result;
            }
        }

        if (raw is string rawStr)
        {
            if (!string.IsNullOrWhiteSpace(rawStr))
            {
                ParseJsonObjectLongs(rawStr, result);
            }
            return result;
        }

        if (raw is IDictionary dict)
        {
            foreach (DictionaryEntry entry in dict)
            {
                var kStr = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (!long.TryParse(kStr?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid))
                {
                    continue;
                }

                if (TryConvertLong(entry.Value, out var lv))
                {
                    result[lid] = lv;
                }
            }
        }

        return result;
    }

    public static List<TransferConfirmLinePlan> ResolveConfirmPlans(
        DocumentAggregate doc,
        long? requestLineId,
        decimal? requestQty,
        IReadOnlyDictionary<string, object?>? payload)
    {
        if (doc.Lines.Count == 0)
        {
            throw new BizException("调拨单明细行不能为空", 422, 422);
        }

        var lineQtys = ParseLineDecimalMap(payload, "lineQtys");
        var lineLocations = ParseLineLongMap(payload, "lineLocations");
        var headerToLocId = ReadLong(payload, "toLocationId") ?? ReadLong(payload, "to_location_id");

        var plans = new List<TransferConfirmLinePlan>();
        var linesById = doc.Lines.ToDictionary(l => l.Id);

        long? ResolveRequestedLoc(long lineId)
            => lineLocations.TryGetValue(lineId, out var locId) && locId > 0
                ? locId
                : (headerToLocId is > 0 ? headerToLocId : null);

        if (lineQtys.Count > 0)
        {
            foreach (var (lineId, qty) in lineQtys)
            {
                if (!linesById.TryGetValue(lineId, out var line))
                {
                    throw new BizException($"调拨明细行 {lineId} 不存在", 404, 404);
                }

                var (outQty, inQty) = EnsureLineDispatchedAndPending(line);
                if (qty <= 0m || inQty + qty > outQty)
                {
                    throw new BizException("调入数量不能超过调出数量", 422, 422);
                }

                plans.Add(new TransferConfirmLinePlan(line, qty, outQty, inQty, ResolveRequestedLoc(line.Id)));
            }

            return plans;
        }

        if (requestLineId is > 0)
        {
            if (!linesById.TryGetValue(requestLineId.Value, out var line))
            {
                throw new BizException($"目标明细行 {requestLineId.Value} 不存在", 404, 404);
            }

            var (outQty, inQty) = EnsureLineDispatchedAndPending(line);
            var effQty = requestQty ?? (outQty - inQty);
            if (effQty <= 0m || inQty + effQty > outQty)
            {
                throw new BizException("调入数量不能超过调出数量", 422, 422);
            }

            plans.Add(new TransferConfirmLinePlan(line, effQty, outQty, inQty, ResolveRequestedLoc(line.Id)));
            return plans;
        }

        if (requestQty.HasValue)
        {
            if (doc.Lines.Count != 1)
            {
                throw new BizException("多行调拨单按数量确认时必须指定明细行 ID 或传入 lineQtys", 422, 422);
            }

            var line = doc.Lines[0];
            var (outQty, inQty) = EnsureLineDispatchedAndPending(line);
            if (requestQty.Value <= 0m || inQty + requestQty.Value > outQty)
            {
                throw new BizException("调入数量不能超过调出数量", 422, 422);
            }

            plans.Add(new TransferConfirmLinePlan(line, requestQty.Value, outQty, inQty, ResolveRequestedLoc(line.Id)));
            return plans;
        }

        // 缺省按剩余在途量 out_qty - in_qty 全额确认
        foreach (var line in doc.Lines)
        {
            var outQty = ReadDecimal(line.ExtraFields, "out_qty") ?? 0m;
            var inQty = ReadDecimal(line.ExtraFields, "in_qty") ?? 0m;

            if (outQty <= 0m || line.InTransitId is not > 0)
            {
                throw new BizException($"第 {line.Sort} 行尚未完成调出过账，不能执行调入确认", 422, 422);
            }

            var remaining = outQty - inQty;
            if (remaining > 0m)
            {
                plans.Add(new TransferConfirmLinePlan(line, remaining, outQty, inQty, ResolveRequestedLoc(line.Id)));
            }
        }

        if (plans.Count == 0)
        {
            throw new BizException("调拨单已全部完成调入确认，无剩余在途数量", 422, 422);
        }

        return plans;
    }

    public static (decimal OutQty, decimal InQty) EnsureLineDispatchedAndPending(DocumentLine line)
    {
        var outQty = ReadDecimal(line.ExtraFields, "out_qty") ?? 0m;
        var inQty = ReadDecimal(line.ExtraFields, "in_qty") ?? 0m;

        if (outQty <= 0m || line.InTransitId is not > 0)
        {
            throw new BizException($"第 {line.Sort} 行尚未完成调出过账，不能执行调入确认", 422, 422);
        }

        if (inQty >= outQty)
        {
            throw new BizException($"第 {line.Sort} 行已完成全部调入，无剩余在途数量", 422, 422);
        }

        return (outQty, inQty);
    }

    public static bool HasShortageOrShortClose(
        IReadOnlyList<TransferConfirmLinePlan> plans,
        IReadOnlyDictionary<string, object?>? payload)
    {
        if (ReadBool(payload, "shortClose") || ReadBool(payload, "short_close"))
        {
            return true;
        }

        return plans.Any(p => p.InQty + p.ConfirmQty < p.OutQty);
    }

    public static string? ResolveShortReason(
        DocumentAggregate doc,
        IReadOnlyList<TransferConfirmLinePlan> plans,
        string? requestReason,
        string? requestOpinion,
        IReadOnlyDictionary<string, object?>? payload)
    {
        if (!string.IsNullOrWhiteSpace(requestReason))
        {
            return requestReason.Trim();
        }

        if (!string.IsNullOrWhiteSpace(requestOpinion))
        {
            return requestOpinion.Trim();
        }

        var payloadReason = ReadString(payload, "reason")
                            ?? ReadString(payload, "opinion")
                            ?? ReadString(payload, "shortReason")
                            ?? ReadString(payload, "short_reason");
        if (!string.IsNullOrWhiteSpace(payloadReason))
        {
            return payloadReason;
        }

        foreach (var plan in plans)
        {
            var lineShortReason = ReadString(plan.Line.ExtraFields, "short_reason");
            if (!string.IsNullOrWhiteSpace(lineShortReason))
            {
                return lineShortReason;
            }
        }

        return ReadString(doc.ExtraFields, "short_reason");
    }

    private static void ParseJsonObjectDecimals(string json, Dictionary<long, decimal> target)
    {
        try
        {
            using var jdoc = JsonDocument.Parse(json);
            if (jdoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in jdoc.RootElement.EnumerateObject())
            {
                if (long.TryParse(prop.Name.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid)
                    && TryReadJsonDecimal(prop.Value, out var d))
                {
                    target[lid] = d;
                }
            }
        }
        catch (JsonException)
        {
            throw new BizException("lineQtys 参数 JSON 格式无效", 400, 400);
        }
    }

    private static void ParseJsonObjectLongs(string json, Dictionary<long, long> target)
    {
        try
        {
            using var jdoc = JsonDocument.Parse(json);
            if (jdoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in jdoc.RootElement.EnumerateObject())
            {
                if (long.TryParse(prop.Name.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lid)
                    && TryReadJsonLong(prop.Value, out var lv))
                {
                    target[lid] = lv;
                }
            }
        }
        catch (JsonException)
        {
            throw new BizException("lineLocations 参数 JSON 格式无效", 400, 400);
        }
    }

    private static bool TryReadJsonDecimal(JsonElement el, out decimal value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out value))
        {
            return true;
        }

        if (el.ValueKind == JsonValueKind.String
            && decimal.TryParse(el.GetString()?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0m;
        return false;
    }

    private static bool TryReadJsonLong(JsonElement el, out long value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value))
        {
            return true;
        }

        if (el.ValueKind == JsonValueKind.String
            && long.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        value = 0L;
        return false;
    }

    private static bool TryConvertDecimal(object? val, out decimal value)
    {
        switch (val)
        {
            case decimal d:
                value = d;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case double dbl:
                value = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
                return true;
            case float flt:
                value = Convert.ToDecimal(flt, CultureInfo.InvariantCulture);
                return true;
            case JsonElement je:
                return TryReadJsonDecimal(je, out value);
            case string s when decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd):
                value = pd;
                return true;
            default:
                value = 0m;
                return false;
        }
    }

    private static bool TryConvertLong(object? val, out long value)
    {
        switch (val)
        {
            case long l:
                value = l;
                return true;
            case int i:
                value = i;
                return true;
            case decimal d when d == Math.Truncate(d):
                value = Convert.ToInt64(d);
                return true;
            case JsonElement je:
                return TryReadJsonLong(je, out value);
            case string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl):
                value = pl;
                return true;
            default:
                value = 0L;
                return false;
        }
    }
}

/// <summary>
/// 门禁 1：同仓移库必须指定来源与目标库位且不能相同（<c>gate.move_diff_location</c>）。
/// </summary>
public sealed class MoveDiffLocationGate : IDocumentGate
{
    public string Code => TransferGateCodes.MoveDiffLocation;

    public Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            if (line.LocationId is not > 0 || line.ToLocationId is not > 0)
            {
                throw new BizException($"第 {i + 1} 行同仓移库必须同时指定来源库位和目标库位", 422, 422);
            }

            if (line.LocationId.Value == line.ToLocationId.Value)
            {
                throw new BizException($"第 {i + 1} 行同仓移库的来源库位与目标库位不能相同", 422, 422);
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 门禁 2：仓间调拨调入确认门禁（<c>gate.trf_receiver_confirm</c>）：
/// 1) 校验已调出；
/// 2) 严格校验调入接收方身份（指定接收人时即使管理员非本人亦返回 403）；
/// 3) 校验调入数量与超调出；
/// 4) 校验少收差异原因。
/// </summary>
public sealed class TrfReceiverConfirmGate(
    IPermissionProvider permissionProvider,
    ICurrentUser? currentUser = null,
    TransferActionExecutionBridge? executionBridge = null) : IDocumentGate
{
    public string Code => TransferGateCodes.TrfReceiverConfirm;

    public async Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        var doc = context.Document;

        // 1. 校验调出状态 & 3. 解析并校验实收调入数量
        // 先校验接收人隔离再校验数量或先校验调出均可，按契约顺序：
        // (1) 校验已调出
        foreach (var line in doc.Lines)
        {
            var outQty = TransferHelper.ReadDecimal(line.ExtraFields, "out_qty") ?? 0m;
            if (outQty <= 0m || line.InTransitId is not > 0)
            {
                throw new BizException($"第 {line.Sort} 行尚未完成调出过账，不能执行调入确认", 422, 422);
            }
        }

        if (doc.Lines.All(l =>
            {
                var outQ = TransferHelper.ReadDecimal(l.ExtraFields, "out_qty") ?? 0m;
                var inQ = TransferHelper.ReadDecimal(l.ExtraFields, "in_qty") ?? 0m;
                return inQ >= outQ;
            }))
        {
            throw new BizException("调拨单已全部完成调入确认，无剩余在途数量", 422, 422);
        }

        // (2) 只有调入方能确认
        var actorId = currentUser?.UserId ?? context.UserId;
        var receiverUserId = TransferHelper.ReadLong(doc.ExtraFields, "receiver_user_id");
        if (receiverUserId is > 0)
        {
            if (actorId != receiverUserId.Value)
            {
                throw new BizException("仅指定的调入方可执行调入确认", 403, 403);
            }
        }
        else
        {
            var receiverRoleId = TransferHelper.ReadLong(doc.ExtraFields, "receiver_role_id");
            if (currentUser?.IsSuperAdmin != true && receiverRoleId is > 0)
            {
                var hasRole = actorId > 0 && await context.Db.Queryable<SysUserRole>()
                    .Where(ur => ur.TenantId == context.TenantId
                              && ur.UserId == actorId
                              && ur.RoleId == receiverRoleId.Value
                              && !ur.IsDeleted)
                    .AnyAsync(ct);

                var perms = actorId > 0
                    ? await permissionProvider.GetPermissionsAsync(actorId, context.TenantId, ct)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var hasConfirmPerm = perms.Contains(TransferPermissions.TransferConfirmIn, StringComparer.OrdinalIgnoreCase);

                if (!hasRole && !hasConfirmPerm)
                {
                    throw new BizException("仅指定的调入方角色或具备调入确认权限的用户可执行调入确认", 403, 403);
                }
            }
        }

        // (3) 解析实收调入数并校验不能超调出
        var reqLineId = TransferHelper.ReadLong(context.ActionPayload, "lineId");
        var reqQty = TransferHelper.ReadDecimal(context.ActionPayload, "qty");
        var plans = TransferHelper.ResolveConfirmPlans(doc, reqLineId, reqQty, context.ActionPayload);
        executionBridge?.SetPendingExecutePlan(doc.Id, plans);

        // (4) 若存在少收或标记短收完结，校验原因非空
        if (TransferHelper.HasShortageOrShortClose(plans, context.ActionPayload))
        {
            var shortReason = TransferHelper.ResolveShortReason(
                doc,
                plans,
                requestReason: null,
                requestOpinion: null,
                context.ActionPayload);

            // 若 Reason/Opinion 是通过 DocumentActionRequest 顶层传入（非 ActionPayload），则交由同一事务内的 TransferLifecycleExtension.BeforeActionAsync 终检
            var hasLifecycleExtension = context.Action == DocAction.Execute
                && context.Definition.Extensions.Contains(TransferExtensionCodes.TransferLifecycle, StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(shortReason) && !hasLifecycleExtension)
            {
                throw new BizException("调入差异（少收）必须说明原因", 422, 422);
            }
        }
    }
}

/// <summary>
/// 门禁 3：调拨单已有调入确认记录时禁止反审核撤销调出（<c>gate.trf_unaudit_guard</c>）。
/// </summary>
public sealed class TrfUnauditGuardGate : IDocumentGate
{
    public string Code => TransferGateCodes.TrfUnauditGuard;

    public Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default)
    {
        foreach (var line in context.Document.Lines)
        {
            var inQty = TransferHelper.ReadDecimal(line.ExtraFields, "in_qty") ?? 0m;
            if (inQty > 0m || line.ExecutedQty > 0m)
            {
                throw new BizException("调拨单已有调入确认记录，禁止反审核撤销调出", 422, 422);
            }
        }

        return Task.CompletedTask;
    }
}
