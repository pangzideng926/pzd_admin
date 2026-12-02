using Admin.Framework.Persistence;
using Admin.Server.Features.Inventory.Entities;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Inventory;

/// <summary>
/// 库存中心幂等种子器：
/// 1. 幂等创建“库存中心”目录及 6 个子菜单和按钮权限，并授予全租户及管理员角色；
/// 2. 为各租户预置 <c>inv_change_type</c> 16 种变动类型字典及方向/分类标记。
/// </summary>
public static class InventorySeeder
{
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;

            var menuIds = await EnsureMenusAsync(db, now, ct);

            var tenants = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            var tenantIds = tenants.Count > 0 ? tenants.Select(t => t.Id).ToList() : [0L];

            foreach (var tenantId in tenantIds)
            {
                if (tenantId > 0)
                {
                    await GrantMenusToTenantAndAdminRolesAsync(db, tenantId, menuIds, now, ct);
                    await EnsureChangeTypeDictAsync(db, tenantId, now, ct);
                }
            }
        }
    }

    private static async Task<List<long>> EnsureMenusAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var grantedMenuIds = new List<long>();

        var dir = await EnsureMenuByPathAsync(
            db,
            parentId: 0,
            type: MenuType.Directory,
            title: "库存中心",
            path: "/inventory",
            component: null,
            icon: "DatabaseOutlined",
            permissionCode: null,
            sort: 40,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(dir.Id);

        var balancesMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "现存量",
            path: "/inventory/balances",
            component: "inventory/balances",
            icon: "AppstoreOutlined",
            permissionCode: "inv:balance:select",
            sort: 1,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(balancesMenu.Id);

        var ledgerMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "库存流水",
            path: "/inventory/ledger",
            component: "inventory/ledger",
            icon: "UnorderedListOutlined",
            permissionCode: "inv:ledger:select",
            sort: 2,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(ledgerMenu.Id);

        var locksMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "锁定管理",
            path: "/inventory/locks",
            component: "inventory/locks",
            icon: "LockOutlined",
            permissionCode: "inv:lock:select",
            sort: 3,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(locksMenu.Id);

        var lockBtn = await EnsureButtonAsync(db, locksMenu.Id, "加锁解锁", "inv:lock:update", 1, now, ct);
        grantedMenuIds.Add(lockBtn.Id);

        var fifoMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "越序记录",
            path: "/inventory/fifo-violations",
            component: "inventory/fifo-violations",
            icon: "AlertOutlined",
            permissionCode: "inv:fifo:select",
            sort: 4,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(fifoMenu.Id);

        var fifoButtons = new (string Title, string PermissionCode, int Sort)[]
        {
            ("导出", "inv:fifo:export", 1),
            ("更多操作", "inv:fifo:other", 2),
            ("越序放行授权", "inv:fifo:action:override", 3)
        };
        foreach (var (title, permCode, sort) in fifoButtons)
        {
            var btn = await EnsureButtonAsync(db, fifoMenu.Id, title, permCode, sort, now, ct);
            grantedMenuIds.Add(btn.Id);
        }

        var checksMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "一致性核对",
            path: "/inventory/checks",
            component: "inventory/checks",
            icon: "CheckCircleOutlined",
            permissionCode: "inv:check:select",
            sort: 5,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(checksMenu.Id);

        var checkBtn = await EnsureButtonAsync(db, checksMenu.Id, "执行核对", "inv:check:other", 1, now, ct);
        grantedMenuIds.Add(checkBtn.Id);

        var traceMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "库存追溯",
            path: "/inventory/trace",
            component: "inventory/trace",
            icon: "BranchesOutlined",
            permissionCode: "inv:trace:select",
            sort: 6,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(traceMenu.Id);

        return grantedMenuIds;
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
            var changed = existing.ParentId != parentId
                || existing.Title != title
                || existing.Component != component
                || existing.Icon != icon
                || existing.PermissionCode != permissionCode
                || existing.Sort != sort
                || existing.Visible != visible
                || existing.Client != client;

            if (changed)
            {
                existing.ParentId = parentId;
                existing.Title = title;
                existing.Component = component;
                existing.Icon = icon;
                existing.PermissionCode = permissionCode;
                existing.Sort = sort;
                existing.Visible = visible;
                existing.Client = client;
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

        var entity = new SysMenu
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
        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return entity;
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
            if (existing.Title != title || existing.Sort != sort || existing.Client != MenuClient.All)
            {
                existing.Title = title;
                existing.Sort = sort;
                existing.Client = MenuClient.All;
                existing.UpdatedAt = now;

                await db.Updateable(existing)
                    .UpdateColumns(m => new { m.Title, m.Sort, m.Client, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }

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
            .Where(r => r.TenantId == tenantId && !r.IsDeleted && (r.Code == "admin" || r.Code == "tenant_admin"))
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

    private static async Task EnsureChangeTypeDictAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("sys_dict_type", false)
            || !db.DbMaintenance.IsAnyTable("sys_dict_data", false))
        {
            return;
        }

        var dictType = await db.Queryable<SysDictType>()
            .Where(d => d.TenantId == tenantId && d.Code == "inv_change_type" && !d.IsDeleted)
            .FirstAsync(ct);

        if (dictType is null)
        {
            dictType = new SysDictType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = "inv_change_type",
                Name = "库存变动类型",
                Status = 1,
                Remark = "库存流水变动类型与方向分类（Spec §11.4）",
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(dictType).ExecuteCommandAsync(ct);
        }

        var items = new (string Label, string Value, string Color, string Remark, int Sort)[]
        {
            ("采购入库", InventoryChangeTypes.PurchaseInbound, "green", "direction:in;category:入库", 1),
            ("暂收入库", InventoryChangeTypes.TempReceiveInbound, "cyan", "direction:in;category:入库", 2),
            ("检验入库", InventoryChangeTypes.InspectInbound, "green", "direction:in;category:入库", 3),
            ("采购退货出库", InventoryChangeTypes.PurchaseReturnOutbound, "orange", "direction:out;category:出库", 4),
            ("销售出库", InventoryChangeTypes.SalesOutbound, "blue", "direction:out;category:出库", 5),
            ("销售退货入库", InventoryChangeTypes.SalesReturnInbound, "purple", "direction:in;category:入库", 6),
            ("其他入库", InventoryChangeTypes.OtherInbound, "geekblue", "direction:in;category:入库", 7),
            ("其他出库", InventoryChangeTypes.OtherOutbound, "volcano", "direction:out;category:出库", 8),
            ("报废出库", InventoryChangeTypes.ScrapOutbound, "red", "direction:out;category:出库", 9),
            ("报废转入", InventoryChangeTypes.ScrapTransferIn, "magenta", "direction:in;category:内部转移", 10),
            ("移库移出", InventoryChangeTypes.MoveOut, "gold", "direction:out;category:内部转移", 11),
            ("移库移入", InventoryChangeTypes.MoveIn, "lime", "direction:in;category:内部转移", 12),
            ("调拨出库", InventoryChangeTypes.TransferOut, "gold", "direction:out;category:内部转移", 13),
            ("调拨入库", InventoryChangeTypes.TransferIn, "lime", "direction:in;category:内部转移", 14),
            ("盘盈", InventoryChangeTypes.StocktakeGain, "green", "direction:in;category:盘点", 15),
            ("盘亏", InventoryChangeTypes.StocktakeLoss, "red", "direction:out;category:盘点", 16),
            ("期初入库", InventoryChangeTypes.OpeningInbound, "blue", "direction:in;category:期初", 17)
        };

        var existingValues = (await db.Queryable<SysDictData>()
                .Where(d => d.TenantId == tenantId && d.DictTypeId == dictType.Id && !d.IsDeleted)
                .Select(d => d.Value)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = items
            .Where(i => !existingValues.Contains(i.Value))
            .Select(i => new SysDictData
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                DictTypeId = dictType.Id,
                Label = i.Label,
                Value = i.Value,
                TagColor = i.Color,
                Remark = i.Remark,
                Sort = i.Sort,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }
    }
}
