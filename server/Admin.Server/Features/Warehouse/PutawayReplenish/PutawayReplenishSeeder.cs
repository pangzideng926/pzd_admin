using Admin.Framework.Persistence;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.PutawayReplenish;

/// <summary>
/// 上架策略与补货管理幂等种子数据（S2 B2-01 / B2-02）：
/// 1) 播种菜单「上架策略」（<c>/wms/putaway-rules</c>）、「补货管理」（<c>/wms/replenishment</c>）与权限码（<c>wms:putaway:*</c>、<c>wms:replenish:*</c>）；
/// 2) 播种 PDA 菜单入口「上架与补货」（<c>/work/putaway-replenish</c>）；
/// 3) 播种补货任务单编号规则（<c>wms_replenish_task_no</c>）；
/// 4) 面向全部活跃租户与管理员角色授权。
/// </summary>
public static class PutawayReplenishSeeder
{
    public const string RootDirectoryPath = "/wms";
    public const string RootDirectoryTitle = "波次拣货";
    public const int RootDirectorySort = 47;

    public const string PutawayMenuPath = "/wms/putaway-rules";
    public const string PutawayComponent = "warehouse/putaway-replenish/putaway-rules";

    public const string ReplenishMenuPath = "/wms/replenishment";
    public const string ReplenishComponent = "warehouse/putaway-replenish/replenishment";

    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var menuIds = await EnsureMenusAsync(db, now, ct);

