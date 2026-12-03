using Admin.Framework.Persistence;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.Engine;

/// <summary>
/// 检验方案、抽样引擎与统一质量门禁菜单及权限种子（S6 B6-01/B6-02/B6-05）。
/// </summary>
public static class QmsEngineSeeder
{
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var qmsDir = await EnsureQmsDirectoryMenuAsync(db, now, ct);

            var allSeededMenuIds = new List<long> { qmsDir.Id };

            var (plansMenu, planButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: qmsDir.Id,
                title: "检验方案与抽样",
                path: "/qms/inspect-plans",
                component: "quality/plans/InspectPlansPage",
                icon: "AuditOutlined",
                permissionCode: QmsEnginePermissions.PlanSelect,
                sort: 1,
                buttons:
                [
                    ("新建方案", QmsEnginePermissions.PlanCreate, 1),
                    ("编辑方案", QmsEnginePermissions.PlanUpdate, 2),
                    ("删除方案", QmsEnginePermissions.PlanDelete, 3),
                    ("审核生效", QmsEnginePermissions.PlanAudit, 4),
                    ("失效方案", QmsEnginePermissions.PlanInvalidate, 5),
                    ("抽样试算", QmsEnginePermissions.SamplingCalculate, 6)
                ],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(plansMenu.Id);
            allSeededMenuIds.AddRange(planButtons.Select(b => b.Id));

            var (gateMenu, gateButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: qmsDir.Id,
                title: "质量门禁与审计",
                path: "/qms/gate-logs",
                component: "quality/plans/GateLogsPage",
                icon: "SafetyCertificateOutlined",
                permissionCode: QmsEnginePermissions.GateSelect,
                sort: 2,
                buttons:
                [
                    ("管理门禁豁免", QmsEnginePermissions.GateManage, 1),
                    ("执行门禁校验", QmsEnginePermissions.GateCheck, 2)
                ],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(gateMenu.Id);
            allSeededMenuIds.AddRange(gateButtons.Select(b => b.Id));

            var tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .Select(t => t.Id)
                .ToListAsync(ct);

            foreach (var tenantId in tenantIds.Where(id => id > 0).Distinct())
            {
                await GrantMenusAsync(db, tenantId, allSeededMenuIds, now, ct);
            }
        }
    }

    private static async Task<SysMenu> EnsureQmsDirectoryMenuAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.ParentId == 0 && m.Type == MenuType.Directory && (m.Path == "/qms" || m.Title == "质量管理"))
            .FirstAsync(ct);

        if (existing is not null)
        {
            return existing;
        }

        var dir = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = 0,
            Type = MenuType.Directory,
            Title = "质量管理",
            Path = "/qms",
            Component = null,
            Icon = "SafetyCertificateOutlined",
            PermissionCode = null,
            Sort = 45,
            Visible = true,
            KeepAlive = false,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(dir).ExecuteCommandAsync(ct);
        return dir;
    }

    private static async Task<(SysMenu PageMenu, List<SysMenu> Buttons)> EnsureMenuAndButtonsAsync(
        ISqlSugarClient db,
        long parentId,
        string title,
        string path,
        string component,
        string icon,
        string permissionCode,
        int sort,
        (string Title, string Code, int Sort)[] buttons,
        DateTime now,
        CancellationToken ct)
    {
        var pageMenu = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && (m.Path == path || m.PermissionCode == permissionCode))
            .FirstAsync(ct);

        if (pageMenu is null)
        {
            pageMenu = new SysMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                ParentId = parentId,
                Type = MenuType.Menu,
                Title = title,
                Path = path,
                Component = component,
                Icon = icon,
                PermissionCode = permissionCode,
                Sort = sort,
                Visible = true,
                KeepAlive = true,
                Client = MenuClient.Web,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(pageMenu).ExecuteCommandAsync(ct);
        }

        var existingButtons = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.ParentId == pageMenu.Id && m.Type == MenuType.Button)
            .ToListAsync(ct);

        var existingByCode = existingButtons
            .Where(b => !string.IsNullOrWhiteSpace(b.PermissionCode))
            .ToDictionary(b => b.PermissionCode!, StringComparer.Ordinal);

        var resultButtons = new List<SysMenu>(buttons.Length);
        var toInsert = new List<SysMenu>();

        foreach (var (btnTitle, btnCode, btnSort) in buttons)
        {
            if (existingByCode.TryGetValue(btnCode, out var existingBtn))
            {
                resultButtons.Add(existingBtn);
                continue;
            }

            var btn = new SysMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                ParentId = pageMenu.Id,
                Type = MenuType.Button,
                Title = btnTitle,
                PermissionCode = btnCode,
                Sort = btnSort,
                Visible = false,
                KeepAlive = false,
                Client = MenuClient.Web,
                CreatedAt = now,
                UpdatedAt = now
            };
            toInsert.Add(btn);
            resultButtons.Add(btn);
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }

        return (pageMenu, resultButtons);
    }

    private static async Task GrantMenusAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyList<long> menuIds,
        DateTime now,
        CancellationToken ct)
    {
        var existingTenantMenus = (await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenantId && menuIds.Contains(tm.MenuId) && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(ct))
            .ToHashSet();

        var tenantGrants = menuIds
            .Where(id => !existingTenantMenus.Contains(id))
            .Select(id => new SysTenantMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                MenuId = id,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (tenantGrants.Count > 0)
        {
            await db.Insertable(tenantGrants).ExecuteCommandAsync(ct);
        }

        var adminUserIds = await db.Queryable<SysUser>()
            .Where(u => u.TenantId == tenantId && u.IsTenantAdmin && !u.IsDeleted)
            .Select(u => u.Id)
            .ToListAsync(ct);

        var userRoleIds = adminUserIds.Count > 0
            ? await db.Queryable<SysUserRole>()
                .Where(ur => ur.TenantId == tenantId && adminUserIds.Contains(ur.UserId) && !ur.IsDeleted)
                .Select(ur => ur.RoleId)
                .ToListAsync(ct)
            : [];

        var namedRoleIds = await db.Queryable<SysRole>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted && (r.Code == "admin" || r.Code == "tenant_admin" || r.Code == "super_admin"))
            .Select(r => r.Id)
            .ToListAsync(ct);

        var adminRoleIds = userRoleIds.Concat(namedRoleIds).Distinct().ToList();
        if (adminRoleIds.Count == 0)
        {
            return;
        }

        var existingRoleMenus = (await db.Queryable<SysRoleMenu>()
                .Where(rm => rm.TenantId == tenantId && adminRoleIds.Contains(rm.RoleId) && menuIds.Contains(rm.MenuId) && !rm.IsDeleted)
                .Select(rm => new { rm.RoleId, rm.MenuId })
                .ToListAsync(ct))
            .Select(x => (x.RoleId, x.MenuId))
            .ToHashSet();

        var roleGrants = new List<SysRoleMenu>();
        foreach (var roleId in adminRoleIds)
        {
            foreach (var menuId in menuIds)
            {
                if (!existingRoleMenus.Contains((roleId, menuId)))
                {
                    roleGrants.Add(new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = roleId,
                        MenuId = menuId,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
            }
        }

        if (roleGrants.Count > 0)
        {
            await db.Insertable(roleGrants).ExecuteCommandAsync(ct);
        }
    }
}
