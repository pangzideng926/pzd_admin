using Admin.Framework.Persistence;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点与库存报表幂等种子数据（B2-03 / B2-04）：
/// 1) 播种菜单 <c>/wms/cycle-count</c>（挂入 <c>/stk</c> 盘点管理目录）与 <c>/inventory/reports</c>（挂入 <c>/inventory</c> 库存中心目录）；
/// 2) 播种对应按钮权限编码（<c>wms:cycle_count:*</c>、<c>inv:report:*</c>）；
/// 3) 授予全活跃租户与管理员角色权限；
/// 4) 为各租户预置默认 ABC 循环盘点规则（A=7天/B=30天/C=90天）。
/// </summary>
public static class CycleCountSeeder
{
    public const string CycleCountMenuPath = "/wms/cycle-count";
    public const string CycleCountComponent = "warehouse/cycle-count";

    public const string InventoryReportsMenuPath = "/inventory/reports";
    public const string InventoryReportsComponent = "inventory/reports";
    public const string ReportSelectPermission = "inv:report:select";
    public const string ReportExportPermission = "inv:report:export";

    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var grantedMenuIds = await EnsureMenusAsync(db, now, ct);

            var tenants = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            var tenantIds = tenants.Count > 0 ? tenants.Select(t => t.Id).ToList() : [0L];

