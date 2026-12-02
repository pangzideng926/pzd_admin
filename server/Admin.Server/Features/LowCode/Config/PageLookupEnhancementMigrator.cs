using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 内置主数据与仓储/质量页面数据源联动增强器（幂等）：
/// 为既有内置页面的库位过滤、往来类型过滤、物料多列展示与自动带出单位增量补齐 <c>params</c> / <c>fill</c> / <c>displayColumns</c>，
/// 仅在目标属性缺失时补充，不覆盖用户手工配置。
/// </summary>
public static class PageLookupEnhancementMigrator
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] BuiltinPagePrefixes =
    [
        "md_",
        "qm_",
        "pur_",
        "sal_",
        "oth_",
        "inv_",
        "stk_"
    ];

    private static readonly string[] DefaultMaterialDisplayColumns = ["code", "name", "spec", "control_type"];
    private static readonly string[] LegacyMaterialDisplayColumns = ["code", "spec", "control_type"];

    /// <summary>
    /// 幂等迁移数据库中内置页面的 <c>lc_page.draft_json</c> 与 <c>lc_page_version.config_json</c>。
    /// </summary>
    public static async Task<int> MigrateAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var updatedCount = 0;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var pages = await db.Queryable<LcPage>()
                .Where(p => !p.IsDeleted)
                .ToListAsync(ct);

            var pageCodeById = pages.ToDictionary(p => p.Id, p => p.Code);

            foreach (var page in pages)
            {
                if (!IsTargetBuiltinPage(page.Code))
                    continue;

                if (TryMigrateConfigJson(page.Code, page.DraftJson, out var migratedJson))
                {
                    page.DraftJson = migratedJson;
                    await db.Updateable(page)
                        .UpdateColumns(p => new { p.DraftJson, p.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                    updatedCount++;
                }
            }

            var versions = await db.Queryable<LcPageVersion>()
                .Where(v => !v.IsDeleted)
                .ToListAsync(ct);

            foreach (var version in versions)
            {
                if (!pageCodeById.TryGetValue(version.PageId, out var pageCode) || !IsTargetBuiltinPage(pageCode))
                    continue;

                if (TryMigrateConfigJson(pageCode, version.ConfigJson, out var migratedJson))
                {
                    version.ConfigJson = migratedJson;
                    await db.Updateable(version)
                        .UpdateColumns(v => new { v.ConfigJson, v.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                    updatedCount++;
                }
            }

            if (db.DbMaintenance.IsAnyTable("lc_table", false) && db.DbMaintenance.IsAnyTable("lc_column", false))
            {
                var scrapPageIds = pages
                    .Where(p => string.Equals(p.Code, "inv_scrap", StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Id)
                    .ToList();
                if (scrapPageIds.Count > 0)
                {
                    var scrapHeaderTableIds = (await db.Queryable<LcTable>()
                            .Where(t => !t.IsDeleted && scrapPageIds.Contains(t.PageId) && t.Role == LcTableRole.Header)
                            .Select(t => t.Id)
                            .ToListAsync(ct));
                    if (scrapHeaderTableIds.Count > 0)
                    {
                        updatedCount += await db.Updateable<LcColumn>()
                            .SetColumns(c => c.Required == true)
                            .Where(c => !c.IsDeleted
                                     && scrapHeaderTableIds.Contains(c.TableId)
                                     && (c.Code == "scrap_type" || c.Code == "disposal_mode")
                                     && !c.Required)
                            .ExecuteCommandAsync(ct);
                    }
                }
            }
        }

        return updatedCount;
    }

    /// <summary>
    /// 批量对内存中的内置页面配置执行增量增强（供各模块 Seeder 在校验与落库前调用）。
    /// </summary>
    public static void ApplyToConfigs(IEnumerable<PageConfig> configs)
    {
        ArgumentNullException.ThrowIfNull(configs);
        foreach (var cfg in configs)
        {
            ApplyToConfig(cfg);
        }
    }

    /// <summary>
    /// 对单份内置 <see cref="PageConfig"/> 执行增量数据源增强，返回是否发生变更。
    /// </summary>
    public static bool ApplyToConfig(PageConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var pageCode = config.Basic?.Code?.Trim() ?? string.Empty;
        if (!IsTargetBuiltinPage(pageCode))
            return false;

        var changed = false;
        var headerFields = config.Header?.Fields ?? [];
        var headerCodeSet = headerFields
            .Select(f => f.Code)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        changed |= EnhanceFieldGroup(headerFields, headerCodeSet, isDetailTable: false);

        foreach (var detail in config.Details ?? [])
        {
            if (string.Equals(detail.Kind, "record", StringComparison.OrdinalIgnoreCase))
                continue;

            changed |= EnhanceFieldGroup(detail.Fields ?? [], headerCodeSet, isDetailTable: true);
        }

        if (string.Equals(pageCode, "pur_order", StringComparison.OrdinalIgnoreCase)
            || string.Equals(pageCode, "sal_order", StringComparison.OrdinalIgnoreCase))
        {
            changed |= EnsureOrderAmountMetadata(config);
        }

        if (string.Equals(pageCode, "inv_scrap", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var f in headerFields)
            {
                if ((string.Equals(f.Code, "scrap_type", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(f.Code, "disposal_mode", StringComparison.OrdinalIgnoreCase))
                    && !f.Required)
                {
                    f.Required = true;
                    changed = true;
                }
            }
        }

        changed |= EnsureBuiltinExecuteActionRules(pageCode, config);

        return changed;
    }

    private static readonly HashSet<string> UnifiedAuditPostingPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "oth_in",
        "pur_return",
        "sal_delivery",
        "sal_return",
        "oth_out",
        "inv_scrap",
        "inv_move",
        "stk_adjust"
    };

    private static bool EnsureBuiltinExecuteActionRules(string pageCode, PageConfig config)
    {
        if (config.Actions.Count == 0)
            return false;

        var changed = false;
        if (UnifiedAuditPostingPages.Contains(pageCode))
        {
            var removed = config.Actions.RemoveAll(a =>
                string.Equals(a.Handler, "execute", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.Handler, "unexecute", StringComparison.OrdinalIgnoreCase));
            return removed > 0;
        }

        foreach (var action in config.Actions)
        {
            if (string.Equals(action.Code, "execute", StringComparison.OrdinalIgnoreCase)
                && string.Equals(action.Handler, "execute", StringComparison.OrdinalIgnoreCase)
                && !action.EnabledWhen.HasValue)
            {
                action.EnabledWhen = JsonDocument.Parse("""{"and":[{"==":[{"var":"doc_status"},2]},{"!=":[{"var":"progress"},2]}]}""").RootElement;
                action.DisabledReason ??= "仅已审核且未全部执行的单据可执行";
                changed = true;
            }
            else if (string.Equals(action.Code, "unexecute", StringComparison.OrdinalIgnoreCase)
                && string.Equals(action.Handler, "unexecute", StringComparison.OrdinalIgnoreCase)
                && !action.EnabledWhen.HasValue)
            {
                action.EnabledWhen = JsonDocument.Parse("""{">":[{"var":"progress"},0]}""").RootElement;
                action.DisabledReason ??= "仅存在已执行数量的单据可反执行";
                changed = true;
            }
        }

        return changed;
    }

    private static bool EnsureOrderAmountMetadata(PageConfig config)
    {
        var changed = false;
        var linesDetail = config.Details?
            .FirstOrDefault(d => string.Equals(d.Code, "lines", StringComparison.OrdinalIgnoreCase));
        if (linesDetail is not null)
        {
            var amountField = linesDetail.Fields?
                .FirstOrDefault(f => string.Equals(f.Code, "amount", StringComparison.OrdinalIgnoreCase));
            if (amountField is not null)
            {
                if (amountField.Form is null || amountField.Form.Readonly != true)
                {
                    amountField.Form ??= new FieldFormConfig();
                    amountField.Form.Readonly = true;
                    changed = true;
                }
                if (amountField.List is not null && string.IsNullOrWhiteSpace(amountField.List.Summary))
                {
                    amountField.List.Summary = "sum";
                    changed = true;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// 尝试对 JSON 格式配置执行增量增强。
    /// </summary>
    public static bool TryMigrateConfigJson(string pageCode, string? rawJson, out string migratedJson)
    {
        migratedJson = rawJson ?? string.Empty;
        if (!IsTargetBuiltinPage(pageCode) || string.IsNullOrWhiteSpace(rawJson))
            return false;

        PageConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<PageConfig>(rawJson, JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (cfg is null)
            return false;

        if (!ApplyToConfig(cfg))
            return false;

        // 保留原始根节点中可能未强类型建模的多余属性的同时写回规范字段配置
        var rootNode = JsonNode.Parse(rawJson) as JsonObject;
        if (rootNode is null)
        {
            migratedJson = JsonSerializer.Serialize(cfg, JsonOptions);
            return true;
        }

        rootNode["header"] = JsonSerializer.SerializeToNode(cfg.Header, JsonOptions);
        rootNode["details"] = JsonSerializer.SerializeToNode(cfg.Details, JsonOptions);
        if (cfg.Rules is not null)
        {
            rootNode["rules"] = JsonSerializer.SerializeToNode(cfg.Rules, JsonOptions);
        }
        if (cfg.Actions.Count > 0)
        {
            rootNode["actions"] = JsonSerializer.SerializeToNode(cfg.Actions, JsonOptions);
        }
        migratedJson = rootNode.ToJsonString(JsonOptions);
        return true;
    }

    private static bool IsTargetBuiltinPage(string? pageCode)
    {
        if (string.IsNullOrWhiteSpace(pageCode))
            return false;

        var trimmed = pageCode.Trim();
        return BuiltinPagePrefixes.Any(prefix => trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool EnhanceFieldGroup(
        List<FieldConfig> fields,
        HashSet<string> headerCodeSet,
        bool isDetailTable)
    {
        if (fields.Count == 0)
            return false;

        var changed = false;
        var localCodeSet = fields
            .Select(f => f.Code)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool HasContextField(string code) => localCodeSet.Contains(code) || headerCodeSet.Contains(code);

        foreach (var field in fields)
        {
            var src = field.Source;
            if (src is null || !string.Equals(src.Type, "page", StringComparison.OrdinalIgnoreCase))
                continue;

            var targetPage = src.PageCode?.Trim() ?? string.Empty;

            if (string.Equals(targetPage, "md_location", StringComparison.OrdinalIgnoreCase))
            {
                var whCode = ResolveWarehouseParamField(field.Code, HasContextField);
                if (!string.IsNullOrEmpty(whCode))
                {
                    changed |= EnsureSourceParamIfMissing(src, "warehouse_id", $"{{{{{whCode}}}}}");
                }
                if (string.Equals(field.Code, "to_location_id", StringComparison.OrdinalIgnoreCase))
                {
                    changed |= EnsureSourceParamIfMissing(src, "scope", "all");
                }
            }
            else if (string.Equals(targetPage, "md_warehouse", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(field.Code, "to_warehouse_id", StringComparison.OrdinalIgnoreCase))
                {
                    changed |= EnsureSourceParamIfMissing(src, "scope", "all");
                }
            }
            else if (string.Equals(targetPage, "md_material", StringComparison.OrdinalIgnoreCase))
            {
                if (src.DisplayColumns is null
                    || src.DisplayColumns.Count == 0
                    || IsLegacyDefaultMaterialDisplayColumns(src.DisplayColumns))
                {
                    src.DisplayColumns = [.. DefaultMaterialDisplayColumns];
                    changed = true;
                }

                if (isDetailTable && localCodeSet.Contains("uom_id"))
                {
                    changed |= EnsureSourceFillIfMissing(src, "uom_id", "stock_uom_id");
                }
            }
            else if (string.Equals(targetPage, "md_partner", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(field.Code, "supplier_id", StringComparison.OrdinalIgnoreCase))
                {
                    changed |= EnsureSourceParamIfMissing(src, "partner_type", "const:supplier");
                }
                else if (string.Equals(field.Code, "customer_id", StringComparison.OrdinalIgnoreCase))
                {
                    changed |= EnsureSourceParamIfMissing(src, "partner_type", "const:customer");
                }
            }
        }

        return changed;
    }

    private static bool IsLegacyDefaultMaterialDisplayColumns(IReadOnlyList<string> columns)
    {
        if (columns.Count != LegacyMaterialDisplayColumns.Length)
            return false;

        for (var i = 0; i < LegacyMaterialDisplayColumns.Length; i++)
        {
            if (!string.Equals(columns[i]?.Trim(), LegacyMaterialDisplayColumns[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static string? ResolveWarehouseParamField(string locationFieldCode, Func<string, bool> hasContextField)
    {
        if (string.Equals(locationFieldCode, "to_location_id", StringComparison.OrdinalIgnoreCase)
            && hasContextField("to_warehouse_id"))
        {
            return "to_warehouse_id";
        }

        if (string.Equals(locationFieldCode, "default_location_id", StringComparison.OrdinalIgnoreCase)
            && hasContextField("default_warehouse_id"))
        {
            return "default_warehouse_id";
        }

        if (hasContextField("warehouse_id"))
        {
            return "warehouse_id";
        }

        return null;
    }

    private static bool EnsureSourceParamIfMissing(DataSourceRef src, string paramKey, string paramValue)
    {
        Dictionary<string, JsonElement> dict;
        if (src.Params is { ValueKind: JsonValueKind.Object } objEl)
        {
            dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in objEl.EnumerateObject())
            {
                dict[prop.Name] = prop.Value;
            }
            if (dict.ContainsKey(paramKey))
                return false;
        }
        else
        {
            dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }

        dict[paramKey] = JsonSerializer.SerializeToElement(paramValue, JsonOptions);
        src.Params = JsonSerializer.SerializeToElement(dict, JsonOptions);
        return true;
    }

    private static bool EnsureSourceFillIfMissing(DataSourceRef src, string targetField, string sourceField)
    {
        Dictionary<string, JsonElement> dict;
        if (src.Fill is { ValueKind: JsonValueKind.Object } objEl)
        {
            dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in objEl.EnumerateObject())
            {
                dict[prop.Name] = prop.Value;
            }
            if (dict.ContainsKey(targetField))
                return false;
        }
        else
        {
            dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }

        dict[targetField] = JsonSerializer.SerializeToElement(sourceField, JsonOptions);
        src.Fill = JsonSerializer.SerializeToElement(dict, JsonOptions);
        return true;
    }
}
