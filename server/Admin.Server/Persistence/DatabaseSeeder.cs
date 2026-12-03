using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.Barcode;
using Admin.Server.Features.Inventory;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData;
using Admin.Server.Features.Mes;
using Admin.Server.Features.Mes.Completion;
using Admin.Server.Features.Mes.Equipment;
using Admin.Server.Features.Mes.Execution;
using Admin.Server.Features.Mes.Materials;
using Admin.Server.Features.Mes.WorkOrders;
using Admin.Server.Features.Print;
using Admin.Server.Features.Quality;
using Admin.Server.Features.Quality.ClosedLoop;
using Admin.Server.Features.Quality.Engine;
using Admin.Server.Features.Quality.StageInspections;
using Admin.Server.Features.System.Actions.Entities;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.SerialRules;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening;
using Admin.Server.Features.Warehouse.OtherScrap;
using Admin.Server.Features.Warehouse.Picking;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.PutawayReplenish;
using Admin.Server.Features.Warehouse.Sales;
using Admin.Server.Features.Warehouse.Stocktake;
using Admin.Server.Features.Warehouse.Stocktake.CycleCount;
using Admin.Server.Features.Warehouse.Transfer;
using SqlSugar;

namespace Admin.Server.Persistence;

public static class DatabaseSeeder
{
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken cancellationToken = default)
    {
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            await PermissionActionMigrator.MigrateAsync(db, cancellationToken);
            await PageActionMigrator.MigrateAsync(db, cancellationToken);
            await LowCodeSystemColumnsMigrator.MigrateAsync(db, cancellationToken);
            await TransitionSchemaMigrator.MigrateAsync(db, cancellationToken);
            await SerialRuleMigrator.MigrateAsync(db, cancellationToken);
            await PrintTemplateMigrator.MigrateAsync(db, cancellationToken);
            await SeedActionsAsync(db, cancellationToken);
            var (menus, newlySeededMenuIds) = await SeedMenusAsync(db, cancellationToken);

            var defaultTenant = await EnsureTenantWithAdminAsync(
                db,
                code: "default",
                name: "默认租户",
                rootOrgName: "默认集团",
                adminAccount: "admin",
                adminName: "默认租户管理员",
                menus: menus,
                newlySeededMenuIds: newlySeededMenuIds,
                cancellationToken: cancellationToken);

            await EnsureUserAsync(
                db,
                tenantId: defaultTenant.Tenant.Id,
                orgId: defaultTenant.RootOrg.Id,
                account: "superadmin",
                password: "Admin@123",
                name: "平台超级管理员",
                isSuperAdmin: true,
                isTenantAdmin: false,
                cancellationToken: cancellationToken);

            var demoTenant = await EnsureTenantWithAdminAsync(
                db,
                code: "demo",
                name: "演示租户",
                rootOrgName: "演示公司",
                adminAccount: "demo_admin",
                adminName: "演示租户管理员",
                menus: menus,
                newlySeededMenuIds: newlySeededMenuIds,
                cancellationToken: cancellationToken);

            await SeedDefaultDictsAsync(db, defaultTenant.Tenant.Id, cancellationToken);
            await SeedDefaultDictsAsync(db, demoTenant.Tenant.Id, cancellationToken);
            await SeedAllModulesAsync(db, cancellationToken);
        }
    }

    /// <summary>
    /// 为新建或指定租户幂等初始化全量业务模块页面、菜单授权、编号规则与默认字典（无需重启服务）。
    /// </summary>
    public static Task SeedTenantModulesAsync(
        ISqlSugarClient db,
        long tenantId,
        CancellationToken cancellationToken = default)
        => SeedTenantModulesAsync(db, tenantId, docTypeRegistry: null, cancellationToken);

    /// <summary>
    /// 为新建或指定租户幂等初始化全量业务模块页面、菜单授权、编号规则、默认字典及单据号命名空间迁移。
    /// </summary>
    public static async Task SeedTenantModulesAsync(
        ISqlSugarClient db,
        long tenantId,
        IDocTypeRegistry? docTypeRegistry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            await SeedActionsAsync(db, cancellationToken);
            await SeedMenusAsync(db, cancellationToken);
            await SeedDefaultDictsAsync(db, tenantId, cancellationToken);
            await SeedAllModulesAsync(db, cancellationToken);
            await EnsureTenantMenuGrantsAsync(db, tenantId, cancellationToken);
            if (docTypeRegistry is not null)
            {
                await DocumentSerialNumberNamespaceMigrator.MigrateAsync(db, docTypeRegistry, cancellationToken);
            }
        }
    }

    private static async Task SeedAllModulesAsync(ISqlSugarClient db, CancellationToken cancellationToken)
    {
        await MasterDataPageSeeder.SeedAsync(db, cancellationToken);
        await BarcodeSeeder.SeedAsync(db, cancellationToken);
        await InventorySeeder.SeedAsync(db, cancellationToken);
        await PurchaseSeeder.SeedAsync(db, cancellationToken);
        await SalesSeeder.SeedAsync(db, cancellationToken);
        await PickingSeeder.SeedAsync(db, cancellationToken);
        await OtherScrapSeeder.SeedAsync(db, cancellationToken);
        await TransferSeeder.SeedAsync(db, cancellationToken);
        await StocktakeSeeder.SeedAsync(db, cancellationToken);
        await CycleCountSeeder.SeedAsync(db, cancellationToken);
        await PutawayReplenishSeeder.SeedAsync(db, cancellationToken);
        await OpeningSeeder.SeedAsync(db, cancellationToken);
        await QualitySeeder.SeedAsync(db, cancellationToken);
        await QmsEngineSeeder.SeedAsync(db, cancellationToken);
        await QmsClosedLoopSeeder.SeedAsync(db, cancellationToken);
        await QmsStageInspectionSeeder.SeedAsync(db, cancellationToken);
        await MesSeeder.SeedAsync(db, cancellationToken);
        await MesWorkOrderSeeder.SeedAsync(db, cancellationToken);
        await MesMaterialSeeder.SeedAsync(db, cancellationToken);
        await MesExecutionSeeder.SeedAsync(db, cancellationToken);
        await MesCompletionSeeder.SeedAsync(db, cancellationToken);
        await MesEquipmentSeeder.SeedAsync(db, cancellationToken);
        await PageLookupEnhancementMigrator.MigrateAsync(db, cancellationToken);
    }

    private static async Task EnsureTenantMenuGrantsAsync(
        ISqlSugarClient db,
        long tenantId,
        CancellationToken cancellationToken)
    {
        if (tenantId <= 0)
            return;

        var allMenus = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted)
            .ToListAsync(cancellationToken);

        var excludedIds = TenantService.CollectExcludedPlatformMenuIds(allMenus);
        var existingMenuIds = (await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenantId && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        var now = DateTime.UtcNow;
        var missingGrants = allMenus
            .Where(m => !excludedIds.Contains(m.Id) && !existingMenuIds.Contains(m.Id))
            .Select(m => new SysTenantMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                MenuId = m.Id,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (missingGrants.Count > 0)
        {
            await db.Insertable(missingGrants).ExecuteCommandAsync(cancellationToken);
        }
    }

    private static async Task SeedActionsAsync(ISqlSugarClient db, CancellationToken ct)
    {
        var existingCodes = (await db.Queryable<SysAction>()
                .Where(a => !a.IsDeleted)
                .Select(a => a.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var now = DateTime.UtcNow;
        var toInsert = PermissionActions.BuiltinDefinitions
            .Where(def => !existingCodes.Contains(def.Code))
            .Select(def => new SysAction
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                Code = def.Code,
                Name = def.Name,
                Sort = def.Sort,
                IsBuiltin = true,
                Description = def.Description,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }
    }

    private static async Task<(List<SysMenu> AllMenus, HashSet<long> NewlySeededIds)> SeedMenusAsync(ISqlSugarClient db, CancellationToken ct)
    {
        var allMenus = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted)
            .ToListAsync(ct);
        var newlySeededIds = new HashSet<long>();

        async Task<SysMenu> EnsureMenu(
            long parentId,
            MenuType type,
            string title,
            string? path,
            string? component,
            string? icon,
            string? permissionCode,
            int sort,
            bool visible = true,
            MenuClient client = MenuClient.Web)
        {
            var existing = !string.IsNullOrWhiteSpace(permissionCode)
                ? allMenus.FirstOrDefault(m => string.Equals(m.PermissionCode, permissionCode, StringComparison.Ordinal))
                : allMenus.FirstOrDefault(m => m.ParentId == parentId && m.Type == type && m.Title == title);

            if (existing is not null)
                return existing;

            var now = DateTime.UtcNow;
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
            allMenus.Add(entity);
            newlySeededIds.Add(entity.Id);
            return entity;
        }

        async Task EnsureButtons(long menuId, params (string Title, string Code, int Sort)[] buttons)
        {
            foreach (var (title, code, sort) in buttons)
            {
                await EnsureMenu(
                    parentId: menuId,
                    type: MenuType.Button,
                    title: title,
                    path: null,
                    component: null,
                    icon: null,
                    permissionCode: code,
                    sort: sort,
                    visible: false);
            }
        }

        // System Management Directory
        var systemDir = await EnsureMenu(0, MenuType.Directory, "系统管理", "/system", null, "SettingOutlined", null, 10);

        var tenantsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "租户管理", "/system/tenants", "system/tenants", "ApartmentOutlined", "system:tenant:select", 1);
        await EnsureButtons(tenantsMenu.Id,
            ("新增租户", "system:tenant:create", 1),
            ("编辑租户", "system:tenant:update", 2),
            ("删除租户", "system:tenant:delete", 3),
            ("授权菜单", "system:tenant:other", 4));

        var orgsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "机构管理", "/system/orgs", "system/orgs", "ClusterOutlined", "system:org:select", 2);
        await EnsureButtons(orgsMenu.Id,
            ("新增机构", "system:org:create", 1),
            ("编辑机构", "system:org:update", 2),
            ("删除机构", "system:org:delete", 3));

        var postsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "岗位管理", "/system/posts", "system/posts", "IdcardOutlined", "system:post:select", 3);
        await EnsureButtons(postsMenu.Id,
            ("新增岗位", "system:post:create", 1),
            ("编辑岗位", "system:post:update", 2),
            ("删除岗位", "system:post:delete", 3));

        var usersMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "用户管理", "/system/users", "system/users", "UserOutlined", "system:user:select", 4);
        await EnsureButtons(usersMenu.Id,
            ("新增用户", "system:user:create", 1),
            ("编辑用户", "system:user:update", 2),
            ("删除用户", "system:user:delete", 3),
            ("重置密码", "system:user:other", 4));

        var rolesMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "角色管理", "/system/roles", "system/roles", "TeamOutlined", "system:role:select", 5);
        await EnsureButtons(rolesMenu.Id,
            ("新增角色", "system:role:create", 1),
            ("编辑角色", "system:role:update", 2),
            ("删除角色", "system:role:delete", 3));

        var menusMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "菜单管理", "/system/menus", "system/menus", "MenuOutlined", "system:menu:select", 6);
        await EnsureButtons(menusMenu.Id,
            ("新增菜单", "system:menu:create", 1),
            ("编辑菜单", "system:menu:update", 2),
            ("删除菜单", "system:menu:delete", 3));

        var dictsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "字典管理", "/system/dicts", "system/dicts", "BookOutlined", "system:dict:select", 7);
        await EnsureButtons(dictsMenu.Id,
            ("新增字典", "system:dict:create", 1),
            ("编辑字典", "system:dict:update", 2),
            ("删除字典", "system:dict:delete", 3));

        var logsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "日志管理", "/system/logs", "system/logs", "FileTextOutlined", "system:log:select", 8);
        await EnsureButtons(logsMenu.Id,
            ("导出日志", "system:log:export", 1),
            ("清理日志", "system:log:other", 2));

        var outboxMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "后台消息", "/system/outbox", "system/outbox", "MailOutlined", "system:outbox:select", 9);
        await EnsureButtons(outboxMenu.Id,
            ("重试消息", "system:outbox:other", 1));

        var paramsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "参数中心", "/system/params", "system/params", "ControlOutlined", "system:param:select", 10);
        await EnsureButtons(paramsMenu.Id,
            ("修改参数", "system:param:update", 1));

        var serialsMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "编号规则", "/system/serials", "system/serials", "NumberOutlined", "system:serial:select", 11);
        await EnsureButtons(serialsMenu.Id,
            ("新增规则", "system:serial:create", 1),
            ("修改规则", "system:serial:update", 2),
            ("删除规则", "system:serial:delete", 3));

        var tasksMenu = await EnsureMenu(systemDir.Id, MenuType.Menu, "任务中心", "/system/tasks", "system/tasks", "CheckSquareOutlined", "system:task:select", 12);
        await EnsureButtons(tasksMenu.Id,
            ("新增任务", "system:task:create", 1),
            ("处理任务", "system:task:update", 2),
            ("删除任务", "system:task:delete", 3),
            ("更多操作", "system:task:other", 4));

        // 低代码平台
        var lowCodeDir = await EnsureMenu(0, MenuType.Directory, "低代码平台", "/lc", null, "AppstoreOutlined", null, 20);
        var lowCodePagesMenu = await EnsureMenu(lowCodeDir.Id, MenuType.Menu, "页面配置", "/lc/pages", "lowcode/config", "FormOutlined", "lowcode:page:select", 1);
        await EnsureButtons(lowCodePagesMenu.Id,
            ("新增页面", "lowcode:page:create", 1),
            ("编辑页面", "lowcode:page:update", 2),
            ("删除页面", "lowcode:page:delete", 3),
            ("发布页面", "lowcode:page:other", 4));

        var lowCodeDataSourcesMenu = await EnsureMenu(lowCodeDir.Id, MenuType.Menu, "SQL 数据源", "/lc/datasources", "lowcode/datasources", "DatabaseOutlined", "lowcode:datasource:select", 2);
        await EnsureButtons(lowCodeDataSourcesMenu.Id,
            ("新增数据源", "lowcode:datasource:create", 1),
            ("编辑数据源", "lowcode:datasource:update", 2),
            ("删除数据源", "lowcode:datasource:delete", 3));

        var lowCodeTransitionsMenu = await EnsureMenu(lowCodeDir.Id, MenuType.Menu, "单据流转", "/lc/transitions", "lowcode/transitions", "SwapOutlined", "lowcode:transition:select", 3);
        await EnsureButtons(lowCodeTransitionsMenu.Id,
            ("新增流转规则", "lowcode:transition:create", 1),
            ("编辑流转规则", "lowcode:transition:update", 2),
            ("删除流转规则", "lowcode:transition:delete", 3),
            ("更多操作", "lowcode:transition:other", 4));

        // Print
        var printDir = await EnsureMenu(0, MenuType.Directory, "打印管理", "/print", null, "PrinterOutlined", null, 30);
        var printTemplatesMenu = await EnsureMenu(printDir.Id, MenuType.Menu, "打印模板", "/print/templates", "print/templates", "FileDoneOutlined", "print:template:select", 1);
        await EnsureButtons(printTemplatesMenu.Id,
            ("新增模板", "print:template:create", 1),
            ("编辑模板", "print:template:update", 2),
            ("删除模板", "print:template:delete", 3));
        await EnsureMenu(printDir.Id, MenuType.Menu, "打印记录", "/print/requests", "print/requests", "HistoryOutlined", "print:request:select", 2);

        return (allMenus, newlySeededIds);
    }

    private static async Task<(SysTenant Tenant, SysOrg RootOrg)> EnsureTenantWithAdminAsync(
        ISqlSugarClient db,
        string code,
        string name,
        string rootOrgName,
        string adminAccount,
        string adminName,
        IReadOnlyList<SysMenu> menus,
        IReadOnlySet<long> newlySeededMenuIds,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var tenant = await db.Queryable<SysTenant>()
            .Where(t => t.Code == code && !t.IsDeleted)
            .FirstAsync(cancellationToken);

        if (tenant is null)
        {
            tenant = new SysTenant
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                Name = name,
                Code = code,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(tenant).ExecuteCommandAsync(cancellationToken);
        }

        var rootOrg = await db.Queryable<SysOrg>()
            .Where(o => o.TenantId == tenant.Id && o.ParentId == 0 && !o.IsDeleted)
            .FirstAsync(cancellationToken);

        if (rootOrg is null)
        {
            var orgId = SnowFlakeSingle.Instance.NextId();
            rootOrg = new SysOrg
            {
                Id = orgId,
                TenantId = tenant.Id,
                ParentId = 0,
                Name = rootOrgName,
                Code = "root",
                Type = 1,
                Sort = 0,
                TreePath = $"/{orgId}/",
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(rootOrg).ExecuteCommandAsync(cancellationToken);
        }

        var adminUser = await EnsureUserAsync(
            db,
            tenantId: tenant.Id,
            orgId: rootOrg.Id,
            account: adminAccount,
            password: "Admin@123",
            name: adminName,
            isSuperAdmin: false,
            isTenantAdmin: true,
            cancellationToken: cancellationToken);

        if (tenant.AdminUserId != adminUser.Id)
        {
            await db.Updateable<SysTenant>()
                .SetColumns(t => new SysTenant { AdminUserId = adminUser.Id, UpdatedAt = now })
                .Where(t => t.Id == tenant.Id)
                .ExecuteCommandAsync(cancellationToken);
            tenant.AdminUserId = adminUser.Id;
        }

        var existingMenuIds = (await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenant.Id && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        if (existingMenuIds.Count == 0 || newlySeededMenuIds.Count > 0)
        {
            var excludedIds = TenantService.CollectExcludedPlatformMenuIds(menus);
            var targetMenus = existingMenuIds.Count == 0
                ? menus.Where(m => !excludedIds.Contains(m.Id))
                : menus.Where(m => newlySeededMenuIds.Contains(m.Id) && !excludedIds.Contains(m.Id) && !existingMenuIds.Contains(m.Id));

            var grants = targetMenus
                .Select(m => new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenant.Id,
                    MenuId = m.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                })
                .ToList();

            if (grants.Count > 0)
                await db.Insertable(grants).ExecuteCommandAsync(cancellationToken);
        }

        return (tenant, rootOrg);
    }

    private static async Task<SysUser> EnsureUserAsync(
        ISqlSugarClient db,
        long tenantId,
        long orgId,
        string account,
        string password,
        string name,
        bool isSuperAdmin,
        bool isTenantAdmin,
        CancellationToken cancellationToken)
    {
        var existing = await db.Queryable<SysUser>()
            .Where(u => u.TenantId == tenantId && u.Account == account && !u.IsDeleted)
            .FirstAsync(cancellationToken);

        if (existing is not null)
            return existing;

        var now = DateTime.UtcNow;
        var user = new SysUser
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            OrgId = orgId,
            Account = account,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            Name = name,
            Status = 1,
            IsSuperAdmin = isSuperAdmin,
            IsTenantAdmin = isTenantAdmin,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(user).ExecuteCommandAsync(cancellationToken);
        return user;
    }

    private static async Task SeedDefaultDictsAsync(
        ISqlSugarClient db,
        long tenantId,
        CancellationToken cancellationToken)
    {
        await EnsureDictAsync(
            db,
            tenantId,
            code: "sys_common_status",
            name: "通用状态",
            items:
            [
                ("启用", "1", "green", 1),
                ("禁用", "0", "red", 2)
            ],
            cancellationToken: cancellationToken);

        await EnsureDictAsync(
            db,
            tenantId,
            code: "sys_org_type",
            name: "机构类型",
            items:
            [
                ("公司", "1", "blue", 1),
                ("部门", "2", "cyan", 2)
            ],
            cancellationToken: cancellationToken);
    }

    private static async Task EnsureDictAsync(
        ISqlSugarClient db,
        long tenantId,
        string code,
        string name,
        (string Label, string Value, string Color, int Sort)[] items,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var dictType = await db.Queryable<SysDictType>()
            .Where(d => d.TenantId == tenantId && d.Code == code && !d.IsDeleted)
            .FirstAsync(cancellationToken);

        if (dictType is null)
        {
            dictType = new SysDictType
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = code,
                Name = name,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(dictType).ExecuteCommandAsync(cancellationToken);
        }

        var existingValues = (await db.Queryable<SysDictData>()
                .Where(d => d.TenantId == tenantId && d.DictTypeId == dictType.Id && !d.IsDeleted)
                .Select(d => d.Value)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = items
            .Where(item => !existingValues.Contains(item.Value))
            .Select(item => new SysDictData
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                DictTypeId = dictType.Id,
                Label = item.Label,
                Value = item.Value,
                TagColor = item.Color,
                Sort = item.Sort,
                Status = 1,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (toInsert.Count > 0)
            await db.Insertable(toInsert).ExecuteCommandAsync(cancellationToken);
    }
}
