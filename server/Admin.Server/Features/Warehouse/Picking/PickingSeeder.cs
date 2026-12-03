using Admin.Framework.Persistence;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Picking.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Picking;

/// <summary>
/// 拣货与波次管理模块幂等种子数据：
/// 1) 目录菜单「拣货波次」（<c>/wms</c>）及子菜单「拣货单管理」（<c>/wms/pick-lists</c>）、「波次管理」（<c>/wms/waves</c>）与标准按钮权限；
/// 2) PDA 移动菜单入口「拣货打包」（<c>/work/picking</c>）；
/// 3) 3 条编号规则（拣货单 / 波次 / 打包箱号）；
/// 4) 面向全部活跃租户与管理员角色的授权。
/// </summary>
public static class PickingSeeder
{
    public const string RootDirectoryPath = "/wms";
    public const string RootDirectoryTitle = "波次拣货";
    public const int RootDirectorySort = 47;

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

        var pickMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "拣货单管理",
            path: "/wms/pick-lists",
            component: "warehouse/picking/pick-lists",
            icon: "OrderedListOutlined",
            permissionCode: PickingPermissions.PickSelect,
            sort: 1,
            visible: true,
            client: MenuClient.Web,
            now: now,
            ct: ct);
        ids.Add(pickMenu.Id);

        var pickBtns = new (string Title, string Perm, int Sort)[]
        {
            ("生成拣货单", PickingPermissions.PickCreate, 1),
            ("拣货下达/作业/打包", PickingPermissions.PickUpdate, 2),
            ("取消拣货单", PickingPermissions.PickOther, 3)
        };
        foreach (var (title, perm, sort) in pickBtns)
        {
            var btn = await EnsureButtonAsync(db, pickMenu.Id, title, perm, sort, now, ct);
            ids.Add(btn.Id);
        }

        var waveMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "波次管理",
            path: "/wms/waves",
            component: "warehouse/picking/waves",
            icon: "ClusterOutlined",
            permissionCode: PickingPermissions.WaveSelect,
            sort: 2,
            visible: true,
            client: MenuClient.Web,
            now: now,
            ct: ct);
        ids.Add(waveMenu.Id);

        var waveBtns = new (string Title, string Perm, int Sort)[]
        {
            ("创建波次", PickingPermissions.WaveCreate, 1),
            ("释放/拆分波次", PickingPermissions.WaveUpdate, 2),
            ("回退/取消波次", PickingPermissions.WaveOther, 3)
        };
        foreach (var (title, perm, sort) in waveBtns)
        {
            var btn = await EnsureButtonAsync(db, waveMenu.Id, title, perm, sort, now, ct);
            ids.Add(btn.Id);
        }

        var pdaPickMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "拣货打包",
            path: "/work/picking",
            component: "PickingWorkPage",
            icon: "ShoppingCartOutlined",
            permissionCode: null,
            sort: 3,
            visible: true,
            client: MenuClient.Mobile,
            now: now,
            ct: ct);
        ids.Add(pdaPickMenu.Id);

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
        var specs = new (string Code, string Name, string Pattern)[]
        {
            (PickingNumberRules.PickList, "拣货单编号", PickingNumberRules.DefaultPickPattern),
            (PickingNumberRules.Wave, "波次编号", PickingNumberRules.DefaultWavePattern),
            (PickingNumberRules.PackRecord, "打包箱号", PickingNumberRules.DefaultPackPattern)
        };

        var codes = specs.Select(s => s.Code).ToList();
        var existing = (await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && codes.Contains(r.Code))
                .Select(r => r.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = specs
            .Where(s => !existing.Contains(s.Code))
            .Select(s => new SysSerialRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = s.Code,
                Name = s.Name,
                Pattern = s.Pattern,
                ResetBy = SerialResetBy.Day,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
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
                .ToListAsync(ct))
            .Select(rm => (rm.RoleId, rm.MenuId))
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
