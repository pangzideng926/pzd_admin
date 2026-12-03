using Admin.Framework.Persistence;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Mes;

/// <summary>
/// MES 模块菜单与按钮权限幂等种子器（B3-03）。
/// </summary>
public static class MesSeeder
{
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var mesDir = await EnsureMesDirectoryMenuAsync(db, now, ct);

            var allSeededMenuIds = new List<long> { mesDir.Id };

            var (wcMenu, wcButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: mesDir.Id,
                title: "工作中心",
                path: "/mes/work-centers",
                component: "mes/work-centers",
                icon: "ClusterOutlined",
                permissionCode: MesPermissions.WorkCenterSelect,
                sort: 13,
                buttons:
                [
                    ("新增工作中心", MesPermissions.WorkCenterCreate, 1),
                    ("编辑工作中心", MesPermissions.WorkCenterUpdate, 2),
                    ("删除工作中心", MesPermissions.WorkCenterDelete, 3)
                ],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(wcMenu.Id);
            allSeededMenuIds.AddRange(wcButtons.Select(b => b.Id));

            var (shiftMenu, shiftButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: mesDir.Id,
                title: "班次日历",
                path: "/mes/shifts",
                component: "mes/shifts",
                icon: "CalendarOutlined",
                permissionCode: MesPermissions.ShiftSelect,
                sort: 14,
                buttons:
                [
                    ("新增班次", MesPermissions.ShiftCreate, 1),
                    ("编辑班次", MesPermissions.ShiftUpdate, 2),
                    ("删除班次", MesPermissions.ShiftDelete, 3)
                ],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(shiftMenu.Id);
            allSeededMenuIds.AddRange(shiftButtons.Select(b => b.Id));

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

    private static async Task<SysMenu> EnsureMesDirectoryMenuAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.ParentId == 0 && m.Type == MenuType.Directory && (m.Path == "/mes" || m.Title == "生产制造"))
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
            Title = "生产制造",
            Path = "/mes",
            Component = null,
            Icon = "ToolOutlined",
            PermissionCode = null,
            Sort = 25,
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
            .Where(m => !m.IsDeleted && (m.PermissionCode == permissionCode || m.Path == path))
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
        var distinctMenuIds = menuIds.Distinct().ToList();
        var existingTenantMenus = (await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenantId && distinctMenuIds.Contains(tm.MenuId) && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(ct))
            .ToHashSet();

        var tenantGrants = distinctMenuIds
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
            return;

        var existingRoleMenus = (await db.Queryable<SysRoleMenu>()
                .Where(rm => rm.TenantId == tenantId
                             && adminRoleIds.Contains(rm.RoleId)
                             && distinctMenuIds.Contains(rm.MenuId)
                             && !rm.IsDeleted)
                .Select(rm => new { rm.RoleId, rm.MenuId })
                .ToListAsync(ct))
            .Select(x => (x.RoleId, x.MenuId))
            .ToHashSet();

        var roleGrants = new List<SysRoleMenu>();
        foreach (var rid in adminRoleIds)
        {
            foreach (var mid in distinctMenuIds)
            {
                if (!existingRoleMenus.Contains((rid, mid)))
                {
                    roleGrants.Add(new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = rid,
                        MenuId = mid,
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
