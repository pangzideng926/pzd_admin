using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转执行进度计算与自动关闭 / 自动重新打开引擎（Spec §7.12）：
/// - 明细行进度：0 未执行 / 1 部分执行 / 2 已执行（支持 <c>basic.progress.done</c> JSON Logic，默认 <c>done &gt;= plan</c> 且 <c>plan &lt;= 0</c> 视为 0）；
/// - 单头进度汇总：全 2 为 2，全 0 为 0，其余为 1；
/// - 全部行达到 2 时自动关闭（<c>doc_status = 3</c>）；冲回后任意行低于 2 且当前为已关闭时自动重新打开（<c>doc_status = 2</c> 或 0）。
/// </summary>
public sealed class TransitionProgressCalculator(
    ISqlSugarClient db,
    ILowCodeRuleEngine ruleEngine,
    ISystemPageSourceRegistry? systemSourceRegistry = null)
{
    public async Task RecalculateAndSyncAsync(
        string pageCode,
        long recordId,
        long tenantId,
        long userId,
        bool allowAutoClose,
        bool allowAutoReopen,
        CancellationToken ct = default)
    {
        var loaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, pageCode, ct);
        if (loaded is null)
            return;

        var (_, config) = loaded.Value;
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var rawHeader = await TransitionMetadataHelper.LoadRawHeaderAsync(db, config, recordId, tenantId, systemSourceRegistry);
        if (rawHeader is null)
            return;

        var typedHeader = TransitionMetadataHelper.ReadTypedHeaderValues(config, rawHeader, systemSourceRegistry);
        var now = DateTime.UtcNow;

        var editDetails = (config.Details ?? [])
            .Where(d => !string.Equals(d.Kind, "record", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var allLineProgresses = new List<int>();

        foreach (var detail in editDetails)
        {
            var detailSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
            var rawRows = await TransitionMetadataHelper.LoadRawDetailsAsync(db, config, detail.Code, recordId, tenantId, systemSourceRegistry);
            var hasDetailProgressCol = !detailSchema.IsSystemStorage || HasColumn(detailSchema.PhysicalTable, "progress");

            foreach (var rawRow in rawRows)
            {
                var lineId = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture);
                var typedRow = TransitionMetadataHelper.ReadTypedDetailValues(config, detail.Code, rawRow, systemSourceRegistry);
                var lineProgress = ComputeRowProgress(config, detail.Fields ?? [], typedHeader, typedRow);
                allLineProgresses.Add(lineProgress);

                if (hasDetailProgressCol)
                {
                    var oldProgress = rawRow.TryGetValue("progress", out var op) && op is not null and not DBNull
                        ? Convert.ToInt32(op, CultureInfo.InvariantCulture)
                        : 0;
                    if (oldProgress != lineProgress)
                    {
                        await db.Ado.ExecuteCommandAsync(
                            $"UPDATE {LowCodeTableSchemaHelper.QuoteIdent(detailSchema.PhysicalTable)} " +
                            "SET \"progress\" = @progress, \"updated_by\" = @userId, \"updated_at\" = @now " +
                            "WHERE \"id\" = @lineId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
                            new[]
                            {
                                new SugarParameter("@progress", lineProgress),
                                new SugarParameter("@userId", userId),
                                new SugarParameter("@now", now),
                                new SugarParameter("@lineId", lineId),
                                new SugarParameter("@tenantId", tenantId)
                            });
                    }
                }
            }
        }

        int headerProgress;
        if (allLineProgresses.Count > 0)
        {
            if (allLineProgresses.All(p => p == 2))
                headerProgress = 2;
            else if (allLineProgresses.All(p => p == 0))
                headerProgress = 0;
            else
                headerProgress = 1;
        }
        else
        {
            headerProgress = ComputeRowProgress(config, config.Header?.Fields ?? [], typedHeader, typedHeader);
        }

        var hasHeaderProgressCol = !headerSchema.IsSystemStorage || HasColumn(headerSchema.PhysicalTable, "progress");
        var hasDocStatus = LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource);
        var currentDocStatus = rawHeader.TryGetValue("doc_status", out var dsObj) && dsObj is not null and not DBNull
            ? Convert.ToInt32(dsObj, CultureInfo.InvariantCulture)
            : 0;

        var setClauses = new List<string>();
        var pars = new List<SugarParameter>
        {
            new("@userId", userId),
            new("@now", now),
            new("@id", recordId),
            new("@tenantId", tenantId)
        };

        if (hasHeaderProgressCol)
        {
            setClauses.Add("\"progress\" = @progress");
            pars.Add(new SugarParameter("@progress", headerProgress));
        }

        if (hasDocStatus)
        {
            if (allowAutoClose && headerProgress == 2 && currentDocStatus == (int)DocStatus.Audited)
            {
                setClauses.Add("\"doc_status\" = 3");
                if (!headerSchema.IsSystemStorage || HasColumn(headerSchema.PhysicalTable, "closed_by"))
                {
                    setClauses.Add("\"closed_by\" = @userId");
                }
                if (!headerSchema.IsSystemStorage || HasColumn(headerSchema.PhysicalTable, "closed_at"))
                {
                    setClauses.Add("\"closed_at\" = @now");
                }
            }
            else if (allowAutoReopen && headerProgress < 2 && currentDocStatus == (int)DocStatus.Closed)
            {
                var reopenStatus = LowCodeTableSchemaHelper.IsAuditEnabled(config)
                    ? (int)DocStatus.Audited
                    : (int)DocStatus.Draft;
                setClauses.Add($"\"doc_status\" = {reopenStatus}");
                if (!headerSchema.IsSystemStorage || HasColumn(headerSchema.PhysicalTable, "closed_by"))
                {
                    setClauses.Add("\"closed_by\" = NULL");
                }
                if (!headerSchema.IsSystemStorage || HasColumn(headerSchema.PhysicalTable, "closed_at"))
                {
                    setClauses.Add("\"closed_at\" = NULL");
                }
            }
        }

        if (setClauses.Count == 0)
            return;

        setClauses.Add("\"updated_by\" = @userId");
        setClauses.Add("\"updated_at\" = @now");

        await db.Ado.ExecuteCommandAsync(
            $"UPDATE {LowCodeTableSchemaHelper.QuoteIdent(headerSchema.PhysicalTable)} " +
            $"SET {string.Join(", ", setClauses)} " +
            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            pars.ToArray());
    }

    public int ComputeRowProgress(
        PageConfig config,
        IReadOnlyList<FieldConfig> fields,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, object?> rowValues)
    {
        var hasPlanSlot = fields.Any(f => string.Equals(f.Slot, "plan", StringComparison.OrdinalIgnoreCase));
        var planVal = TransitionMetadataHelper.ReadSlotOrFieldDecimal(rowValues, fields, "plan");
        var doneVal = TransitionMetadataHelper.ReadSlotOrFieldDecimal(rowValues, fields, "done");

        // 计划数量为空或 <= 0 时视为 0（未执行）
        if (hasPlanSlot && planVal <= 0m)
            return 0;

        if (config.Basic?.Progress?.Done is { } doneRule
            && doneRule.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            var evalNode = BuildProgressEvalNode(fields, headerValues, rowValues, planVal, doneVal);
            if (ruleEngine.EvaluateCondition(doneRule, evalNode))
            {
                return 2;
            }

            var anyExecuted = doneVal > 0m || HasPositiveExecutionSlots(fields, rowValues);
            return anyExecuted ? 1 : 0;
        }

        if (planVal <= 0m)
            return 0;

        if (doneVal >= planVal)
            return 2;

        return doneVal > 0m ? 1 : 0;
    }

    private static bool HasPositiveExecutionSlots(IReadOnlyList<FieldConfig> fields, IReadOnlyDictionary<string, object?> rowValues)
    {
        foreach (var f in fields)
        {
            if (f.Slot is "done" or "ok" or "ng" or "scrap" or "returned")
            {
                if (TransitionMetadataHelper.ReadDecimal(rowValues, f.Code) > 0m)
                    return true;
            }
        }
        return false;
    }

    private static JsonNode BuildProgressEvalNode(
        IReadOnlyList<FieldConfig> fields,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, object?> rowValues,
        decimal planVal,
        decimal doneVal)
    {
        var rowObj = TransitionMetadataHelper.ToJsonObject(rowValues);
        var root = TransitionMetadataHelper.ToJsonObject(rowValues);
        root["row"] = rowObj;
        root["head"] = TransitionMetadataHelper.ToJsonObject(headerValues);

        if (!root.ContainsKey("plan"))
            root["plan"] = JsonValue.Create(planVal);
        if (!root.ContainsKey("done"))
            root["done"] = JsonValue.Create(doneVal);

        foreach (var slot in new[] { "ok", "ng", "scrap", "returned" })
        {
            if (!root.ContainsKey(slot) && fields.Any(f => string.Equals(f.Slot, slot, StringComparison.OrdinalIgnoreCase)))
            {
                root[slot] = JsonValue.Create(TransitionMetadataHelper.ReadSlotOrFieldDecimal(rowValues, fields, slot));
            }
        }

        return root;
    }

    private bool HasColumn(string physicalTable, string columnName)
        => db.DbMaintenance.IsAnyColumn(physicalTable, columnName, false);
}
