using Admin.Framework.Persistence;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Mes.Execution;

/// <summary>
/// S5 MES 现场执行（派工/报工/生产看板）菜单、权限码与编号规则幂等种子器。
/// </summary>
public static class MesExecutionSeeder
{
    public const string DispatchMenuPath = "/mes/dispatch";
    public const string DispatchMenuComponent = "mes/execution/DispatchPage";

    public const string ReportsMenuPath = "/mes/reports";
    public const string ReportsMenuComponent = "mes/execution/ReportsPage";

    public const string BoardMenuPath = "/mes/board";
    public const string BoardMenuComponent = "mes/execution/ProductionBoardPage";

    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var mesDir = await EnsureMesDirectoryMenuAsync(db, now, ct);
            var seededMenuIds = new List<long> { mesDir.Id };

            var (dispatchMenu, dispatchButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: mesDir.Id,
                title: "派工排程",
                path: DispatchMenuPath,
                component: DispatchMenuComponent,
                icon: "ScheduleOutlined",
                permissionCode: MesExecutionPermissions.DispatchSelect,
                sort: 18,
                buttons:
                [
                    ("新增派工", MesExecutionPermissions.DispatchCreate, 1),
                    ("调整派工", MesExecutionPermissions.DispatchUpdate, 2),
                    ("取消派工", MesExecutionPermissions.DispatchDelete, 3)
                ],
                now: now,
                ct: ct);
            seededMenuIds.Add(dispatchMenu.Id);
            seededMenuIds.AddRange(dispatchButtons.Select(b => b.Id));

            var (reportsMenu, reportButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: mesDir.Id,
                title: "报工记录",
                path: ReportsMenuPath,
                component: ReportsMenuComponent,
                icon: "CheckSquareOutlined",
                permissionCode: MesExecutionPermissions.ReportSelect,
                sort: 19,
                buttons:
                [
                    ("开工/完工报工", MesExecutionPermissions.ReportCreate, 1),
                    ("撤销冲回", MesExecutionPermissions.ReportReverse, 2)
                ],
                now: now,
                ct: ct);
            seededMenuIds.Add(reportsMenu.Id);
            seededMenuIds.AddRange(reportButtons.Select(b => b.Id));

            var (boardMenu, boardButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: mesDir.Id,
                title: "生产看板",
                path: BoardMenuPath,
                component: BoardMenuComponent,
                icon: "DashboardOutlined",
                permissionCode: MesExecutionPermissions.BoardSelect,
                sort: 20,
                buttons: [],
                now: now,
                ct: ct);
            seededMenuIds.Add(boardMenu.Id);
            seededMenuIds.AddRange(boardButtons.Select(b => b.Id));

            var tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .Select(t => t.Id)
                .ToListAsync(ct);

            var hasSerialRuleTable = db.DbMaintenance.IsAnyTable("sys_serial_rule", false);

            foreach (var tenantId in tenantIds.Where(id => id > 0).Distinct())
            {
                await GrantMenusAsync(db, tenantId, seededMenuIds, now, ct);

                if (hasSerialRuleTable)
                {
                    await EnsureSerialRulesAsync(db, tenantId, now, ct);
                }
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
            return existing;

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

    private static async Task EnsureSerialRulesAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var specs = new[]
        {
            (Code: MesExecutionNumberRules.Dispatch, Name: "MES 工序派工单号", Pattern: MesExecutionNumberRules.DispatchDefaultPattern),
            (Code: MesExecutionNumberRules.Report, Name: "MES 工序报工单号", Pattern: MesExecutionNumberRules.ReportDefaultPattern)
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
}
