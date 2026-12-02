using Admin.Framework.Persistence;
using Admin.Server.Features.Quality.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Quality;

/// <summary>
/// 质量不合格品评审模块种子：播种「不合格品评审」菜单（/quality/nonconforming）、处置权限与 MRB 编号规则。
/// </summary>
public static class QualitySeeder
{
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;

            var invDir = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == "/inventory")
                .FirstAsync(ct);

            if (invDir is null)
            {
                invDir = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = 0,
                    Type = MenuType.Directory,
                    Title = "库存中心",
                    Path = "/inventory",
                    Icon = "DatabaseOutlined",
                    Sort = 40,
                    Visible = true,
                    KeepAlive = false,
                    Client = MenuClient.All,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(invDir).ExecuteCommandAsync(ct);
            }

            var pageMenu = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Menu && m.Path == "/quality/nonconforming")
                .FirstAsync(ct);

            if (pageMenu is null)
            {
                pageMenu = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = invDir.Id,
                    Type = MenuType.Menu,
                    Title = "不合格品评审",
                    Path = "/quality/nonconforming",
                    Component = "quality/nonconforming",
                    Icon = "ExceptionOutlined",
                    PermissionCode = QualityPermissions.ReviewSelect,
                    Sort = 8,
                    Visible = true,
                    KeepAlive = true,
                    Client = MenuClient.Web,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(pageMenu).ExecuteCommandAsync(ct);
            }

            var disposeBtn = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Button && m.PermissionCode == QualityPermissions.ReviewDispose)
                .FirstAsync(ct);

            if (disposeBtn is null)
            {
                disposeBtn = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = pageMenu.Id,
                    Type = MenuType.Button,
                    Title = "评审处置",
                    PermissionCode = QualityPermissions.ReviewDispose,
                    Sort = 1,
                    Visible = false,
                    KeepAlive = false,
                    Client = MenuClient.Web,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(disposeBtn).ExecuteCommandAsync(ct);
            }

            var menuIds = new[] { invDir.Id, pageMenu.Id, disposeBtn.Id };
            var tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .Select(t => t.Id)
                .ToListAsync(ct);

            foreach (var tenantId in tenantIds.Where(id => id > 0).Distinct())
            {
                await GrantMenusAsync(db, tenantId, menuIds, now, ct);
                await EnsureSerialRuleAsync(db, tenantId, now, ct);
            }
        }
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

        var grants = new List<SysRoleMenu>();
        foreach (var rid in adminRoleIds)
        {
            foreach (var mid in menuIds)
            {
                if (!existingRoleMenus.Contains((rid, mid)))
                {
                    grants.Add(new SysRoleMenu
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

        if (grants.Count > 0)
        {
            await db.Insertable(grants).ExecuteCommandAsync(ct);
        }
    }

    private static async Task EnsureSerialRuleAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var exists = await db.Queryable<SysSerialRule>()
            .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.Code == QualityNumberRules.NonconformingReview, ct);
        if (exists)
        {
            return;
        }

        await db.Insertable(new SysSerialRule
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Code = QualityNumberRules.NonconformingReview,
            Name = "不合格品评审单编号",
            Pattern = QualityNumberRules.DefaultPattern,
            ResetBy = SerialResetBy.Day,
            CreatedAt = now,
            UpdatedAt = now
        }).ExecuteCommandAsync(ct);
    }
}
