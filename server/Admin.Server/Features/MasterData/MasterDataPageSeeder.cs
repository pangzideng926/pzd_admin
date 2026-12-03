using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData;

/// <summary>
/// 基础数据模块菜单与 15 个系统绑定低代码页面幂等种子器（Spec §9）。
/// </summary>
public static class MasterDataPageSeeder
{
    private sealed record MasterDataPageSeedSpec(
        int Sort,
        string Icon,
        string HeaderTable,
        IReadOnlyList<(string Code, string Title, string PhysicalTable)> DetailTables,
        Func<long, PageConfig> BuildConfig);

    public static readonly IReadOnlyList<string> AllPageCodes =
    [
        "md_material_category",
        "md_material",
        "md_uom",
        "md_uom_conversion",
        "md_warehouse",
        "md_location",
        "md_partner",
        "md_package_spec",
        "md_container_type",
        "md_operation",
        "md_routing",
        "md_bom",
        "qm_defect_category",
        "qm_defect",
        "qm_inspect_item"
    ];

    private static readonly HashSet<string> MesPageCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "md_operation",
        "md_routing",
        "md_bom"
    };

    private static readonly (string Action, string Title)[] StandardButtons =
    [
        (PermissionActions.Create, "新增"),
        (PermissionActions.Update, "编辑"),
        (PermissionActions.Delete, "删除"),
        (PermissionActions.Import, "导入"),
        (PermissionActions.Export, "导出")
    ];

    /// <summary>
    /// 幂等创建或更新一级目录菜单“基础数据”及全部 15 个系统绑定低代码页面，并为各租户及管理员角色授予权限。
    /// </summary>
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;

            var baseDataDir = await EnsureBaseDataDirectoryMenuAsync(db, now, ct);
            var mesDir = await EnsureMesDirectoryMenuAsync(db, now, ct);
            var specs = BuildAllSpecs();

            var tenants = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .OrderBy(t => t.Code == "default" ? 0 : 1)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            var tenantIds = tenants.Count > 0 ? tenants.Select(t => t.Id).ToList() : [0L];

            var allTenantGrantMenuIds = new List<long> { baseDataDir.Id, mesDir.Id };
            var allExistingPages = await db.Queryable<LcPage>()
                .Where(p => AllPageCodes.Contains(p.Code) && !p.IsDeleted)
                .ToListAsync(ct);

            var pagesByTenantAndCode = allExistingPages.ToDictionary(
                p => (p.TenantId, p.Code),
                p => p);

            foreach (var spec in specs)
            {
                var parentDirId = MesPageCodes.Contains(spec.HeaderTable) ? mesDir.Id : baseDataDir.Id;
                var config = spec.BuildConfig(parentDirId);
                PageLookupEnhancementMigrator.ApplyToConfig(config);
                PageConfigValidator.ValidateAndCompile(config);

                var pageCode = config.Basic.Code;
                var pageName = config.Basic.Name;
                var configJson = JsonSerializer.Serialize(config, AdminJsonOptions.Default);

                var (pageMenu, buttonMenus) = await EnsurePageMenuAndButtonsAsync(
                    db,
                    parentDirId,
                    pageCode,
                    pageName,
                    spec.Icon,
                    spec.Sort,
                    now,
                    ct);

                allTenantGrantMenuIds.Add(pageMenu.Id);
                allTenantGrantMenuIds.AddRange(buttonMenus.Select(b => b.Id));

                long? primaryPageId = pageMenu.LowCodeFormId;

                foreach (var tenantId in tenantIds)
                {
                    if (!pagesByTenantAndCode.TryGetValue((tenantId, pageCode), out var existingPage))
                    {
                        var newPage = new LcPage
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            Code = pageCode,
                            Name = pageName,
                            Status = LcPageStatus.Published,
                            DraftJson = configJson,
                            PublishedVersion = 1,
                            PublishedAt = now,
                            MenuId = pageMenu.Id,
                            CreatedAt = now,
                            UpdatedAt = now
                        };
                        await db.Insertable(newPage).ExecuteCommandAsync(ct);

                        var version = new LcPageVersion
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = tenantId,
                            PageId = newPage.Id,
                            Version = 1,
                            ConfigJson = configJson,
                            DdlJson = "[]",
                            PublishedBy = 0,
                            PublishedAt = now,
                            CreatedAt = now,
                            UpdatedAt = now
                        };
                        await db.Insertable(version).ExecuteCommandAsync(ct);

                        await EnsureSystemTablesMetaAsync(db, tenantId, newPage.Id, pageName, spec, now, ct);

                        pagesByTenantAndCode[(tenantId, pageCode)] = newPage;
                        primaryPageId ??= newPage.Id;
                    }
                    else
                    {
                        primaryPageId ??= existingPage.Id;

                        var needsUpdate = false;
                        if (existingPage.Status != LcPageStatus.Published || existingPage.PublishedVersion <= 0)
                        {
                            existingPage.Status = LcPageStatus.Published;
                            if (existingPage.PublishedVersion <= 0)
                            {
                                existingPage.PublishedVersion = 1;
                                existingPage.PublishedAt ??= now;

                                var hasVersion = await db.Queryable<LcPageVersion>()
                                    .AnyAsync(v => v.PageId == existingPage.Id && !v.IsDeleted, ct);
                                if (!hasVersion)
                                {
                                    var effectiveJson = string.IsNullOrWhiteSpace(existingPage.DraftJson)
                                        ? configJson
                                        : existingPage.DraftJson;
                                    await db.Insertable(new LcPageVersion
                                    {
                                        Id = SnowFlakeSingle.Instance.NextId(),
                                        TenantId = tenantId,
                                        PageId = existingPage.Id,
                                        Version = 1,
                                        ConfigJson = effectiveJson,
                                        DdlJson = "[]",
                                        PublishedBy = 0,
                                        PublishedAt = now,
                                        CreatedAt = now,
                                        UpdatedAt = now
                                    }).ExecuteCommandAsync(ct);
                                }
                            }
                            needsUpdate = true;
                        }

                        if (existingPage.MenuId != pageMenu.Id)
                        {
                            existingPage.MenuId = pageMenu.Id;
                            needsUpdate = true;
                        }

                        if (needsUpdate)
                        {
                            existingPage.UpdatedAt = now;
                            await db.Updateable(existingPage)
                                .UpdateColumns(p => new { p.Status, p.PublishedVersion, p.PublishedAt, p.MenuId, p.UpdatedAt })
                                .ExecuteCommandAsync(ct);
                        }

                        await EnsureSystemTablesMetaAsync(db, tenantId, existingPage.Id, pageName, spec, now, ct);
                    }
                }

                if (primaryPageId.HasValue && pageMenu.LowCodeFormId != primaryPageId.Value)
                {
                    pageMenu.LowCodeFormId = primaryPageId.Value;
                    pageMenu.UpdatedAt = now;
                    await db.Updateable(pageMenu)
                        .UpdateColumns(m => new { m.LowCodeFormId, m.UpdatedAt })
                        .ExecuteCommandAsync(ct);

                    foreach (var btn in buttonMenus.Where(b => b.LowCodeFormId != primaryPageId.Value))
                    {
                        btn.LowCodeFormId = primaryPageId.Value;
                        btn.UpdatedAt = now;
                        await db.Updateable(btn)
                            .UpdateColumns(m => new { m.LowCodeFormId, m.UpdatedAt })
                            .ExecuteCommandAsync(ct);
                    }
                }
            }

            foreach (var tenantId in tenantIds.Where(id => id > 0))
            {
                await GrantMenusToTenantAndAdminRolesAsync(db, tenantId, allTenantGrantMenuIds, now, ct);
            }
        }
    }

    /// <summary>
    /// 供外部测试与调试读取全量 15 个系统绑定页面配置。
    /// </summary>
    public static IReadOnlyList<PageConfig> BuildAllPageConfigs(long parentMenuId = 0)
        => BuildAllSpecs().Select(s => s.BuildConfig(parentMenuId)).ToList();

    private static async Task<SysMenu> EnsureBaseDataDirectoryMenuAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.ParentId == 0 && m.Type == MenuType.Directory && (m.Path == "/md" || m.Title == "基础数据"))
            .FirstAsync(ct);

        if (existing is not null)
        {
            if (existing.Title != "基础数据" || existing.Path != "/md" || existing.Icon != "DatabaseOutlined" || existing.Sort != 15 || !existing.Visible)
            {
                existing.Title = "基础数据";
                existing.Path = "/md";
                existing.Icon = "DatabaseOutlined";
                existing.Sort = 15;
                existing.Visible = true;
                existing.Client = MenuClient.All;
                existing.UpdatedAt = now;
                await db.Updateable(existing)
                    .UpdateColumns(m => new { m.Title, m.Path, m.Icon, m.Sort, m.Visible, m.Client, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
            return existing;
        }

        var dir = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = 0,
            Type = MenuType.Directory,
            Title = "基础数据",
            Path = "/md",
            Component = null,
            Icon = "DatabaseOutlined",
            PermissionCode = null,
            Sort = 15,
            Visible = true,
            KeepAlive = false,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(dir).ExecuteCommandAsync(ct);
        return dir;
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
            if (existing.Title != "生产制造" || existing.Path != "/mes" || existing.Icon != "ToolOutlined" || existing.Sort != 25 || !existing.Visible)
            {
                existing.Title = "生产制造";
                existing.Path = "/mes";
                existing.Icon = "ToolOutlined";
                existing.Sort = 25;
                existing.Visible = true;
                existing.Client = MenuClient.All;
                existing.UpdatedAt = now;
                await db.Updateable(existing)
                    .UpdateColumns(m => new { m.Title, m.Path, m.Icon, m.Sort, m.Visible, m.Client, m.UpdatedAt })
                    .ExecuteCommandAsync(ct);
            }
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

    private static async Task<(SysMenu PageMenu, List<SysMenu> ButtonMenus)> EnsurePageMenuAndButtonsAsync(
        ISqlSugarClient db,
        long parentId,
        string pageCode,
        string pageName,
        string icon,
        int sort,
        DateTime now,
        CancellationToken ct)
    {
        var selectPerm = $"lc:{pageCode}:{PermissionActions.Select}";
        var path = $"/lc/{pageCode}";

        var pageMenu = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && (m.PermissionCode == selectPerm || m.Path == path))
            .FirstAsync(ct);

        if (pageMenu is null)
        {
            pageMenu = new SysMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                ParentId = parentId,
                Type = MenuType.Menu,
                Title = pageName,
                Path = path,
                Component = "lowcode/runtime",
                Icon = icon,
                PermissionCode = selectPerm,
                Sort = sort,
                Visible = true,
                KeepAlive = false,
                Client = MenuClient.All,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(pageMenu).ExecuteCommandAsync(ct);
        }
        else if (pageMenu.ParentId != parentId
                 || pageMenu.Title != pageName
                 || pageMenu.Path != path
                 || pageMenu.Component != "lowcode/runtime"
                 || pageMenu.Icon != icon
                 || pageMenu.PermissionCode != selectPerm
                 || pageMenu.Sort != sort)
        {
            pageMenu.ParentId = parentId;
            pageMenu.Title = pageName;
            pageMenu.Path = path;
            pageMenu.Component = "lowcode/runtime";
            pageMenu.Icon = icon;
            pageMenu.PermissionCode = selectPerm;
            pageMenu.Sort = sort;
            pageMenu.Visible = true;
            pageMenu.Client = MenuClient.All;
            pageMenu.UpdatedAt = now;

            await db.Updateable(pageMenu)
                .UpdateColumns(m => new
                {
                    m.ParentId,
                    m.Title,
                    m.Path,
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

        var existingButtons = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.ParentId == pageMenu.Id && m.Type == MenuType.Button)
            .ToListAsync(ct);

        var buttonsByPerm = existingButtons
            .Where(b => !string.IsNullOrWhiteSpace(b.PermissionCode))
            .ToDictionary(b => b.PermissionCode!, StringComparer.Ordinal);

        var resultButtons = new List<SysMenu>(StandardButtons.Length);
        var toInsert = new List<SysMenu>();

        for (var i = 0; i < StandardButtons.Length; i++)
        {
            var (action, title) = StandardButtons[i];
            var permCode = $"lc:{pageCode}:{action}";
            var btnSort = i + 1;

            if (buttonsByPerm.TryGetValue(permCode, out var existingBtn))
            {
                if (existingBtn.Title != title || existingBtn.Sort != btnSort)
                {
                    existingBtn.Title = title;
                    existingBtn.Sort = btnSort;
                    existingBtn.UpdatedAt = now;
                    await db.Updateable(existingBtn)
                        .UpdateColumns(m => new { m.Title, m.Sort, m.UpdatedAt })
                        .ExecuteCommandAsync(ct);
                }
                resultButtons.Add(existingBtn);
            }
            else
            {
                var btn = new SysMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    ParentId = pageMenu.Id,
                    Type = MenuType.Button,
                    Title = title,
                    PermissionCode = permCode,
                    Sort = btnSort,
                    Visible = false,
                    KeepAlive = false,
                    LowCodeFormId = pageMenu.LowCodeFormId,
                    Client = MenuClient.All,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                toInsert.Add(btn);
                resultButtons.Add(btn);
            }
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }

        return (pageMenu, resultButtons);
    }

    private static async Task EnsureSystemTablesMetaAsync(
        ISqlSugarClient db,
        long tenantId,
        long pageId,
        string pageName,
        MasterDataPageSeedSpec spec,
        DateTime now,
        CancellationToken ct)
    {
        var existingTables = await db.Queryable<LcTable>()
            .Where(t => t.PageId == pageId && !t.IsDeleted)
            .ToListAsync(ct);

        var tablesToInsert = new List<LcTable>();

        if (!existingTables.Any(t => t.Role == LcTableRole.Header))
        {
            tablesToInsert.Add(new LcTable
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageId = pageId,
                Role = LcTableRole.Header,
                Code = "header",
                PhysicalName = spec.HeaderTable,
                Name = pageName,
                Sort = 0,
                Status = LcMetaStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        var existingDetailCodes = existingTables
            .Where(t => t.Role == LcTableRole.Detail)
            .Select(t => t.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < spec.DetailTables.Count; i++)
        {
            var (detailCode, detailTitle, detailPhysTable) = spec.DetailTables[i];
            if (existingDetailCodes.Contains(detailCode))
                continue;

            tablesToInsert.Add(new LcTable
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageId = pageId,
                Role = LcTableRole.Detail,
                Code = detailCode,
                PhysicalName = detailPhysTable,
                Name = detailTitle,
                Sort = i + 1,
                Status = LcMetaStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        if (tablesToInsert.Count > 0)
        {
            await db.Insertable(tablesToInsert).ExecuteCommandAsync(ct);
        }
    }

    private static async Task GrantMenusToTenantAndAdminRolesAsync(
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
            .Distinct()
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
            return;

        var existingRoleMenus = (await db.Queryable<SysRoleMenu>()
                .Where(rm => rm.TenantId == tenantId
                             && adminRoleIds.Contains(rm.RoleId)
                             && menuIds.Contains(rm.MenuId)
                             && !rm.IsDeleted)
                .Select(rm => new { rm.RoleId, rm.MenuId })
                .ToListAsync(ct))
            .Select(x => (x.RoleId, x.MenuId))
            .ToHashSet();

        var roleGrants = new List<SysRoleMenu>();
        foreach (var roleId in adminRoleIds)
        {
            foreach (var menuId in menuIds.Distinct())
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

    // ==================== 15 个基础数据系统绑定页面定义 ====================

    private static List<MasterDataPageSeedSpec> BuildAllSpecs() =>
    [
        new(1, "ApartmentOutlined", "md_material_category", [], BuildMaterialCategoryConfig),
        new(2, "AppstoreOutlined", "md_material",
            [
                ("uoms", "单位换算", "md_material_uom"),
                ("partners", "往来料号", "md_material_partner"),
                ("locations", "场景默认仓位", "md_material_location"),
                ("packages", "包装规格", "md_material_package"),
                ("inspects", "检验配置", "md_material_inspect")
            ],
            BuildMaterialConfig),
        new(3, "CalculatorOutlined", "md_uom", [], BuildUomConfig),
        new(4, "SwapOutlined", "md_uom_conversion", [], BuildUomConversionConfig),
        new(5, "HomeOutlined", "md_warehouse", [], BuildWarehouseConfig),
        new(6, "EnvironmentOutlined", "md_location", [], BuildLocationConfig),
        new(7, "ContactsOutlined", "md_partner", [("contacts", "联系人", "md_partner_contact")], BuildPartnerConfig),
        new(8, "InboxOutlined", "md_package_spec", [], BuildPackageSpecConfig),
        new(9, "ContainerOutlined", "md_container_type", [], BuildContainerTypeConfig),
        new(10, "ToolOutlined", "md_operation", [], BuildOperationConfig),
        new(11, "BranchesOutlined", "md_routing", [("steps", "工序步骤", "md_routing_step")], BuildRoutingConfig),
        new(12, "NodeIndexOutlined", "md_bom", [("lines", "子件明细", "md_bom_line")], BuildBomConfig),
        new(13, "FolderOutlined", "qm_defect_category", [], BuildDefectCategoryConfig),
        new(14, "WarningOutlined", "qm_defect", [], BuildDefectConfig),
        new(15, "CheckCircleOutlined", "qm_inspect_item", [], BuildInspectItemConfig)
    ];

    private static PageConfig CreateBasePageConfig(
        string code,
        string name,
        string category,
        string layout,
        long parentMenuId,
        string icon,
        int sort,
        int columns = 2,
        List<FieldGroupConfig>? groups = null) => new()
    {
        Basic = new PageBasicConfig
        {
            Code = code,
            Name = name,
            Category = category,
            Storage = "system",
            SystemSource = code,
            Layout = layout,
            Audit = "none",
            OpenMode = "drawer",
            Drawer = new DrawerConfig { Placement = "right", Size = 70 },
            ShowPageSummary = false,
            ShowTotalSummary = false
        },
        Header = new PageHeaderConfig
        {
            Columns = columns,
            Groups = groups,
            Fields = []
        },
        Details = [],
        Actions = CreateMasterActions(),
        Menu = new PageMenuConfig
        {
            ParentId = parentMenuId > 0 ? parentMenuId.ToString(CultureInfo.InvariantCulture) : "0",
            Icon = icon,
            Sort = sort,
            Client = "All"
        }
    };

    private static PageActionCollection CreateMasterActions() =>
    [
        new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
        new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
        new() { Code = "view", Label = "查看", Sort = 3, Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
        new() { Code = "delete", Label = "删除", Sort = 4, Scope = "batch", Handler = "builtin.delete", Permission = "delete", Enabled = true, ConfirmText = "确认删除选中的记录吗？" },
        new() { Code = "import", Label = "导入", Sort = 5, Scope = "toolbar", Handler = "builtin.import", Permission = "import", Enabled = true },
        new() { Code = "export", Label = "导出", Sort = 6, Scope = "toolbar", Handler = "builtin.export", Permission = "export", Enabled = true }
    ];

    private static DataSourceRef StatusOptionsSource() => OptionsSource((1, "启用"), (0, "停用"));

    private static DataSourceRef OptionsSource(params (string Value, string Label)[] items) => new()
    {
        Type = "options",
        Options = items
            .Select(i => new DataSourceOptionItem
            {
                Value = JsonSerializer.SerializeToElement(i.Value, AdminJsonOptions.Default),
                Label = i.Label
            })
            .ToList()
    };

    private static DataSourceRef OptionsSource(params (int Value, string Label)[] items) => new()
    {
        Type = "options",
        Options = items
            .Select(i => new DataSourceOptionItem
            {
                Value = JsonSerializer.SerializeToElement(i.Value, AdminJsonOptions.Default),
                Label = i.Label
            })
            .ToList()
    };

    private static DataSourceRef PageLookupSource(string pageCode, string labelField = "name", object? paramsObj = null) => new()
    {
        Type = "page",
        PageCode = pageCode,
        ValueField = "id",
        LabelField = labelField,
        Params = paramsObj is null ? null : JsonSerializer.SerializeToElement(paramsObj, AdminJsonOptions.Default)
    };

    private static FieldConfig StatusField(string? group = null) => new()
    {
        Code = "status",
        Label = "状态",
        DataType = "int",
        Control = "select",
        Default = new FieldDefaultConfig { Type = "const", Value = JsonSerializer.SerializeToElement(1, AdminJsonOptions.Default) },
        Source = StatusOptionsSource(),
        Form = group is null ? null : new FieldFormConfig { Group = group },
        List = new FieldListConfig { Show = true, Width = 100, Sortable = true, Condition = true }
    };

    private static FieldConfig RemarkField(int length = 255, string? group = null, int span = 2, string dataType = "string") => new()
    {
        Code = "remark",
        Label = "备注",
        DataType = dataType,
        Length = length,
        Control = "textarea",
        Form = new FieldFormConfig { Span = span, Group = group },
        List = new FieldListConfig { Show = false }
    };

    private static FieldConfig LookupField(
        string code,
        string label,
        string targetPage,
        bool required = false,
        string labelField = "name",
        string? group = null,
        bool listShow = true,
        bool condition = false,
        object? paramsObj = null) => new()
    {
        Code = code,
        Label = label,
        DataType = "string",
        Control = "lookup",
        Required = required,
        Source = PageLookupSource(targetPage, labelField, paramsObj),
        Form = group is null ? null : new FieldFormConfig { Group = group },
        List = new FieldListConfig { Show = listShow, Sortable = true, Condition = condition }
    };

    private static FieldConfig BoolField(string code, string label, bool defaultVal = false, string? group = null, bool listShow = true) => new()
    {
        Code = code,
        Label = label,
        DataType = "bool",
        Control = "switch",
        Default = new FieldDefaultConfig { Type = "const", Value = JsonSerializer.SerializeToElement(defaultVal, AdminJsonOptions.Default) },
        Form = group is null ? null : new FieldFormConfig { Group = group },
        List = new FieldListConfig { Show = listShow, Width = 100, Sortable = true }
    };

    // 1. 物料分类
    private static PageConfig BuildMaterialCategoryConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_material_category", "物料分类", "master", "single", parentMenuId, "ApartmentOutlined", 1);
        cfg.Header.Fields =
        [
            LookupField("parent_id", "上级分类", "md_material_category", required: false, condition: true),
            new() { Code = "code", Label = "分类编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "分类名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "tree_path", Label = "树路径", DataType = "string", Length = 500, Control = "input", Form = new() { Readonly = true }, List = new() { Show = false } },
            StatusField(),
            RemarkField(500, dataType: "text")
        ];
        return cfg;
    }

    // 2. 物料档案（含 5 个系统明细页签）
    private static PageConfig BuildMaterialConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig(
            "md_material",
            "物料档案",
            "master",
            "masterDetail",
            parentMenuId,
            "AppstoreOutlined",
            2,
            columns: 3,
            groups:
            [
                new() { Code = "basic", Title = "基本信息" },
                new() { Code = "control", Title = "管控与单位" },
                new() { Code = "storage", Title = "仓储与检验" }
            ]);

        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "品号", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, Form = new() { Group = "basic" }, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "品名", DataType = "string", Length = 200, Control = "input", Required = true, Form = new() { Group = "basic" }, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "spec", Label = "规格", DataType = "string", Length = 200, Control = "input", Form = new() { Group = "basic" }, List = new() { Show = true, QuickFilter = true } },
            new() { Code = "model", Label = "型号", DataType = "string", Length = 120, Control = "input", Form = new() { Group = "basic" }, List = new() { Show = false } },
            new() { Code = "drawing_no", Label = "图号", DataType = "string", Length = 120, Control = "input", Form = new() { Group = "basic" }, List = new() { Show = false } },
            LookupField("category_id", "物料分类", "md_material_category", required: false, group: "basic", condition: true),
            StatusField("basic"),

            new()
            {
                Code = "source", Label = "来源", DataType = "string", Length = 32, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(MaterialSources.Purchase, AdminJsonOptions.Default) },
                Source = OptionsSource((MaterialSources.SelfMade, "自制"), (MaterialSources.Purchase, "采购"), (MaterialSources.Outsource, "委外")),
                Form = new() { Group = "control" }, List = new() { Show = true, Condition = true, Sortable = true }
            },
            new()
            {
                Code = "control_type", Label = "管控类型", DataType = "string", Length = 16, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(MaterialControlTypes.Lot, AdminJsonOptions.Default) },
                Source = OptionsSource((MaterialControlTypes.Unit, "单品"), (MaterialControlTypes.Item, "品号"), (MaterialControlTypes.Lot, "批号")),
                Form = new() { Group = "control" }, List = new() { Show = true, Condition = true, Sortable = true }
            },
            LookupField("stock_uom_id", "库存单位", "md_uom", required: true, group: "control"),
            LookupField("purchase_uom_id", "采购单位", "md_uom", required: false, group: "control", listShow: false),
            LookupField("sales_uom_id", "销售单位", "md_uom", required: false, group: "control", listShow: false),
            new() { Code = "shelf_life_days", Label = "有效天数", DataType = "int", Control = "int", Form = new() { Group = "control" }, List = new() { Show = false } },

            new()
            {
                Code = "safety_stock", Label = "安全库存", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal",
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(0m, AdminJsonOptions.Default) },
                Form = new() { Group = "storage" }, List = new() { Show = false }
            },
            LookupField("default_warehouse_id", "预设仓库", "md_warehouse", required: false, group: "storage", listShow: false),
            LookupField("default_location_id", "预设库位", "md_location", required: false, group: "storage", listShow: false),
            new()
            {
                Code = "inspect_mode", Label = "来料检验", DataType = "string", Length = 16, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(MaterialInspectModes.Exempt, AdminJsonOptions.Default) },
                Source = OptionsSource((MaterialInspectModes.Exempt, "免检"), (MaterialInspectModes.Required, "需检"), (MaterialInspectModes.Strict, "严控")),
                Form = new() { Group = "storage" }, List = new() { Show = true, Condition = true }
            },
            BoolField("is_backflush", "倒扣料", defaultVal: false, group: "storage", listShow: false),
            LookupField("default_package_spec_id", "默认包装规格", "md_package_spec", required: false, group: "storage", listShow: false),
            RemarkField(500, "storage", span: 3, dataType: "text")
        ];

        cfg.Details =
        [
            new DetailTableConfig
            {
                Code = "uoms", Title = "单位换算", Kind = "edit", BlankRow = false,
                Fields =
                [
                    LookupField("uom_id", "辅助单位", "md_uom", required: true),
                    new() { Code = "rate", Label = "换算率(1辅=N库存)", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true },
                    RemarkField(255)
                ]
            },
            new DetailTableConfig
            {
                Code = "partners", Title = "往来料号", Kind = "edit", BlankRow = false,
                Fields =
                [
                    LookupField("partner_id", "往来单位", "md_partner", required: true),
                    new() { Code = "partner_material_code", Label = "往来料号", DataType = "string", Length = 64, Control = "input", Required = true },
                    new() { Code = "partner_material_name", Label = "往来品名", DataType = "string", Length = 200, Control = "input" },
                    RemarkField(255)
                ]
            },
            new DetailTableConfig
            {
                Code = "locations", Title = "场景默认仓位", Kind = "edit", BlankRow = false,
                Fields =
                [
                    new()
                    {
                        Code = "scene_code", Label = "适用场景", DataType = "string", Length = 32, Control = "select", Required = true,
                        Source = OptionsSource(
                            (MaterialLocationScenes.Inbound, "入库推荐"),
                            (MaterialLocationScenes.Issue, "发料"),
                            (MaterialLocationScenes.Return, "退料"),
                            (MaterialLocationScenes.TransferOut, "调出"),
                            (MaterialLocationScenes.TransferIn, "调入"),
                            (MaterialLocationScenes.Scrap, "报废"),
                            (MaterialLocationScenes.Backflush, "倒扣"))
                    },
                    new() { Code = "priority", Label = "优先级(1~5)", DataType = "int", Control = "int", Required = true, Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(1, AdminJsonOptions.Default) } },
                    LookupField("warehouse_id", "仓库", "md_warehouse", required: true),
                    new() { Code = "zone_id", Label = "库区ID", DataType = "string", Control = "input" },
                    LookupField("location_id", "库位", "md_location", required: false),
                    RemarkField(255)
                ]
            },
            new DetailTableConfig
            {
                Code = "packages", Title = "包装规格", Kind = "edit", BlankRow = false,
                Fields =
                [
                    LookupField("package_spec_id", "包装规格", "md_package_spec", required: true),
                    BoolField("is_default", "是否默认"),
                    RemarkField(255)
                ]
            },
            new DetailTableConfig
            {
                Code = "inspects", Title = "检验配置", Kind = "edit", BlankRow = false,
                Fields =
                [
                    LookupField("inspect_item_id", "检验项目", "qm_inspect_item", required: true),
                    new()
                    {
                        Code = "sampling_mode", Label = "抽样方式", DataType = "string", Length = 16, Control = "select", Required = true,
                        Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(MaterialSamplingModes.Fixed, AdminJsonOptions.Default) },
                        Source = OptionsSource((MaterialSamplingModes.Fixed, "固定数量"), (MaterialSamplingModes.Percent, "百分比"))
                    },
                    new() { Code = "sampling_value", Label = "抽样值", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true, Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(1m, AdminJsonOptions.Default) } },
                    RemarkField(255)
                ]
            }
        ];

        return cfg;
    }

    // 3. 计量单位
    private static PageConfig BuildUomConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_uom", "计量单位", "master", "single", parentMenuId, "CalculatorOutlined", 3);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "单位编码", DataType = "string", Length = 32, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "单位名称", DataType = "string", Length = 64, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "precision", Label = "小数位精度", DataType = "int", Control = "int", Required = true, Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(2, AdminJsonOptions.Default) }, List = new() { Show = true, Width = 110, Sortable = true } },
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 4. 全局单位换算
    private static PageConfig BuildUomConversionConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_uom_conversion", "单位换算", "master", "single", parentMenuId, "SwapOutlined", 4);
        cfg.Header.Fields =
        [
            LookupField("from_uom_id", "源单位", "md_uom", required: true, condition: true),
            LookupField("to_uom_id", "目标单位", "md_uom", required: true, condition: true),
            new() { Code = "rate", Label = "换算率(1源=N目标)", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true, List = new() { Show = true, Sortable = true } },
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 5. 仓库档案
    private static PageConfig BuildWarehouseConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_warehouse", "仓库档案", "master", "single", parentMenuId, "HomeOutlined", 5);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "仓库编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "仓库名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new()
            {
                Code = "type", Label = "仓库类型", DataType = "string", Length = 32, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(WarehouseTypes.Normal, AdminJsonOptions.Default) },
                Source = OptionsSource(
                    (WarehouseTypes.Normal, "普通仓"),
                    (WarehouseTypes.Lineside, "线边仓"),
                    (WarehouseTypes.Outsource, "委外仓"),
                    (WarehouseTypes.Scrap, "报废仓"),
                    (WarehouseTypes.Inspect, "待检仓")),
                List = new() { Show = true, Condition = true, Sortable = true }
            },
            LookupField("partner_id", "委外供应商", "md_partner", required: false, paramsObj: new { partner_type = "supplier" }),
            BoolField("location_required", "启用库位管理", defaultVal: true),
            StatusField(),
            RemarkField(500, dataType: "text")
        ];
        return cfg;
    }

    // 6. 库位档案
    private static PageConfig BuildLocationConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_location", "库位档案", "master", "single", parentMenuId, "EnvironmentOutlined", 6);
        cfg.Header.Fields =
        [
            LookupField("warehouse_id", "所属仓库", "md_warehouse", required: true, condition: true),
            new() { Code = "zone_id", Label = "库区ID", DataType = "string", Control = "input", List = new() { Show = false } },
            new() { Code = "zone", Label = "库区", DataType = "string", Length = 64, Control = "input", List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "code", Label = "库位编码", DataType = "string", Length = 64, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "库位名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            BoolField("is_default", "默认库位", defaultVal: false),
            BoolField("is_frozen", "是否冻结", defaultVal: false),
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 7. 往来单位
    private static PageConfig BuildPartnerConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_partner", "往来单位", "master", "masterDetail", parentMenuId, "ContactsOutlined", 7);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "单位编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "单位名称", DataType = "string", Length = 200, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "short_name", Label = "简称", DataType = "string", Length = 100, Control = "input", List = new() { Show = true, QuickFilter = true } },
            BoolField("is_supplier", "供应商", defaultVal: false),
            BoolField("is_customer", "客户", defaultVal: false),
            new() { Code = "contact_name", Label = "默认联系人", DataType = "string", Length = 64, Control = "input", List = new() { Show = true } },
            new() { Code = "phone", Label = "联系电话", DataType = "string", Length = 32, Control = "input", List = new() { Show = true } },
            new() { Code = "address", Label = "地址", DataType = "string", Length = 255, Control = "input", List = new() { Show = false } },
            new() { Code = "tax_no", Label = "税号", DataType = "string", Length = 64, Control = "input", List = new() { Show = false } },
            StatusField(),
            RemarkField(500, dataType: "text")
        ];
        cfg.Details =
        [
            new DetailTableConfig
            {
                Code = "contacts", Title = "联系人", Kind = "edit", BlankRow = false,
                Fields =
                [
                    new() { Code = "name", Label = "姓名", DataType = "string", Length = 64, Control = "input", Required = true },
                    new() { Code = "title", Label = "职位", DataType = "string", Length = 64, Control = "input" },
                    new() { Code = "phone", Label = "电话", DataType = "string", Length = 32, Control = "input" },
                    new() { Code = "email", Label = "邮箱", DataType = "string", Length = 120, Control = "input" },
                    BoolField("is_default", "默认联系人"),
                    RemarkField(255)
                ]
            }
        ];
        return cfg;
    }

    // 8. 包装规格
    private static PageConfig BuildPackageSpecConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_package_spec", "包装规格", "master", "single", parentMenuId, "InboxOutlined", 8);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "规格编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "规格名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            LookupField("material_id", "专属物料", "md_material", required: false, condition: true),
            new() { Code = "qty_per_pack", Label = "每包数量", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true, Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(1m, AdminJsonOptions.Default) }, List = new() { Show = true, Sortable = true } },
            LookupField("uom_id", "包装单位", "md_uom", required: true),
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 9. 容器类型
    private static PageConfig BuildContainerTypeConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_container_type", "容器类型", "master", "single", parentMenuId, "ContainerOutlined", 9);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "类型编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "类型名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new()
            {
                Code = "kind", Label = "容器分类", DataType = "string", Length = 32, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(ContainerKinds.Pallet, AdminJsonOptions.Default) },
                Source = OptionsSource((ContainerKinds.Pallet, "托盘"), (ContainerKinds.Tote, "周转箱"), (ContainerKinds.Carton, "纸箱"), (ContainerKinds.Other, "其他")),
                List = new() { Show = true, Condition = true, Sortable = true }
            },
            new()
            {
                Code = "capacity_mode", Label = "容量方式", DataType = "string", Length = 32, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(ContainerCapacityModes.BarcodeCount, AdminJsonOptions.Default) },
                Source = OptionsSource((ContainerCapacityModes.BarcodeCount, "按条码个数"), (ContainerCapacityModes.Qty, "按数量")),
                List = new() { Show = true }
            },
            new() { Code = "capacity", Label = "容量上限", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true, Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(1m, AdminJsonOptions.Default) }, List = new() { Show = true, Sortable = true } },
            BoolField("allow_nested", "允许嵌套", defaultVal: false),
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 10. 工序
    private static PageConfig BuildOperationConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_operation", "工序", "master", "single", parentMenuId, "ToolOutlined", 10);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "工序编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "工序名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            BoolField("is_outsource", "是否委外", defaultVal: false),
            BoolField("is_inspect", "是否质检", defaultVal: false),
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 11. 工艺路线
    private static PageConfig BuildRoutingConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_routing", "工艺路线", "master", "masterDetail", parentMenuId, "BranchesOutlined", 11);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "路线编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "路线名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            LookupField("material_id", "适用物料", "md_material", required: false, condition: true),
            new() { Code = "routing_version", Label = "版本号", DataType = "string", Length = 32, Control = "input", Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement("V1.0", AdminJsonOptions.Default) }, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "effective_from", Label = "生效日期", DataType = "date", Control = "date", List = new() { Show = true, Sortable = true } },
            new() { Code = "effective_to", Label = "失效日期", DataType = "date", Control = "date", List = new() { Show = true, Sortable = true } },
            BoolField("is_default", "默认路线", defaultVal: false),
            StatusField(),
            RemarkField(500)
        ];
        cfg.Details =
        [
            new DetailTableConfig
            {
                Code = "steps", Title = "工序步骤", Kind = "edit", BlankRow = false, UniqueBy = ["seq"],
                Fields =
                [
                    new() { Code = "seq", Label = "工序号", DataType = "int", Control = "int", Required = true },
                    LookupField("operation_id", "工序", "md_operation", required: true),
                    new() { Code = "work_center_id", Label = "工作中心", DataType = "string", Length = 32, Control = "input" },
                    new()
                    {
                        Code = "qc_checkpoint_type", Label = "检验点", DataType = "string", Length = 16, Control = "select",
                        Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(QcCheckpointTypes.None, AdminJsonOptions.Default) },
                        Source = OptionsSource(
                            (QcCheckpointTypes.None, "无"),
                            (QcCheckpointTypes.First, "首检"),
                            (QcCheckpointTypes.Patrol, "巡检"),
                            (QcCheckpointTypes.Final, "末检"))
                    },
                    new() { Code = "predecessor_step_seq", Label = "前道工序号", DataType = "int", Control = "int" },
                    new() { Code = "successor_step_seq", Label = "后道工序号", DataType = "int", Control = "int" },
                    BoolField("is_report", "是否报工"),
                    BoolField("is_inspect", "是否质检"),
                    new() { Code = "setup_minutes", Label = "准备工时(分)", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal", Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(0m, AdminJsonOptions.Default) } },
                    new() { Code = "run_minutes", Label = "加工工时(分)", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal", Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(0m, AdminJsonOptions.Default) } },
                    new() { Code = "std_minutes", Label = "标准工时(分)", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal", Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(0m, AdminJsonOptions.Default) } },
                    RemarkField(255)
                ]
            }
        ];
        return cfg;
    }

    // 12. 物料清单 (BOM)
    private static PageConfig BuildBomConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("md_bom", "物料清单", "master", "masterDetail", parentMenuId, "NodeIndexOutlined", 12);
        cfg.Header.Fields =
        [
            LookupField("parent_material_id", "父件物料", "md_material", required: true, condition: true),
            new() { Code = "bom_version", Label = "BOM版本", DataType = "string", Length = 32, Control = "input", Required = true, Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement("V1.0", AdminJsonOptions.Default) }, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "effective_date", Label = "生效日期", DataType = "date", Control = "date", Required = true, Default = new() { Type = "today" }, List = new() { Show = true, Sortable = true } },
            new() { Code = "effective_to", Label = "失效日期", DataType = "date", Control = "date", List = new() { Show = true, Sortable = true } },
            BoolField("is_default", "默认版本", defaultVal: false),
            StatusField(),
            RemarkField(500)
        ];
        cfg.Details =
        [
            new DetailTableConfig
            {
                Code = "lines", Title = "子件明细", Kind = "edit", BlankRow = false,
                Fields =
                [
                    LookupField("child_material_id", "子件物料", "md_material", required: true),
                    new() { Code = "qty", Label = "单位用量", DataType = "decimal", Precision = 18, Scale = 6, Control = "decimal", Required = true },
                    LookupField("uom_id", "计量单位", "md_uom", required: true),
                    new() { Code = "scrap_rate", Label = "损耗率", DataType = "decimal", Precision = 8, Scale = 4, Control = "decimal", Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(0m, AdminJsonOptions.Default) } },
                    new()
                    {
                        Code = "issue_mode", Label = "发料方式", DataType = "string", Length = 16, Control = "select", Required = true,
                        Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(BomIssueModes.Pick, AdminJsonOptions.Default) },
                        Source = OptionsSource((BomIssueModes.Pick, "领料"), (BomIssueModes.Backflush, "倒扣"))
                    },
                    RemarkField(255)
                ]
            }
        ];
        return cfg;
    }

    // 13. 不良分类
    private static PageConfig BuildDefectCategoryConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("qm_defect_category", "不良分类", "quality", "single", parentMenuId, "FolderOutlined", 13);
        cfg.Header.Fields =
        [
            LookupField("parent_id", "上级分类", "qm_defect_category", required: false, condition: true),
            new() { Code = "code", Label = "分类编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "分类名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "tree_path", Label = "树路径", DataType = "string", Length = 500, Control = "input", Form = new() { Readonly = true }, List = new() { Show = false } },
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 14. 不良信息
    private static PageConfig BuildDefectConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("qm_defect", "不良信息", "quality", "single", parentMenuId, "WarningOutlined", 14);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "不良编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "不良名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            LookupField("category_id", "不良分类", "qm_defect_category", required: false, condition: true),
            new()
            {
                Code = "level", Label = "严重等级", DataType = "string", Length = 16, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(DefectLevels.Minor, AdminJsonOptions.Default) },
                Source = OptionsSource((DefectLevels.Critical, "严重"), (DefectLevels.Major, "一般"), (DefectLevels.Minor, "轻微")),
                List = new() { Show = true, Condition = true, Sortable = true }
            },
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }

    // 15. 检验项目
    private static PageConfig BuildInspectItemConfig(long parentMenuId)
    {
        var cfg = CreateBasePageConfig("qm_inspect_item", "检验项目", "quality", "single", parentMenuId, "CheckCircleOutlined", 15);
        cfg.Header.Fields =
        [
            new() { Code = "code", Label = "项目编码", DataType = "string", Length = 64, Control = "input", Required = true, Unique = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new() { Code = "name", Label = "项目名称", DataType = "string", Length = 120, Control = "input", Required = true, List = new() { Show = true, QuickFilter = true, Sortable = true } },
            new()
            {
                Code = "kind", Label = "检验类型", DataType = "string", Length = 16, Control = "select", Required = true,
                Default = new() { Type = "const", Value = JsonSerializer.SerializeToElement(InspectItemKinds.Count, AdminJsonOptions.Default) },
                Source = OptionsSource((InspectItemKinds.Count, "计数"), (InspectItemKinds.Measure, "计量"), (InspectItemKinds.Text, "文本")),
                List = new() { Show = true, Condition = true, Sortable = true }
            },
            new() { Code = "unit", Label = "计量单位", DataType = "string", Length = 32, Control = "input", List = new() { Show = true } },
            new() { Code = "std_value", Label = "标准值", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", List = new() { Show = true } },
            new() { Code = "upper", Label = "上限", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", List = new() { Show = true } },
            new() { Code = "lower", Label = "下限", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", List = new() { Show = true } },
            BoolField("is_key", "关键项", defaultVal: false),
            StatusField(),
            RemarkField(255)
        ];
        return cfg;
    }
}