            var tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted && t.Status == 1)
                .Select(t => t.Id)
                .ToListAsync(ct);

            if (tenantIds.Count == 0)
            {
                tenantIds = await db.Queryable<SysTenant>()
                    .Where(t => !t.IsDeleted)
                    .Select(t => t.Id)
                    .ToListAsync(ct);
            }

            if (tenantIds.Count == 0)
            {
                tenantIds = [0L];
            }

            foreach (var tenantId in tenantIds.Distinct())
            {
                if (tenantId <= 0) continue;
                await GrantMenusToTenantAndAdminRolesAsync(db, tenantId, menuIds, now, ct);
                await EnsureSerialRulesAsync(db, tenantId, now, ct);
            }
        }
    }

    private static async Task<List<long>> EnsureMenusAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var ids = new List<long>();

        var dir = await EnsureMenuByPathAsync(
            db,
            parentId: 0,
            type: MenuType.Directory,
            title: RootDirectoryTitle,
            path: RootDirectoryPath,
            component: null,
            icon: "SendOutlined",
            permissionCode: null,
            sort: RootDirectorySort,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        ids.Add(dir.Id);

        var putawayMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "上架策略",
            path: PutawayMenuPath,
            component: PutawayComponent,
            icon: "VerticalAlignTopOutlined",
            permissionCode: PutawayReplenishPermissions.PutawaySelect,
            sort: 4,
            visible: true,
            client: MenuClient.Web,
            now: now,
            ct: ct);
        ids.Add(putawayMenu.Id);

        var putawayBtns = new (string Title, string Perm, int Sort)[]
        {
            ("新增上架规则", PutawayReplenishPermissions.PutawayCreate, 1),
            ("维护规则/上架确认", PutawayReplenishPermissions.PutawayUpdate, 2),
            ("删除上架规则", PutawayReplenishPermissions.PutawayDelete, 3)
        };
        foreach (var (title, perm, sort) in putawayBtns)
        {
            var btn = await EnsureButtonAsync(db, putawayMenu.Id, title, perm, sort, now, ct);
            ids.Add(btn.Id);
        }

        var replenishMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "补货管理",
            path: ReplenishMenuPath,
            component: ReplenishComponent,
            icon: "RetweetOutlined",
            permissionCode: PutawayReplenishPermissions.ReplenishSelect,
            sort: 5,
            visible: true,
            client: MenuClient.Web,
            now: now,
            ct: ct);
        ids.Add(replenishMenu.Id);

        var replenishBtns = new (string Title, string Perm, int Sort)[]
        {
            ("新增补货规则/扫描补货", PutawayReplenishPermissions.ReplenishCreate, 1),
            ("维护补货规则/执行补货", PutawayReplenishPermissions.ReplenishUpdate, 2),
            ("删除补货规则", PutawayReplenishPermissions.ReplenishDelete, 3),
            ("取消补货任务", PutawayReplenishPermissions.ReplenishOther, 4)
        };
        foreach (var (title, perm, sort) in replenishBtns)
        {
            var btn = await EnsureButtonAsync(db, replenishMenu.Id, title, perm, sort, now, ct);
            ids.Add(btn.Id);
        }

        var pdaMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "上架与补货",
            path: "/work/putaway-replenish",
            component: "PutawayReplenishWorkPage",
            icon: "SwapOutlined",
            permissionCode: null,
            sort: 6,
            visible: true,
            client: MenuClient.Mobile,
            now: now,
            ct: ct);
        ids.Add(pdaMenu.Id);

        return ids;
    }

    private static async Task<SysMenu> EnsureMenuByPathAsync(
        ISqlSugarClient db,
        long parentId,
        MenuType type,
        string title,
        string path,
        string? component,
        string? icon,
        string? permissionCode,
        int sort,
        bool visible,
        MenuClient client,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == type && m.Path == path)
            .FirstAsync(ct);

        if (existing is not null)
        {
            if (existing.Client != client)
            {
                existing.Client = client;
                existing.UpdatedAt = now;
                await db.Updateable(existing)
                    .UpdateColumns(m => new { m.Client, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
            return existing;
        }

        var menu = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = parentId,
            Type = type,
            Title = title,
            Path = path,
            Component = component,
            Icon = icon,
            PermissionCode = permissionCode,
            Sort = sort,
            Visible = visible,
            KeepAlive = false,
            Client = client,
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
            .Where(m => !m.IsDeleted && m.Type == MenuType.Button && m.PermissionCode == permissionCode)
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

    private static async Task EnsureSerialRulesAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var exists = await db.Queryable<SysSerialRule>()
            .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.Code == PutawayReplenishNumberRules.ReplenishTask, ct);

        if (!exists)
        {
            await db.Insertable(new SysSerialRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = PutawayReplenishNumberRules.ReplenishTask,
                Name = "补货任务单编号",
                Pattern = PutawayReplenishNumberRules.DefaultReplenishTaskPattern,
                ResetBy = SerialResetBy.Day,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync(ct);
        }
    }

    private static async Task GrantMenusToTenantAndAdminRolesAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyList<long> menuIds,
        DateTime now,
        CancellationToken ct)
    {
        var distinctMenuIds = menuIds.Distinct().ToList();
        if (distinctMenuIds.Count == 0) return;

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

        var adminRoleIds = new HashSet<long>();
        if (adminUserIds.Count > 0)
        {
            var urRoleIds = await db.Queryable<SysUserRole>()
                .Where(ur => ur.TenantId == tenantId && adminUserIds.Contains(ur.UserId) && !ur.IsDeleted)
                .Select(ur => ur.RoleId)
                .ToListAsync(ct);
            foreach (var rid in urRoleIds) adminRoleIds.Add(rid);
        }

        var namedAdminRoleIds = await db.Queryable<SysRole>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted
                     && (r.Code == "admin" || r.Code == "tenant_admin" || r.Code == "super_admin"))
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var rid in namedAdminRoleIds) adminRoleIds.Add(rid);

        if (adminRoleIds.Count == 0) return;

        var roleIdList = adminRoleIds.ToList();
        var existingRoleMenus = (await db.Queryable<SysRoleMenu>()
                .Where(rm => rm.TenantId == tenantId
                          && roleIdList.Contains(rm.RoleId)
                          && distinctMenuIds.Contains(rm.MenuId)
                          && !rm.IsDeleted)
                .Select(rm => new { rm.RoleId, rm.MenuId })
                .ToListAsync(ct))
            .Select(x => (x.RoleId, x.MenuId))
            .ToHashSet();

        var roleGrants = new List<SysRoleMenu>();
        foreach (var roleId in roleIdList)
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
}
