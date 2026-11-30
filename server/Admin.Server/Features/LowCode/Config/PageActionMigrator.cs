using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 低代码页面配置动作模型幂等迁移器：
/// 将旧版 <c>{ builtin, custom }</c> 转换为规范 <c>PageAction[]</c> 数组，
/// 并补齐 <c>basic.category</c>、<c>basic.storage</c>、<c>details[].kind</c>、<c>details[].blankRow</c> 等默认值。
/// </summary>
public static class PageActionMigrator
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 将旧版 <see cref="PageActionsConfig"/> 转换为规范 <see cref="PageActionConfig"/> 列表，
    /// 包含内置 CRUD/打印、流转动作及自定义操作。
    /// </summary>
    public static PageActionCollection ConvertLegacyToCanonical(PageActionsConfig? legacy, string audit)
    {
        var effectiveLegacy = legacy ?? new PageActionsConfig
        {
            Builtin = new BuiltinActionsConfig
            {
                Confirm = string.Equals(audit, "confirmAudit", StringComparison.Ordinal),
                Audit = string.Equals(audit, "confirmAudit", StringComparison.Ordinal)
            }
        };

        if (effectiveLegacy.Builtin is null)
        {
            effectiveLegacy = new PageActionsConfig
            {
                Builtin = new BuiltinActionsConfig
                {
                    Confirm = string.Equals(audit, "confirmAudit", StringComparison.Ordinal),
                    Audit = string.Equals(audit, "confirmAudit", StringComparison.Ordinal)
                },
                Custom = effectiveLegacy.Custom
            };
        }

        var canonical = PageActionCollection.FromLegacy(effectiveLegacy, audit);
        var nextSort = canonical.Count > 0 ? canonical.Max(a => a.Sort) + 1 : 1;

        var customStartIndex = canonical.FindIndex(a => !a.Handler.StartsWith("builtin.", StringComparison.OrdinalIgnoreCase));
        var extraBuiltins = new List<PageActionConfig>
        {
            new()
            {
                Code = "close",
                Label = "关闭",
                Sort = nextSort++,
                Scope = "detailToolbar",
                Handler = "builtin.flow.close",
                Permission = "audit",
                Enabled = true,
                BlockedWhenHeld = true
            },
            new()
            {
                Code = "reopen",
                Label = "重新打开",
                Sort = nextSort++,
                Scope = "detailToolbar",
                Handler = "builtin.flow.reopen",
                Permission = "audit",
                Enabled = true,
                BlockedWhenHeld = true
            },
            new()
            {
                Code = "hold",
                Label = "挂起",
                Sort = nextSort++,
                Scope = "detailToolbar",
                Handler = "builtin.hold",
                Permission = "other",
                Enabled = true,
                BlockedWhenHeld = false
            },
            new()
            {
                Code = "release",
                Label = "解除挂起",
                Sort = nextSort++,
                Scope = "detailToolbar",
                Handler = "builtin.release",
                Permission = "other",
                Enabled = true,
                BlockedWhenHeld = false
            }
        };

        if (customStartIndex >= 0)
        {
            canonical.InsertRange(customStartIndex, extraBuiltins);
        }
        else
        {
            canonical.AddRange(extraBuiltins);
        }

        // 重排 Sort 确保连续递增
        for (var i = 0; i < canonical.Count; i++)
        {
            canonical[i].Sort = i + 1;
        }

        return canonical;
    }

    /// <summary>
    /// 幂等迁移数据库中 <c>lc_page.draft_json</c> 与 <c>lc_page_version.config_json</c>，
    /// 仅当 JSON 确实处于旧版格式或缺少 WP3 默认属性时写回更新，返回更新记录数。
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

            foreach (var page in pages)
            {
                if (TryMigrateConfigJson(page.DraftJson, out var migratedJson))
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
                if (TryMigrateConfigJson(version.ConfigJson, out var migratedJson))
                {
                    version.ConfigJson = migratedJson;
                    await db.Updateable(version)
                        .UpdateColumns(v => new { v.ConfigJson, v.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                    updatedCount++;
                }
            }
        }

        return updatedCount;
    }

    /// <summary>
    /// 尝试对单份配置 JSON 执行迁移；若已是规范格式且默认值齐全则返回 <c>false</c>。
    /// </summary>
    public static bool TryMigrateConfigJson(string? rawJson, out string migratedJson)
    {
        migratedJson = rawJson ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(rawJson);
        }
        catch (JsonException)
        {
            return false;
        }

        if (rootNode is not JsonObject rootObj)
        {
            return false;
        }

        var changed = false;

        // 1. 补齐 basic.category / basic.storage
        var audit = "none";
        if (rootObj["basic"] is JsonObject basicObj)
        {
            if (basicObj["audit"] is JsonValue auditVal && auditVal.TryGetValue<string>(out var auditStr)
                && !string.IsNullOrWhiteSpace(auditStr))
            {
                audit = auditStr;
            }

            if (!HasNonNullProperty(basicObj, "category"))
            {
                basicObj["category"] = "business";
                changed = true;
            }

            if (!HasNonNullProperty(basicObj, "storage"))
            {
                basicObj["storage"] = "auto";
                changed = true;
            }
        }

        // 2. 补齐 details[].kind / details[].blankRow
        if (rootObj["details"] is JsonArray detailsArr)
        {
            foreach (var item in detailsArr)
            {
                if (item is not JsonObject detailObj)
                {
                    continue;
                }

                if (!HasNonNullProperty(detailObj, "kind"))
                {
                    detailObj["kind"] = "edit";
                    changed = true;
                }

                if (!HasNonNullProperty(detailObj, "blankRow"))
                {
                    detailObj["blankRow"] = true;
                    changed = true;
                }
            }
        }

        // 3. 将旧版 actions 对象 { builtin, custom } 转为规范 PageAction[]
        if (rootObj["actions"] is JsonObject legacyActionsObj)
        {
            var legacyActions = legacyActionsObj.Deserialize<PageActionsConfig>(JsonOptions);
            var canonical = ConvertLegacyToCanonical(legacyActions, audit);
            rootObj["actions"] = JsonSerializer.SerializeToNode(canonical, JsonOptions);
            changed = true;
        }

        if (!changed)
        {
            return false;
        }

        migratedJson = rootObj.ToJsonString(JsonOptions);
        return true;
    }

    private static bool HasNonNullProperty(JsonObject obj, string propertyName)
        => obj.TryGetPropertyValue(propertyName, out var value) && value is not null;
}