            foreach (var tenantId in tenantIds.Distinct())
            {
                if (tenantId <= 0)
                {
                    continue;
                }

                await GrantMenusToTenantAndAdminRolesAsync(db, tenantId, grantedMenuIds, now, ct);
                await EnsureDefaultRulesAsync(db, tenantId, now, ct);
            }
        }
    }

    private static async Task<List<long>> EnsureMenusAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var ids = new List<long>();

        // 1. 盘点管理目录 + 循环盘点菜单
        var stkDir = await EnsureDirectoryMenuAsync(
            db,
            path: "/stk",
            title: "盘点管理",
            icon: "AuditOutlined",
            sort: 49,
            now: now,
            ct: ct);
        ids.Add(stkDir.Id);

        var cycleMenu = await EnsureMenuByPathAsync(
            db,
            parentId: stkDir.Id,
            title: "循环盘点",
            path: CycleCountMenuPath,
            component: CycleCountComponent,
            icon: "SyncOutlined",
            permissionCode: CycleCountPermissions.Select,
            sort: 4,
            now: now,
            ct: ct);
        ids.Add(cycleMenu.Id);

        ids.Add((await EnsureButtonAsync(db, cycleMenu.Id, "维护ABC与策略", CycleCountPermissions.Update, 1, now, ct)).Id);
        ids.Add((await EnsureButtonAsync(db, cycleMenu.Id, "生成计划与复盘", CycleCountPermissions.Generate, 2, now, ct)).Id);

        // 2. 库存中心目录 + 库存分析报表菜单
        var invDir = await EnsureDirectoryMenuAsync(
            db,
            path: "/inventory",
            title: "库存中心",
            icon: "DatabaseOutlined",
            sort: 40,
            now: now,
            ct: ct);
        ids.Add(invDir.Id);

        var reportsMenu = await EnsureMenuByPathAsync(
            db,
            parentId: invDir.Id,
            title: "库存报表",
            path: InventoryReportsMenuPath,
            component: InventoryReportsComponent,
            icon: "BarChartOutlined",
            permissionCode: ReportSelectPermission,
            sort: 7,
            now: now,
            ct: ct);
        ids.Add(reportsMenu.Id);

        ids.Add((await EnsureButtonAsync(db, reportsMenu.Id, "导出报表", ReportExportPermission, 1, now, ct)).Id);

        return ids;
    }

    private static async Task<SysMenu> EnsureDirectoryMenuAsync(
        ISqlSugarClient db,
        string path,
        string title,
        string icon,
        int sort,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == path)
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
            Title = title,
            Path = path,
            Icon = icon,
            PermissionCode = null,
            Sort = sort,
            Visible = true,
            KeepAlive = false,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(dir).ExecuteCommandAsync(ct);
        return dir;
    }

    private static async Task<SysMenu> EnsureMenuByPathAsync(
        ISqlSugarClient db,
        long parentId,
        string title,
        string path,
        string component,
        string icon,
        string permissionCode,
        int sort,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Menu && (m.Path == path || m.PermissionCode == permissionCode))
            .FirstAsync(ct);

        if (existing is not null)
        {
            if (existing.ParentId != parentId
                || existing.Title != title
                || existing.Component != component
                || existing.PermissionCode != permissionCode)
            {
                existing.ParentId = parentId;
                existing.Title = title;
                existing.Component = component;
                existing.Icon = icon;
                existing.PermissionCode = permissionCode;
                existing.Sort = sort;
                existing.Visible = true;
                existing.Client = MenuClient.All;
                existing.UpdatedAt = now;

                await db.Updateable(existing)
                    .UpdateColumns(m => new
                    {
                        m.ParentId,
                        m.Title,
                        m.Component,
                        m.Icon,
                        m.PermissionCode,
                        m.Sort,
                        m.Visible,
                        m.Client,
                        m.UpdatedAt
                    })
                    .ExecuteCommandAsync(ct);
            }
            return existing;
        }

        var menu = new SysMenu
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
            KeepAlive = false,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(menu).ExecuteCommandAsync(ct);
        return menu;
    }

    private static async Task<SysMenu> EnsureButtonAsync(
        ISqlSugarClient db,
        long parentId,
        string title,
        string permissionCode,
        int sort,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.ParentId == parentId && m.Type == MenuType.Button && m.PermissionCode == permissionCode)
            .FirstAsync(ct);

        if (existing is not null)
        {
            return existing;
        }

        var btn = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = parentId,
            Type = MenuType.Button,
            Title = title,
            PermissionCode = permissionCode,
            Sort = sort,
            Visible = false,
            KeepAlive = false,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(btn).ExecuteCommandAsync(ct);
        return btn;
    }

    private static async Task GrantMenusToTenantAndAdminRolesAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyList<long> menuIds,
        DateTime now,
        CancellationToken ct)
    {
        var distinctMenuIds = menuIds.Distinct().ToList();
        if (distinctMenuIds.Count == 0)
        {
            return;
        }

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

        var namedAdminRoleIds = await db.Queryable<SysRole>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted
                     && (r.Code == "admin" || r.Code == "tenant_admin" || r.Code == "super_admin"))
            .Select(r => r.Id)
            .ToListAsync(ct);

        var adminRoleIds = userRoleIds.Concat(namedAdminRoleIds).Distinct().ToList();
        if (adminRoleIds.Count == 0)
        {
            return;
        }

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
        foreach (var roleId in adminRoleIds)
        {
            foreach (var menuId in distinctMenuIds)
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

    private static async Task EnsureDefaultRulesAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable(CycleCountTables.CycleCountRule, false))
        {
            return;
        }

        var anyExisting = await db.Queryable<WmsCycleCountRule>()
            .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted, ct);
        if (anyExisting)
        {
            return;
        }

        var defaults = new[]
        {
            new WmsCycleCountRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RuleName = "A类高频物料周盘策略",
                WarehouseId = null,
                AbcClass = CycleCountAbcClasses.A,
                CycleDays = 7,
                MaxItemsPerPlan = 50,
                VarianceThresholdQty = 2m,
                VarianceThresholdPct = 0.02m,
                Enabled = true,
                CreatedAt = now,
                UpdatedAt = now
            },
            new WmsCycleCountRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RuleName = "B类常规物料月盘策略",
                WarehouseId = null,
                AbcClass = CycleCountAbcClasses.B,
                CycleDays = 30,
                MaxItemsPerPlan = 50,
                VarianceThresholdQty = 5m,
                VarianceThresholdPct = 0.05m,
                Enabled = true,
                CreatedAt = now,
                UpdatedAt = now
            },
            new WmsCycleCountRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                RuleName = "C类低频物料季盘策略",
                WarehouseId = null,
                AbcClass = CycleCountAbcClasses.C,
                CycleDays = 90,
                MaxItemsPerPlan = 100,
                VarianceThresholdQty = 10m,
                VarianceThresholdPct = 0.10m,
                Enabled = true,
                CreatedAt = now,
                UpdatedAt = now
            }
        };

        await db.Insertable(defaults).ExecuteCommandAsync(ct);
    }
}
