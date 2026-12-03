using Admin.Framework.Persistence;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop;

/// <summary>
/// S8 质量闭环（NC/CAPA、供应商质量绩效、质量统计报表）菜单与权限种子。
/// </summary>
public static class QmsClosedLoopSeeder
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

            var (ncCapaMenu, ncCapaButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: qmsDir.Id,
                title: "质量异常与CAPA",
                path: "/qms/nc-capa",
                component: "quality/closed-loop/NcCapaPage",
                icon: "AlertOutlined",
                permissionCode: QmsClosedLoopPermissions.NcSelect,
                sort: 3,
                buttons:
                [
                    ("新建异常单", QmsClosedLoopPermissions.NcCreate, 1),
                    ("编辑异常单", QmsClosedLoopPermissions.NcUpdate, 2),
                    ("异常单处置", QmsClosedLoopPermissions.NcDispose, 3),
                    ("关闭异常单", QmsClosedLoopPermissions.NcClose, 4),
                    ("升级CAPA", QmsClosedLoopPermissions.NcEscalate, 5),
                    ("查看CAPA", QmsClosedLoopPermissions.CapaSelect, 6),
                    ("新建CAPA", QmsClosedLoopPermissions.CapaCreate, 7),
                    ("编辑与推进CAPA", QmsClosedLoopPermissions.CapaUpdate, 8),
                    ("验证CAPA", QmsClosedLoopPermissions.CapaVerify, 9),
                    ("关闭CAPA", QmsClosedLoopPermissions.CapaClose, 10),
                    ("扫描CAPA超期", QmsClosedLoopPermissions.CapaScanOverdue, 11)
                ],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(ncCapaMenu.Id);
            allSeededMenuIds.AddRange(ncCapaButtons.Select(b => b.Id));

            var (supplierMenu, supplierButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: qmsDir.Id,
                title: "供应商质量绩效",
                path: "/qms/supplier-quality",
                component: "quality/closed-loop/SupplierQualityPage",
                icon: "TrophyOutlined",
                permissionCode: QmsClosedLoopPermissions.SupplierQualitySelect,
                sort: 4,
                buttons:
                [
                    ("计算供应商绩效", QmsClosedLoopPermissions.SupplierQualityCalculate, 1),
                    ("准入暂停控制", QmsClosedLoopPermissions.SupplierQualitySuspend, 2)
                ],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(supplierMenu.Id);
            allSeededMenuIds.AddRange(supplierButtons.Select(b => b.Id));

            var (reportMenu, reportButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: qmsDir.Id,
                title: "质量统计与帕累托",
                path: "/qms/reports",
                component: "quality/closed-loop/QualityReportsPage",
                icon: "BarChartOutlined",
                permissionCode: QmsClosedLoopPermissions.ReportSelect,
                sort: 5,
                buttons: [],
                now: now,
                ct: ct);

            allSeededMenuIds.Add(reportMenu.Id);
            allSeededMenuIds.AddRange(reportButtons.Select(b => b.Id));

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
