using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using SqlSugar;

namespace Admin.Server.Persistence;

/// <summary>
/// 存量权限码幂等迁移器（将旧动作码原地无损升级为标准 9 动作 + 独立权限模型）。
/// </summary>
public static class PermissionActionMigrator
{
    private static readonly Dictionary<string, string> ExactLegacyMappings = new(StringComparer.Ordinal)
    {
        ["system:user:resetPwd"] = "system:user:other",
        ["system:tenant:menu"] = "system:tenant:other",
        ["system:log:clean"] = "system:log:other",
        ["lowcode:page:publish"] = "lowcode:page:other"
    };

    public static async Task MigrateAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            if (db.Ado.Transaction is null)
            {
                var tran = await db.Ado.UseTranAsync(async () => await MigrateCoreAsync(db, ct));
                if (!tran.IsSuccess)
                {
                    throw tran.ErrorException ?? new InvalidOperationException(tran.ErrorMessage ?? "权限动作迁移失败");
                }
            }
            else
            {
                await MigrateCoreAsync(db, ct);
            }
        }
    }

    private static async Task MigrateCoreAsync(ISqlSugarClient db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        var activeMenus = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);

        if (activeMenus.Count == 0)
            return;

        var activeTenantMenus = await db.Queryable<SysTenantMenu>()
            .Where(tm => !tm.IsDeleted)
            .ToListAsync(ct);

        var activeRoleMenus = await db.Queryable<SysRoleMenu>()
            .Where(rm => !rm.IsDeleted)
            .ToListAsync(ct);

        var tenantMenuSet = activeTenantMenus
            .Select(tm => (tm.TenantId, tm.MenuId))
            .ToHashSet();

        var roleMenuSet = activeRoleMenus
            .Select(rm => (rm.TenantId, rm.RoleId, rm.MenuId))
            .ToHashSet();

        var pendingTenantInserts = new List<SysTenantMenu>();
        var pendingRoleInserts = new List<SysRoleMenu>();

        void EnsureTenantGrant(long tenantId, long menuId)
        {
            if (tenantMenuSet.Add((tenantId, menuId)))
            {
                var row = new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    MenuId = menuId,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                activeTenantMenus.Add(row);
                pendingTenantInserts.Add(row);
            }
        }

        void EnsureRoleGrant(long tenantId, long roleId, long menuId)
        {
            if (roleMenuSet.Add((tenantId, roleId, menuId)))
            {
                var row = new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    RoleId = roleId,
                    MenuId = menuId,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                activeRoleMenus.Add(row);
                pendingRoleInserts.Add(row);
            }
        }

        async Task SoftDeleteMenuWithGrantsAsync(SysMenu menu)
        {
            await db.Updateable<SysMenu>()
                .SetColumns(m => new SysMenu { IsDeleted = true, UpdatedAt = now })
                .Where(m => m.Id == menu.Id && !m.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<SysTenantMenu>()
                .SetColumns(tm => new SysTenantMenu { IsDeleted = true, UpdatedAt = now })
                .Where(tm => tm.MenuId == menu.Id && !tm.IsDeleted)
                .ExecuteCommandAsync(ct);

            await db.Updateable<SysRoleMenu>()
                .SetColumns(rm => new SysRoleMenu { IsDeleted = true, UpdatedAt = now })
                .Where(rm => rm.MenuId == menu.Id && !rm.IsDeleted)
                .ExecuteCommandAsync(ct);

            activeMenus.Remove(menu);
            activeTenantMenus.RemoveAll(tm => tm.MenuId == menu.Id);
            activeRoleMenus.RemoveAll(rm => rm.MenuId == menu.Id);
            tenantMenuSet.RemoveWhere(x => x.MenuId == menu.Id);
            roleMenuSet.RemoveWhere(x => x.MenuId == menu.Id);
            pendingTenantInserts.RemoveAll(tm => tm.MenuId == menu.Id);
            pendingRoleInserts.RemoveAll(rm => rm.MenuId == menu.Id);
        }

        async Task MergeGrantsAndSoftDeleteAsync(SysMenu sourceMenu, SysMenu targetMenu)
        {
            if (sourceMenu.Id == targetMenu.Id)
                return;

            var sourceTenants = activeTenantMenus
                .Where(tm => tm.MenuId == sourceMenu.Id)
                .Select(tm => tm.TenantId)
                .Distinct()
                .ToList();
            foreach (var tenantId in sourceTenants)
            {
                EnsureTenantGrant(tenantId, targetMenu.Id);
            }

            var sourceRoles = activeRoleMenus
                .Where(rm => rm.MenuId == sourceMenu.Id)
                .Select(rm => (rm.TenantId, rm.RoleId))
                .Distinct()
                .ToList();
            foreach (var (tenantId, roleId) in sourceRoles)
            {
                EnsureRoleGrant(tenantId, roleId, targetMenu.Id);
            }

            await SoftDeleteMenuWithGrantsAsync(sourceMenu);
        }

        // 1. 先处理低代码页面 confirm / audit -> audit + unaudit 拆分与同步授权
        var lcAuditGroups = activeMenus
            .Where(m => !string.IsNullOrWhiteSpace(m.PermissionCode)
                        && TryExtractLowCodeAuditPageCode(m.PermissionCode!, out _, out _))
            .GroupBy(m =>
            {
                TryExtractLowCodeAuditPageCode(m.PermissionCode!, out var pageCode, out _);
                return pageCode;
            }, StringComparer.Ordinal)
            .ToList();

        foreach (var group in lcAuditGroups)
        {
            var pageCode = group.Key;
            var auditCode = $"lc:{pageCode}:{PermissionActions.Audit}";
            var unauditCode = $"lc:{pageCode}:{PermissionActions.Unaudit}";
            var confirmCode = $"lc:{pageCode}:confirm";

            var confirmMenus = group.Where(m => string.Equals(m.PermissionCode, confirmCode, StringComparison.Ordinal)).ToList();
            var auditMenus = group.Where(m => string.Equals(m.PermissionCode, auditCode, StringComparison.Ordinal)).ToList();
            var unauditMenus = group.Where(m => string.Equals(m.PermissionCode, unauditCode, StringComparison.Ordinal)).ToList();

            // 若不存在旧 confirm 且 unaudit 已存在，说明该页面已完成新模型迁移，保持幂等不改动角色授权
            if (confirmMenus.Count == 0 && unauditMenus.Count > 0)
                continue;

            var primaryConfirm = confirmMenus.FirstOrDefault();
            var primaryAudit = auditMenus.FirstOrDefault();
            var primaryUnaudit = unauditMenus.FirstOrDefault();

            if (primaryAudit is null && primaryConfirm is not null)
            {
                // 无 audit 按钮时，直接原地将 confirm 按钮升级为 audit（保留 ID 与既有授权）
                primaryConfirm.PermissionCode = auditCode;
                primaryConfirm.Title = "审核/确认";
                await db.Updateable(primaryConfirm)
                    .UpdateColumns(m => new { m.PermissionCode, m.Title, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
                primaryAudit = primaryConfirm;
                confirmMenus.Remove(primaryConfirm);
            }
            else if (primaryAudit is not null && primaryAudit.Title != "审核/确认")
            {
                primaryAudit.Title = "审核/确认";
                await db.Updateable(primaryAudit)
                    .UpdateColumns(m => new { m.Title, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            if (primaryAudit is null)
                continue;

            if (primaryUnaudit is null)
            {
                primaryUnaudit = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = primaryAudit.ParentId,
                    Type = MenuType.Button,
                    Title = "反审核/取消确认",
                    Path = null,
                    Component = null,
                    Icon = null,
                    PermissionCode = unauditCode,
                    Sort = primaryAudit.Sort + 1,
                    Visible = false,
                    KeepAlive = false,
                    LowCodeFormId = primaryAudit.LowCodeFormId,
                    Client = primaryAudit.Client,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(primaryUnaudit).ExecuteCommandAsync(ct);
                activeMenus.Add(primaryUnaudit);
            }
            else if (primaryUnaudit.Title != "反审核/取消确认")
            {
                primaryUnaudit.Title = "反审核/取消确认";
                await db.Updateable(primaryUnaudit)
                    .UpdateColumns(m => new { m.Title, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

            // 将原持有 confirm 或 audit 的租户/角色，幂等同步授予 audit 与 unaudit
            var sourceMenuIds = new List<long> { primaryAudit.Id };
            sourceMenuIds.AddRange(confirmMenus.Select(m => m.Id));
            sourceMenuIds.AddRange(auditMenus.Where(m => m.Id != primaryAudit.Id).Select(m => m.Id));

            var sourceTenants = activeTenantMenus
                .Where(tm => sourceMenuIds.Contains(tm.MenuId))
                .Select(tm => tm.TenantId)
                .Distinct()
                .ToList();
            foreach (var tenantId in sourceTenants)
            {
                EnsureTenantGrant(tenantId, primaryAudit.Id);
                EnsureTenantGrant(tenantId, primaryUnaudit.Id);
            }

            var sourceRoles = activeRoleMenus
                .Where(rm => sourceMenuIds.Contains(rm.MenuId))
                .Select(rm => (rm.TenantId, rm.RoleId))
                .Distinct()
                .ToList();
            foreach (var (tenantId, roleId) in sourceRoles)
            {
                EnsureRoleGrant(tenantId, roleId, primaryAudit.Id);
                EnsureRoleGrant(tenantId, roleId, primaryUnaudit.Id);
            }

            foreach (var extraConfirm in confirmMenus)
            {
                await SoftDeleteMenuWithGrantsAsync(extraConfirm);
            }
            foreach (var extraAudit in auditMenus.Where(m => m.Id != primaryAudit.Id).ToList())
            {
                await SoftDeleteMenuWithGrantsAsync(extraAudit);
            }
        }

        // 2. 处理常规旧权码重命名与目标冲突合并（view/list->select, add->create, edit->update, resetPwd/menu/clean/publish/print->other）
        var menusSnapshot = activeMenus.ToList();
        foreach (var menu in menusSnapshot)
        {
            if (!activeMenus.Contains(menu) || string.IsNullOrWhiteSpace(menu.PermissionCode))
                continue;

            var oldCode = menu.PermissionCode.Trim();
            var targetCode = MapLegacyPermissionCode(oldCode);
            if (string.Equals(oldCode, targetCode, StringComparison.Ordinal))
                continue;

            var existingTarget = activeMenus.FirstOrDefault(m =>
                m.Id != menu.Id && string.Equals(m.PermissionCode, targetCode, StringComparison.Ordinal));

            if (existingTarget is not null)
            {
                await MergeGrantsAndSoftDeleteAsync(menu, existingTarget);
            }
            else
            {
                menu.PermissionCode = targetCode;
                if (oldCode.StartsWith("lc:", StringComparison.Ordinal) && oldCode.EndsWith(":print", StringComparison.Ordinal))
                {
                    menu.Title = "更多功能";
                }

                await db.Updateable(menu)
                    .UpdateColumns(m => new { m.PermissionCode, m.Title, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
        }

        // 2.1 若仍存在同 PermissionCode 重复行，合并授权并软删多余行
        var duplicateGroups = activeMenus
            .Where(m => !string.IsNullOrWhiteSpace(m.PermissionCode))
            .GroupBy(m => m.PermissionCode!, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();

        foreach (var dupGroup in duplicateGroups)
        {
            var ordered = dupGroup.OrderBy(m => m.Id).ToList();
            var primary = ordered[0];
            for (var i = 1; i < ordered.Count; i++)
            {
                await MergeGrantsAndSoftDeleteAsync(ordered[i], primary);
            }
        }

        // 3. 对所有活跃的 lc:{code}:action:{act} 按钮：补齐 lc:{code}:other 授权，并回写 JSON standalone = true
        var standaloneButtonsByPage = new Dictionary<string, List<(SysMenu Menu, string ActionCode)>>(StringComparer.Ordinal);
        foreach (var menu in activeMenus)
        {
            if (string.IsNullOrWhiteSpace(menu.PermissionCode))
                continue;

            if (!PermissionActions.TryParse(menu.PermissionCode, out var parsed) || !parsed.IsStandalone)
                continue;

            if (!parsed.Scope.StartsWith("lc:", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(parsed.StandaloneCode))
                continue;

            var pageCode = parsed.Scope["lc:".Length..];
            if (string.IsNullOrWhiteSpace(pageCode))
                continue;

            if (!standaloneButtonsByPage.TryGetValue(pageCode, out var list))
            {
                list = [];
                standaloneButtonsByPage[pageCode] = list;
            }
            list.Add((menu, parsed.StandaloneCode));
        }

        foreach (var (pageCode, items) in standaloneButtonsByPage)
        {
            var otherCode = $"lc:{pageCode}:{PermissionActions.Other}";
            var otherMenu = activeMenus.FirstOrDefault(m => string.Equals(m.PermissionCode, otherCode, StringComparison.Ordinal));

            if (otherMenu is null)
            {
                var sampleBtn = items[0].Menu;
                var parentId = sampleBtn.ParentId;
                if (parentId == 0)
                {
                    var selectMenu = activeMenus.FirstOrDefault(m =>
                        string.Equals(m.PermissionCode, $"lc:{pageCode}:{PermissionActions.Select}", StringComparison.Ordinal));
                    if (selectMenu is not null)
                        parentId = selectMenu.Id;
                }

                var maxSort = activeMenus
                    .Where(m => m.ParentId == parentId && m.Type == MenuType.Button)
                    .Select(m => m.Sort)
                    .DefaultIfEmpty(0)
                    .Max();

                otherMenu = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = parentId,
                    Type = MenuType.Button,
                    Title = "更多功能",
                    Path = null,
                    Component = null,
                    Icon = null,
                    PermissionCode = otherCode,
                    Sort = maxSort + 1,
                    Visible = false,
                    KeepAlive = false,
                    LowCodeFormId = sampleBtn.LowCodeFormId,
                    Client = sampleBtn.Client,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(otherMenu).ExecuteCommandAsync(ct);
                activeMenus.Add(otherMenu);
            }

            foreach (var (actionMenu, _) in items)
            {
                var actionTenants = activeTenantMenus
                    .Where(tm => tm.MenuId == actionMenu.Id)
                    .Select(tm => tm.TenantId)
                    .Distinct()
                    .ToList();
                foreach (var tenantId in actionTenants)
                {
                    EnsureTenantGrant(tenantId, otherMenu.Id);
                }

                var actionRoles = activeRoleMenus
                    .Where(rm => rm.MenuId == actionMenu.Id)
                    .Select(rm => (rm.TenantId, rm.RoleId))
                    .Distinct()
                    .ToList();
                foreach (var (tenantId, roleId) in actionRoles)
                {
                    EnsureRoleGrant(tenantId, roleId, otherMenu.Id);
                }
            }

            var standaloneActionCodes = items
                .Select(x => x.ActionCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            await MarkPageCustomActionsStandaloneAsync(db, pageCode, standaloneActionCodes, now, ct);
        }

        if (pendingTenantInserts.Count > 0)
        {
            await db.Insertable(pendingTenantInserts).ExecuteCommandAsync(ct);
        }

        if (pendingRoleInserts.Count > 0)
        {
            await db.Insertable(pendingRoleInserts).ExecuteCommandAsync(ct);
        }
    }

    private static async Task MarkPageCustomActionsStandaloneAsync(
        ISqlSugarClient db,
        string pageCode,
        HashSet<string> standaloneActionCodes,
        DateTime now,
        CancellationToken ct)
    {
        var pages = await db.Queryable<LcPage>()
            .Where(p => !p.IsDeleted && p.Code == pageCode)
            .ToListAsync(ct);

        if (pages.Count == 0)
            return;

        foreach (var page in pages)
        {
            if (TryPatchCustomActionsStandalone(page.DraftJson, standaloneActionCodes, out var updatedDraftJson))
            {
                page.DraftJson = updatedDraftJson;
                await db.Updateable<LcPage>()
                    .SetColumns(p => new LcPage { DraftJson = updatedDraftJson, UpdatedAt = now })
                    .Where(p => p.Id == page.Id)
                    .ExecuteCommandAsync(ct);
            }
        }

        var pageIds = pages.Select(p => p.Id).ToList();
        var versions = await db.Queryable<LcPageVersion>()
            .Where(v => !v.IsDeleted && pageIds.Contains(v.PageId))
            .ToListAsync(ct);

        foreach (var version in versions)
        {
            if (TryPatchCustomActionsStandalone(version.ConfigJson, standaloneActionCodes, out var updatedConfigJson))
            {
                version.ConfigJson = updatedConfigJson;
                await db.Updateable<LcPageVersion>()
                    .SetColumns(v => new LcPageVersion { ConfigJson = updatedConfigJson, UpdatedAt = now })
                    .Where(v => v.Id == version.Id)
                    .ExecuteCommandAsync(ct);
            }
        }
    }

    private static bool TryPatchCustomActionsStandalone(
        string? rawJson,
        HashSet<string> standaloneActionCodes,
        out string updatedJson)
    {
        updatedJson = rawJson ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawJson))
            return false;

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(rawJson);
        }
        catch (JsonException)
        {
            return false;
        }

        if (root is not JsonObject rootObj)
            return false;

        var actionsNode = GetPropertyCaseInsensitive(rootObj, "actions") as JsonObject;
        if (actionsNode is null)
            return false;

        var customArray = GetPropertyCaseInsensitive(actionsNode, "custom") as JsonArray;
        if (customArray is null || customArray.Count == 0)
            return false;

        var changed = false;
        foreach (var item in customArray)
        {
            if (item is not JsonObject itemObj)
                continue;

            var codeVal = (GetPropertyCaseInsensitive(itemObj, "code") as JsonValue)?.GetValue<string?>();
            if (string.IsNullOrWhiteSpace(codeVal) || !standaloneActionCodes.Contains(codeVal.Trim()))
                continue;

            var existingKey = itemObj.Select(kv => kv.Key)
                .FirstOrDefault(k => string.Equals(k, "standalone", StringComparison.OrdinalIgnoreCase));

            if (existingKey is not null
                && itemObj[existingKey] is JsonValue existingVal
                && existingVal.TryGetValue<bool>(out var currentBool)
                && currentBool)
            {
                continue;
            }

            if (existingKey is not null && existingKey != "standalone")
            {
                itemObj.Remove(existingKey);
            }

            itemObj["standalone"] = true;
            changed = true;
        }

        if (!changed)
            return false;

        updatedJson = rootObj.ToJsonString(AdminJsonOptions.Default);
        return true;
    }

    private static JsonNode? GetPropertyCaseInsensitive(JsonObject obj, string propertyName)
    {
        if (obj.TryGetPropertyValue(propertyName, out var exact))
            return exact;

        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, propertyName, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }

        return null;
    }

    private static bool TryExtractLowCodeAuditPageCode(string permissionCode, out string pageCode, out string action)
    {
        pageCode = string.Empty;
        action = string.Empty;

        if (!PermissionActions.TryParse(permissionCode, out var parsed) || parsed.IsStandalone)
            return false;

        if (!parsed.Scope.StartsWith("lc:", StringComparison.Ordinal))
            return false;

        if (parsed.Action is not ("confirm" or PermissionActions.Audit or PermissionActions.Unaudit))
            return false;

        var extracted = parsed.Scope["lc:".Length..];
        if (string.IsNullOrWhiteSpace(extracted))
            return false;

        pageCode = extracted;
        action = parsed.Action;
        return true;
    }

    internal static string MapLegacyPermissionCode(string code)
    {
        if (ExactLegacyMappings.TryGetValue(code, out var exactTarget))
            return exactTarget;

        if (PermissionActions.TryParse(code, out var parsed) && parsed.IsStandalone)
            return code;

        if (code.StartsWith("lc:", StringComparison.Ordinal) && code.EndsWith(":print", StringComparison.Ordinal))
            return string.Concat(code.AsSpan(0, code.Length - ":print".Length), ":", PermissionActions.Other);

        if (code.EndsWith(":view", StringComparison.Ordinal))
            return string.Concat(code.AsSpan(0, code.Length - ":view".Length), ":", PermissionActions.Select);

        if (code.EndsWith(":list", StringComparison.Ordinal))
            return string.Concat(code.AsSpan(0, code.Length - ":list".Length), ":", PermissionActions.Select);

        if (code.EndsWith(":add", StringComparison.Ordinal))
            return string.Concat(code.AsSpan(0, code.Length - ":add".Length), ":", PermissionActions.Create);

        if (code.EndsWith(":edit", StringComparison.Ordinal))
            return string.Concat(code.AsSpan(0, code.Length - ":edit".Length), ":", PermissionActions.Update);

        return code;
    }
}
