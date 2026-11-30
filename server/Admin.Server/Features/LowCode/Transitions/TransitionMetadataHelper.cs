using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转共享元数据、物理表读写、条件求值与字段映射装配辅助类。
/// </summary>
internal static class TransitionMetadataHelper
{
    public static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<(LcPage Page, PageConfig Config)?> TryLoadPublishedPageAsync(
        ISqlSugarClient db,
        string pageCode,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pageCode) || !PageConfigValidator.IsValidCode(pageCode.Trim()))
            return null;

        var code = pageCode.Trim();
        var page = await db.Queryable<LcPage>()
            .Where(p => p.Code == code && !p.IsDeleted && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .FirstAsync(ct);

        if (page is null)
            return null;

        var ver = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion && !v.IsDeleted)
            .FirstAsync(ct);

        var json = !string.IsNullOrWhiteSpace(ver?.ConfigJson) ? ver.ConfigJson : page.DraftJson;
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            var cfg = JsonSerializer.Deserialize<PageConfig>(json, JsonOptions);
            return cfg is null ? null : (page, cfg);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<List<TransitionRuleConfig>> LoadEnabledRulesAsync(
        ISqlSugarClient db,
        CancellationToken ct)
    {
        var entities = await db.Queryable<LcTransition>()
            .Where(t => t.Enabled && !t.IsDeleted)
            .OrderBy(t => t.Sort)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        var rules = new List<TransitionRuleConfig>(entities.Count);
        foreach (var entity in entities)
        {
            var parsed = TryDeserializeRule(entity);
            if (parsed is not null)
            {
                rules.Add(parsed);
            }
        }
        return rules;
    }

    public static TransitionRuleConfig? TryDeserializeRule(LcTransition entity)
    {
        if (string.IsNullOrWhiteSpace(entity.ConfigJson))
            return null;

        try
        {
            var parsed = JsonSerializer.Deserialize<TransitionRuleConfig>(entity.ConfigJson, JsonOptions);
            if (parsed is not null)
            {
                parsed.Enabled = entity.Enabled;
            }
            return parsed;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<HashSet<string>> LoadWritebackProtectedPathsAsync(
        ISqlSugarClient db,
        string pageCode,
        CancellationToken ct)
    {
        var rules = await LoadEnabledRulesAsync(db, ct);
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in rules)
        {
            foreach (var wb in rule.Writebacks ?? [])
            {
                if (!string.Equals(wb.Page?.Trim(), pageCode, StringComparison.OrdinalIgnoreCase))
                    continue;

                var field = wb.Field?.Trim();
                if (string.IsNullOrWhiteSpace(field))
                    continue;

                if (string.Equals(wb.Detail?.Trim(), "header", StringComparison.OrdinalIgnoreCase))
                {
                    protectedPaths.Add($"header.{field}");
                }
                else if (!string.IsNullOrWhiteSpace(wb.Detail))
                {
                    protectedPaths.Add($"details.{wb.Detail.Trim()}.{field}");
                }
            }
        }

        return protectedPaths;
    }

    public static IReadOnlyList<FieldConfig> GetEndpointFields(PageConfig config, string detailCode)
    {
        if (string.Equals(detailCode, "header", StringComparison.OrdinalIgnoreCase))
            return config.Header?.Fields ?? [];

        return (config.Details ?? [])
            .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.OrdinalIgnoreCase))
            ?.Fields ?? [];
    }

    public static async Task<Dictionary<string, object?>?> LoadRawHeaderAsync(
        ISqlSugarClient db,
        PageConfig config,
        long recordId,
        long tenantId,
        ISystemPageSourceRegistry? systemSourceRegistry)
    {
        var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var table = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {LowCodeTableSchemaHelper.QuoteIdent(schema.PhysicalTable)} WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[] { new SugarParameter("@id", recordId), new SugarParameter("@tenantId", tenantId) });

        return table.Rows.Count == 0 ? null : DataRowToDictionary(table.Rows[0]);
    }

    public static async Task<List<Dictionary<string, object?>>> LoadRawDetailsAsync(
        ISqlSugarClient db,
        PageConfig config,
        string detailCode,
        long headerId,
        long tenantId,
        ISystemPageSourceRegistry? systemSourceRegistry)
    {
        var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detailCode, config, systemSourceRegistry);
        var table = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {LowCodeTableSchemaHelper.QuoteIdent(schema.PhysicalTable)} " +
            "WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 " +
            "ORDER BY \"sort\" ASC, \"id\" ASC",
            new[] { new SugarParameter("@headerId", headerId), new SugarParameter("@tenantId", tenantId) });

        var list = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            list.Add(DataRowToDictionary(row));
        }
        return list;
    }

    public static async Task<Dictionary<string, object?>?> LoadRawDetailRowAsync(
        ISqlSugarClient db,
        PageConfig config,
        string detailCode,
        long lineId,
        long tenantId,
        ISystemPageSourceRegistry? systemSourceRegistry)
    {
        var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detailCode, config, systemSourceRegistry);
        var table = await db.Ado.GetDataTableAsync(
            $"SELECT * FROM {LowCodeTableSchemaHelper.QuoteIdent(schema.PhysicalTable)} " +
            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0",
            new[] { new SugarParameter("@id", lineId), new SugarParameter("@tenantId", tenantId) });

        return table.Rows.Count == 0 ? null : DataRowToDictionary(table.Rows[0]);
    }

    public static Dictionary<string, object?> ReadTypedHeaderValues(
        PageConfig config,
        IReadOnlyDictionary<string, object?> rawHeader,
        ISystemPageSourceRegistry? systemSourceRegistry)
    {
        var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(config.Basic.Code, config, systemSourceRegistry);
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var f in config.Header?.Fields ?? [])
        {
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, schema.IsSystemStorage, schema.SystemFieldCodes);
            rawHeader.TryGetValue(physCol, out var cell);
            dict[f.Code] = ReadFieldCell(cell, f);
        }

        foreach (var sf in config.StatusFields ?? [])
        {
            if (dict.ContainsKey(sf.Code))
                continue;

            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, schema.IsSystemStorage, schema.SystemFieldCodes);
            rawHeader.TryGetValue(physCol, out var cell);
            dict[sf.Code] = cell is null or DBNull ? sf.Initial : Convert.ToString(cell, CultureInfo.InvariantCulture);
        }

        if (rawHeader.TryGetValue("doc_status", out var ds) && ds is not null and not DBNull)
            dict["doc_status"] = Convert.ToInt32(ds, CultureInfo.InvariantCulture);
        if (rawHeader.TryGetValue("progress", out var pr) && pr is not null and not DBNull)
            dict["progress"] = Convert.ToInt32(pr, CultureInfo.InvariantCulture);
        if (rawHeader.TryGetValue("no_source", out var ns) && ns is not null and not DBNull)
            dict["no_source"] = Convert.ToInt64(ns, CultureInfo.InvariantCulture) != 0;

        return dict;
    }

    public static Dictionary<string, object?> ReadTypedDetailValues(
        PageConfig config,
        string detailCode,
        IReadOnlyDictionary<string, object?> rawRow,
        ISystemPageSourceRegistry? systemSourceRegistry)
    {
        var detail = (config.Details ?? []).FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.OrdinalIgnoreCase));
        if (detail is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(config.Basic.Code, detail.Code, config, systemSourceRegistry);
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var f in detail.Fields ?? [])
        {
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, schema.IsSystemStorage, schema.SystemFieldCodes);
            rawRow.TryGetValue(physCol, out var cell);
            dict[f.Code] = ReadFieldCell(cell, f);
        }

        if (rawRow.TryGetValue("id", out var idVal) && idVal is not null and not DBNull)
            dict["id"] = Convert.ToInt64(idVal, CultureInfo.InvariantCulture);
        if (rawRow.TryGetValue("progress", out var prVal) && prVal is not null and not DBNull)
            dict["progress"] = Convert.ToInt32(prVal, CultureInfo.InvariantCulture);

        return dict;
    }

    public static string ResolveDocNo(PageConfig config, IReadOnlyDictionary<string, object?> typedHeader, long recordId)
    {
        var serialField = (config.Header?.Fields ?? []).FirstOrDefault(LowCodeRuntimeValidator.IsSerialField)
            ?? (config.Header?.Fields ?? []).FirstOrDefault(f =>
                f.Code.EndsWith("_no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.Code, "code", StringComparison.OrdinalIgnoreCase));

        if (serialField is not null && typedHeader.TryGetValue(serialField.Code, out var val) && val is not null)
        {
            var str = Convert.ToString(val, CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(str))
                return str;
        }

        return $"{config.Basic.Code}#{recordId}";
    }

    public static decimal ReadSlotOrFieldDecimal(
        IReadOnlyDictionary<string, object?> row,
        IReadOnlyList<FieldConfig>? fields,
        string slotOrFieldCode)
    {
        if (string.IsNullOrWhiteSpace(slotOrFieldCode))
            return 0m;

        var key = slotOrFieldCode.Trim();
        if (fields is { Count: > 0 })
        {
            var byCode = fields.FirstOrDefault(f => string.Equals(f.Code, key, StringComparison.OrdinalIgnoreCase));
            if (byCode is not null)
            {
                return ReadDecimal(row, byCode.Code);
            }

            var slotFields = fields.Where(f => string.Equals(f.Slot, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (slotFields.Count > 0)
            {
                return slotFields.Sum(f => ReadDecimal(row, f.Code));
            }
        }

        return ReadDecimal(row, key);
    }

    public static object? ReadSlotOrFieldValue(
        IReadOnlyDictionary<string, object?> row,
        IReadOnlyList<FieldConfig>? fields,
        string slotOrFieldCode)
    {
        if (string.IsNullOrWhiteSpace(slotOrFieldCode))
            return null;

        var key = slotOrFieldCode.Trim();
        if (fields is { Count: > 0 })
        {
            var byCode = fields.FirstOrDefault(f => string.Equals(f.Code, key, StringComparison.OrdinalIgnoreCase));
            if (byCode is not null && row.TryGetValue(byCode.Code, out var codeVal))
                return codeVal;

            var bySlot = fields.FirstOrDefault(f => string.Equals(f.Slot, key, StringComparison.OrdinalIgnoreCase));
            if (bySlot is not null && row.TryGetValue(bySlot.Code, out var slotVal))
                return slotVal;
        }

        if (row.TryGetValue(key, out var val))
            return val;

        foreach (var kv in row)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }

        return null;
    }

    public static string? ResolveSlotFieldCode(IReadOnlyList<FieldConfig>? fields, string slotOrFieldCode)
    {
        if (fields is null || fields.Count == 0 || string.IsNullOrWhiteSpace(slotOrFieldCode))
            return null;

        var key = slotOrFieldCode.Trim();
        var bySlot = fields.FirstOrDefault(f => string.Equals(f.Slot, key, StringComparison.OrdinalIgnoreCase));
        if (bySlot is not null)
            return bySlot.Code;

        var byCode = fields.FirstOrDefault(f => string.Equals(f.Code, key, StringComparison.OrdinalIgnoreCase));
        return byCode?.Code;
    }

    public static decimal ReadDecimal(IReadOnlyDictionary<string, object?> row, string key)
    {
        if (row.TryGetValue(key, out var val))
            return ToDecimalOrZero(val);

        foreach (var kv in row)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                return ToDecimalOrZero(kv.Value);
        }

        return 0m;
    }

    public static decimal ToDecimalOrZero(object? val)
    {
        if (val is null or DBNull)
            return 0m;
        if (val is decimal d)
            return d;
        if (val is int i)
            return i;
        if (val is long l)
            return l;
        if (val is double dbl)
            return Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
        if (val is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Number && je.TryGetDecimal(out var dec))
                return dec;
            if (je.ValueKind == JsonValueKind.String
                && decimal.TryParse(je.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedStr))
                return parsedStr;
            return 0m;
        }

        return decimal.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;
    }

    public static async Task<bool> EvaluateTransitionConditionAsync(
        TransitionRuleConfig rule,
        PageConfig sourceConfig,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> sourceDetails,
        IReadOnlyDictionary<string, object?>? currentRow,
        ISqlSugarClient db,
        IRuleReferenceLoader? referenceLoader,
        IParamSnapshot? paramSnapshot,
        ILowCodeRuleEngine ruleEngine,
        long tenantId,
        CancellationToken ct)
    {
        if (!rule.Condition.HasValue || rule.Condition.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return true;

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? refData = null;
        IReadOnlyDictionary<string, object?>? paramValues = null;

        if (referenceLoader is not null)
        {
            var condVars = new HashSet<string>(StringComparer.Ordinal);
            CollectJsonVars(rule.Condition.Value, condVars);

            if (condVars.Any(v => v.StartsWith("ref.", StringComparison.Ordinal)))
            {
                refData = await referenceLoader.LoadRefDataAsync(
                    db,
                    sourceConfig,
                    tenantId,
                    sourceHeader,
                    sourceDetails,
                    rowIndex: null,
                    detailCode: null,
                    ct);
            }

            if (paramSnapshot is not null && condVars.Any(v => v.StartsWith("param.", StringComparison.Ordinal)))
            {
                var pDict = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var v in condVars.Where(v => v.StartsWith("param.", StringComparison.Ordinal)))
                {
                    var key = v["param.".Length..];
                    if (string.IsNullOrWhiteSpace(key))
                        continue;
                    try
                    {
                        var raw = await paramSnapshot.GetRawAsync(key, new ParamResolveContext(), ct);
                        pDict[key] = ParseScalarParamValue(raw);
                    }
                    catch
                    {
                        pDict[key] = null;
                    }
                }
                paramValues = pDict;
            }
        }

        var evalData = BuildConditionJsonNode(sourceHeader, sourceDetails, currentRow, refData, paramValues);
        return ruleEngine.EvaluateCondition(rule.Condition, evalData);
    }

    public static async Task<Dictionary<string, object?>> BuildTargetHeaderMapAsync(
        TransitionRuleConfig rule,
        PageConfig sourceConfig,
        PageConfig targetConfig,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, object?>? firstSourceLine,
        ISceneDefaultResolver sceneDefaultResolver,
        ICurrentUser currentUser,
        long orgId,
        CancellationToken ct)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var targetFields = targetConfig.Header?.Fields ?? [];
        var targetFieldByCode = targetFields.ToDictionary(f => f.Code, StringComparer.OrdinalIgnoreCase);

        if (rule.FieldMap?.Head is { Count: > 0 })
        {
            foreach (var (targetKey, mappingEl) in rule.FieldMap.Head)
            {
                result[targetKey] = ResolveMappedValue(mappingEl, sourceHeader, firstSourceLine);
            }
        }

        await ApplyFillStrategiesAsync(
            result,
            targetFields,
            targetFieldByCode,
            rule,
            targetDetail: "header",
            sourceHeader: sourceHeader,
            sourceLine: firstSourceLine,
            sceneDefaultResolver: sceneDefaultResolver,
            currentUser: currentUser,
            orgId: orgId,
            ct: ct);

        return result;
    }

    public static async Task<Dictionary<string, object?>> BuildTargetLineMapAsync(
        TransitionRuleConfig rule,
        PageConfig sourceConfig,
        PageConfig targetConfig,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, object?> sourceLine,
        decimal allocatedQty,
        ISceneDefaultResolver sceneDefaultResolver,
        ICurrentUser currentUser,
        long orgId,
        CancellationToken ct)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var targetFields = GetEndpointFields(targetConfig, rule.Target.Detail);
        var targetFieldByCode = targetFields.ToDictionary(f => f.Code, StringComparer.OrdinalIgnoreCase);

        if (rule.FieldMap?.Line is { Count: > 0 })
        {
            foreach (var (targetKey, mappingEl) in rule.FieldMap.Line)
            {
                result[targetKey] = ResolveMappedValue(mappingEl, sourceHeader, sourceLine);
            }
        }

        // 若目标数量槽字段未被显式映射或以本次分摊数量为准，则写入目标槽字段
        var targetSlotFieldCode = ResolveSlotFieldCode(targetFields, rule.Target.Slot);
        if (!string.IsNullOrWhiteSpace(targetSlotFieldCode))
        {
            var tf = targetFieldByCode.GetValueOrDefault(targetSlotFieldCode);
            result[targetSlotFieldCode] = tf?.DataType == "int"
                ? (int)Math.Round(allocatedQty, 0, MidpointRounding.AwayFromZero)
                : allocatedQty;
        }

        await ApplyFillStrategiesAsync(
            result,
            targetFields,
            targetFieldByCode,
            rule,
            targetDetail: rule.Target.Detail,
            sourceHeader: sourceHeader,
            sourceLine: sourceLine,
            sceneDefaultResolver: sceneDefaultResolver,
            currentUser: currentUser,
            orgId: orgId,
            ct: ct);

        return result;
    }

    private static async Task ApplyFillStrategiesAsync(
        Dictionary<string, object?> targetRow,
        IReadOnlyList<FieldConfig> targetFields,
        Dictionary<string, FieldConfig> targetFieldByCode,
        TransitionRuleConfig rule,
        string targetDetail,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, object?>? sourceLine,
        ISceneDefaultResolver sceneDefaultResolver,
        ICurrentUser currentUser,
        long orgId,
        CancellationToken ct)
    {
        if (rule.Fill is null || rule.Fill.Count == 0)
            return;

        var isHeader = string.Equals(targetDetail, "header", StringComparison.OrdinalIgnoreCase);
        SceneDefaultLocation? cachedSceneDefault = null;
        var resolvedSceneDefault = false;

        foreach (var (rawKey, strategies) in rule.Fill)
        {
            var fieldCode = rawKey;
            if (rawKey.Contains('.', StringComparison.Ordinal))
            {
                var dotIdx = rawKey.IndexOf('.', StringComparison.Ordinal);
                var scopePrefix = rawKey[..dotIdx];
                var suffix = rawKey[(dotIdx + 1)..];
                if ((isHeader && !string.Equals(scopePrefix, "head", StringComparison.OrdinalIgnoreCase) && !string.Equals(scopePrefix, "header", StringComparison.OrdinalIgnoreCase))
                    || (!isHeader && !string.Equals(scopePrefix, targetDetail, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                fieldCode = suffix;
            }
            else if (!targetFieldByCode.ContainsKey(fieldCode))
            {
                continue;
            }

            if (targetRow.TryGetValue(fieldCode, out var existing) && !IsNullOrBlank(existing))
                continue;

            targetFieldByCode.TryGetValue(fieldCode, out var fieldCfg);

            foreach (var strategy in strategies ?? [])
            {
                object? filled = null;
                switch (strategy)
                {
                    case "source":
                        if (sourceLine is not null && sourceLine.TryGetValue(fieldCode, out var lineVal) && !IsNullOrBlank(lineVal))
                            filled = lineVal;
                        else if (sourceHeader.TryGetValue(fieldCode, out var hdrVal) && !IsNullOrBlank(hdrVal))
                            filled = hdrVal;
                        break;

                    case "sceneDefault":
                        if (!resolvedSceneDefault)
                        {
                            resolvedSceneDefault = true;
                            var matId = TryExtractLong(sourceLine, "material_id") ?? TryExtractLong(sourceHeader, "material_id");
                            var whId = TryExtractLong(sourceLine, "warehouse_id") ?? TryExtractLong(sourceHeader, "warehouse_id");
                            cachedSceneDefault = await sceneDefaultResolver.ResolveAsync(new SceneDefaultResolveContext(
                                TargetPage: rule.Target.Page,
                                TargetDetail: targetDetail,
                                SceneCode: rule.Code,
                                MaterialId: matId,
                                WarehouseId: whId,
                                OrgId: orgId > 0 ? orgId : null,
                                SourceHeader: sourceHeader,
                                SourceLine: sourceLine), ct);
                        }
                        if (cachedSceneDefault is not null)
                        {
                            filled = MatchSceneLocationField(fieldCode, cachedSceneDefault);
                        }
                        break;

                    case "targetDefault":
                        if (fieldCfg is not null)
                        {
                            filled = ResolveFieldDefault(fieldCfg, currentUser, orgId);
                        }
                        break;

                    case "const":
                        if (fieldCfg?.Default?.Type == "const" && fieldCfg.Default.Value is { } defEl)
                        {
                            filled = ExtractJsonScalar(defEl);
                        }
                        break;
                }

                if (!IsNullOrBlank(filled))
                {
                    targetRow[fieldCode] = filled;
                    break;
                }
            }
        }
    }

    private static object? MatchSceneLocationField(string fieldCode, SceneDefaultLocation loc)
        => fieldCode.ToLowerInvariant() switch
        {
            "warehouse_id" => loc.WarehouseId?.ToString(CultureInfo.InvariantCulture),
            "zone_id" => loc.ZoneId?.ToString(CultureInfo.InvariantCulture),
            "location_id" => loc.LocationId?.ToString(CultureInfo.InvariantCulture),
            "warehouse_code" => loc.WarehouseCode,
            "location_code" => loc.LocationCode,
            _ => null
        };

    private static object? ResolveFieldDefault(FieldConfig field, ICurrentUser currentUser, long orgId)
    {
        var defaultType = field.Default?.Type;
        if (string.IsNullOrWhiteSpace(defaultType))
        {
            if (field.Control == "currentUser") defaultType = "currentUser";
            else if (field.Control == "currentOrg") defaultType = "currentOrg";
        }

        return defaultType switch
        {
            "today" => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "now" => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            "currentUser" => currentUser.UserId?.ToString(CultureInfo.InvariantCulture),
            "currentOrg" => (orgId > 0 ? orgId : currentUser.OrgId)?.ToString(CultureInfo.InvariantCulture),
            "const" when field.Default?.Value is { } el => ExtractJsonScalar(el),
            _ => null
        };
    }

    private static object? ResolveMappedValue(
        JsonElement mappingEl,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, object?>? sourceLine)
    {
        if (mappingEl.ValueKind == JsonValueKind.Object)
        {
            if (mappingEl.TryGetProperty("const", out var constEl))
                return ExtractJsonScalar(constEl);

            if (mappingEl.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.String)
                return ResolveSourcePath(srcEl.GetString()!, sourceHeader, sourceLine, fallbackToLiteral: false);

            if (mappingEl.TryGetProperty("field", out var fldEl) && fldEl.ValueKind == JsonValueKind.String)
                return ResolveSourcePath(fldEl.GetString()!, sourceHeader, sourceLine, fallbackToLiteral: false);

            return ExtractJsonScalar(mappingEl);
        }

        if (mappingEl.ValueKind == JsonValueKind.String)
        {
            var raw = mappingEl.GetString() ?? string.Empty;
            if (raw.StartsWith("const:", StringComparison.Ordinal))
                return raw["const:".Length..];

            return ResolveSourcePath(raw, sourceHeader, sourceLine, fallbackToLiteral: true);
        }

        return ExtractJsonScalar(mappingEl);
    }

    private static object? ResolveSourcePath(
        string expr,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, object?>? sourceLine,
        bool fallbackToLiteral)
    {
        if (expr.StartsWith("head.", StringComparison.OrdinalIgnoreCase))
        {
            var key = expr["head.".Length..];
            return TryGetIgnoreCase(sourceHeader, key, out var hv) ? hv : null;
        }

        if (expr.StartsWith("line.", StringComparison.OrdinalIgnoreCase) || expr.StartsWith("row.", StringComparison.OrdinalIgnoreCase))
        {
            var key = expr[(expr.IndexOf('.', StringComparison.Ordinal) + 1)..];
            return sourceLine is not null && TryGetIgnoreCase(sourceLine, key, out var lv) ? lv : null;
        }

        if (expr.StartsWith("source.", StringComparison.OrdinalIgnoreCase))
        {
            var key = expr["source.".Length..];
            if (sourceLine is not null && TryGetIgnoreCase(sourceLine, key, out var lv))
                return lv;
            return TryGetIgnoreCase(sourceHeader, key, out var hv) ? hv : null;
        }

        if (sourceLine is not null && TryGetIgnoreCase(sourceLine, expr, out var lineMatch))
            return lineMatch;

        if (TryGetIgnoreCase(sourceHeader, expr, out var headerMatch))
            return headerMatch;

        return fallbackToLiteral ? expr : null;
    }

    private static bool TryGetIgnoreCase(IReadOnlyDictionary<string, object?> dict, string key, out object? val)
    {
        if (dict.TryGetValue(key, out val))
            return true;

        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                val = kv.Value;
                return true;
            }
        }

        val = null;
        return false;
    }

    private static long? TryExtractLong(IReadOnlyDictionary<string, object?>? dict, string key)
    {
        if (dict is null || !TryGetIgnoreCase(dict, key, out var val) || val is null or DBNull)
            return null;

        return long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static object? ExtractJsonScalar(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.TryGetDecimal(out var d) ? d : el.ToString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => JsonSerializer.Deserialize<object>(el.GetRawText(), JsonOptions)
    };

    private static bool IsNullOrBlank(object? val) => val switch
    {
        null or DBNull => true,
        string s => string.IsNullOrWhiteSpace(s),
        _ => false
    };

    private static void CollectJsonVars(JsonElement el, HashSet<string> vars)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
            {
                if (prop.Name == "var")
                {
                    if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    {
                        vars.Add(prop.Value.GetString()!);
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        var first = prop.Value.EnumerateArray().FirstOrDefault();
                        if (first.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(first.GetString()))
                        {
                            vars.Add(first.GetString()!);
                        }
                    }
                }
                else
                {
                    CollectJsonVars(prop.Value, vars);
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                CollectJsonVars(item, vars);
            }
        }
    }

    private static object? ParseScalarParamValue(string? raw)
    {
        if (raw is null)
            return null;
        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase)) return false;
        if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var dec)) return dec;
        return raw;
    }

    public static JsonNode BuildConditionJsonNode(
        IReadOnlyDictionary<string, object?> header,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> details,
        IReadOnlyDictionary<string, object?>? currentRow,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>? refData,
        IReadOnlyDictionary<string, object?>? paramValues)
    {
        var root = new JsonObject
        {
            ["head"] = ToJsonObject(header)
        };

        var detailsObj = new JsonObject();
        foreach (var (dCode, rows) in details)
        {
            var arr = new JsonArray();
            foreach (var r in rows)
                arr.Add(ToJsonObject(r));
            detailsObj[dCode] = arr;
            if (!root.ContainsKey(dCode))
            {
                var cloned = new JsonArray();
                foreach (var r in rows)
                    cloned.Add(ToJsonObject(r));
                root[dCode] = cloned;
            }
        }
        root["details"] = detailsObj;

        if (currentRow is not null)
        {
            var rowObj = ToJsonObject(currentRow);
            root["row"] = rowObj;
            foreach (var kv in currentRow)
            {
                if (!root.ContainsKey(kv.Key))
                {
                    root[kv.Key] = ToJsonValue(kv.Value);
                }
            }
        }

        if (refData is not null)
        {
            var refObj = new JsonObject();
            foreach (var (k, v) in refData)
                refObj[k] = ToJsonObject(v);
            root["ref"] = refObj;
        }

        if (paramValues is not null)
        {
            root["param"] = ToJsonObject(paramValues);
        }

        return root;
    }

    public static JsonObject ToJsonObject(IReadOnlyDictionary<string, object?> dict)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in dict)
        {
            obj[k] = ToJsonValue(v);
        }
        return obj;
    }

    public static JsonNode? ToJsonValue(object? v) => v switch
    {
        null or DBNull => null,
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        decimal d => JsonValue.Create(d),
        double dbl => JsonValue.Create(dbl),
        DateTime dt => JsonValue.Create(dt.ToString("O", CultureInfo.InvariantCulture)),
        DateOnly dOnly => JsonValue.Create(dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        JsonNode jn => jn.DeepClone(),
        _ => JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture))
    };

    public static Dictionary<string, object?> DataRowToDictionary(DataRow row)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DataColumn col in row.Table.Columns)
        {
            var val = row[col];
            dict[col.ColumnName] = val is DBNull ? null : val;
        }
        return dict;
    }

    public static object? ReadFieldCell(object? rawCell, FieldConfig field)
    {
        if (rawCell is null or DBNull)
            return null;

        if (field.Control == "multiSelect")
        {
            var json = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json, AdminJsonOptions.Default);
            }
            catch (JsonException)
            {
                return new List<string> { json };
            }
        }

        return field.DataType switch
        {
            "int" => Convert.ToInt32(rawCell, CultureInfo.InvariantCulture),
            "decimal" => Convert.ToDecimal(rawCell, CultureInfo.InvariantCulture),
            "bool" => rawCell switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
                _ => Convert.ToInt64(rawCell, CultureInfo.InvariantCulture) != 0
            },
            "date" => ConvertToUtcDateTime(rawCell)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "datetime" => ConvertToUtcDateTime(rawCell),
            _ => Convert.ToString(rawCell, CultureInfo.InvariantCulture)
        };
    }

    public static DateTime? ConvertToUtcDateTime(object? rawCell)
    {
        if (rawCell is null or DBNull)
            return null;
        if (rawCell is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        var str = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(str))
            return null;
        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        return null;
    }
}
