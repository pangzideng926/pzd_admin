using System.Globalization;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Opening.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Opening;

/// <summary>
/// 专用期初库存单（<c>inv_opening</c>）幂等种子器：
/// 在“库存中心”（<c>/inventory</c>）下播种「期初库存单」菜单、按钮权限、流水号规则与系统绑定低代码页面。
/// </summary>
public static class OpeningSeeder
{
    private const string PageCode = OpeningDocTypes.Opening;
    private const string PageTitle = "期初库存单";
    private const string PageIcon = "DatabaseOutlined";
    private const int MenuSort = 7;

    private static readonly (string Suffix, string Label)[] StandardButtons =
    [
        ("create", "新增"),
        ("update", "编辑"),
        ("delete", "删除"),
        ("import", "导入"),
        ("export", "导出"),
        ("audit", "审核"),
        ("unaudit", "反审核"),
        ("other", "其他操作")
    ];

    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var def = new OpeningDocTypeProvider().GetDefinitions().Single();

            var invDir = await EnsureInventoryDirectoryAsync(db, now, ct);
            var cfg = BuildOpeningPageConfig(invDir.Id);

            var sysSource = new DocumentSystemPageSource(def);
            var errors = PageConfigValidator.Validate(cfg)
                .Concat(PageConfigValidator.ValidateAgainstSystemSource(cfg, sysSource))
                .ToList();
            if (errors.Count > 0)
            {
                var detail = string.Join("; ", errors.Select(e => $"{e.Code}:{e.Path}:{e.Message}"));
                throw new InvalidOperationException($"期初库存单 '{cfg.Basic.Code}' PageConfig 校验失败: {detail}");
            }

            var pageMenu = await EnsurePageMenuAsync(db, invDir.Id, now, ct);
            var btnIds = await EnsurePageButtonsAsync(db, pageMenu.Id, now, ct);
            var allMenuIds = new List<long> { invDir.Id, pageMenu.Id };
            allMenuIds.AddRange(btnIds);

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
                if (tenantId > 0)
                {
                    await GrantMenusToTenantAndAdminRolesAsync(db, tenantId, allMenuIds, now, ct);
                    await EnsureSerialRuleAsync(db, tenantId, now, ct);
                }

                await EnsureTenantPageAsync(db, tenantId, cfg, def, pageMenu.Id, now, ct);
            }
        }
    }

    public static PageConfig BuildOpeningPageConfig(long parentMenuId = 0)
    {
        var headerFields = new List<FieldConfig>
        {
            new()
            {
                Code = "doc_no",
                Label = "单号",
                DataType = "string",
                Length = 64,
                Control = "serial",
                Required = true,
                Unique = true,
                Default = new FieldDefaultConfig
                {
                    Type = "serial",
                    Value = JsonSerializer.SerializeToElement(OpeningNumberRules.DefaultOpeningPattern, AdminJsonOptions.Default)
                },
                Form = new FieldFormConfig { Readonly = true },
                List = new FieldListConfig { Show = true, Width = 170, Sortable = true, QuickFilter = true, Condition = true }
            },
            LookupPageField("warehouse_id", "仓库", 32, "md_warehouse", showInList: true),
            DateTimeField("opening_date", "期初日期"),
            StringField("opening_batch", "期初批次", 64, quickFilter: true),
            BoolField("auto_audit", "保存即审核"),
            new()
            {
                Code = "remark",
                Label = "备注",
                DataType = "text",
                Length = 500,
                Control = "textarea",
                Form = new FieldFormConfig { Span = 2 },
                List = new FieldListConfig { Show = false, Width = 200 }
            }
        };

        var lineFields = new List<FieldConfig>
        {
            LookupPageField("material_id", "物料", 32, "md_material", required: true),
            LookupPageField("uom_id", "单位", 32, "md_uom"),
            DecimalField("qty", "期初数量", 18, 6, required: true, slot: "plan", summary: "sum"),
            DecimalField("executed_qty", "已入账数量", 18, 6, readOnly: true, slot: "done", summary: "sum"),
            LookupPageField("warehouse_id", "仓库", 32, "md_warehouse"),
            LookupPageField("location_id", "库位", 32, "md_location"),
            StringField("lot_no", "批次号", 64),
            DateTimeField("produce_date", "生产日期"),
            DateTimeField("expire_date", "有效期"),
            StringField("remark", "备注", 500)
        };

        var actions = new PageActionCollection
        {
            new() { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
            new() { Code = "edit", Label = "编辑", Sort = 2, Scope = "row", Handler = "builtin.edit", Permission = "update", Enabled = true },
            new() { Code = "view", Label = "查看", Sort = 3, Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
            new() { Code = "delete", Label = "删除", Sort = 4, Scope = "batch", Handler = "builtin.delete", Permission = "delete", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "import", Label = "导入", Sort = 5, Scope = "toolbar", Handler = "builtin.import", Permission = "import", Enabled = true },
            new() { Code = "export", Label = "导出", Sort = 6, Scope = "toolbar", Handler = "builtin.export", Permission = "export", Enabled = true },
            new() { Code = "print", Label = "打印", Sort = 7, Scope = "detailToolbar", Handler = "builtin.print", Permission = "other", Enabled = true },
            new() { Code = "trace", Label = "单据追溯", Sort = 8, Scope = "detailToolbar", Handler = "builtin.trace", Permission = "other", Enabled = true },
            new() { Code = "confirm", Label = "确认", Sort = 9, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "unconfirm", Label = "取消确认", Sort = 10, Scope = "batch", Handler = "builtin.flow.unconfirm", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "audit", Label = "审核", Sort = 11, Scope = "batch", Handler = "builtin.flow.audit", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "unaudit", Label = "反审核", Sort = 12, Scope = "batch", Handler = "builtin.flow.unaudit", Permission = "unaudit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "reject", Label = "驳回", Sort = 13, Scope = "detailToolbar", Handler = "builtin.flow.reject", Permission = "audit", Enabled = true, BlockedWhenHeld = true },
            new() { Code = "close", Label = "关闭", Sort = 14, Scope = "detailToolbar", Handler = "builtin.flow.close", Permission = "other", Enabled = true },
            new() { Code = "reopen", Label = "重开", Sort = 15, Scope = "detailToolbar", Handler = "builtin.flow.reopen", Permission = "other", Enabled = true }
        };

        var cfg = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = PageCode,
                Name = PageTitle,
                Category = "business",
                Storage = "system",
                SystemSource = PageCode,
                Layout = "masterDetail",
                Audit = "confirmAudit",
                AutoAudit = JsonSerializer.SerializeToElement(new { param = OpeningParamKeys.DocAutoAudit }, AdminJsonOptions.Default),
                OpenMode = "drawer",
                Drawer = new DrawerConfig { Placement = "right", Size = 75 },
                Description = "专用期初库存建账单（审核过账记入期初入库，不与日常其他入库混淆）"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields = headerFields
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "期初明细",
                    Kind = "edit",
                    MinRows = 1,
                    AllowAdd = true,
                    AllowDelete = true,
                    BlankRow = true,
                    Fields = lineFields
                },
                new DetailTableConfig
                {
                    Code = "barcodes",
                    Title = "条码记录",
                    Kind = "record",
                    MinRows = 0,
                    AllowAdd = false,
                    AllowDelete = false,
                    BlankRow = false,
                    Fields = CreateBarcodeFields()
                }
            ],
            Actions = actions,
            Menu = new PageMenuConfig
            {
                ParentId = parentMenuId.ToString(CultureInfo.InvariantCulture),
                Icon = PageIcon,
                Sort = MenuSort,
                Client = "All"
            }
        };

        PageLookupEnhancementMigrator.ApplyToConfigs([cfg]);
        return cfg;
    }

    private static async Task<SysMenu> EnsureInventoryDirectoryAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == "/inventory")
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
        await db.Insertable(dir).ExecuteCommandAsync(ct);
        return dir;
    }

    private static async Task<SysMenu> EnsurePageMenuAsync(
        ISqlSugarClient db,
        long parentId,
        DateTime now,
        CancellationToken ct)
    {
        var routePath = $"/lc/{PageCode}";
        var permCode = $"lc:{PageCode}:select";

        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Menu
                     && (m.PermissionCode == permCode || m.Path == routePath))
            .FirstAsync(ct);

        if (existing is not null)
        {
            return existing;
        }

        var menu = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = parentId,
            Type = MenuType.Menu,
            Title = PageTitle,
            Path = routePath,
            Component = "LowCodeRuntime",
            Icon = PageIcon,
            PermissionCode = permCode,
            Sort = MenuSort,
            Visible = true,
            KeepAlive = true,
            Client = MenuClient.All,
            CreatedAt = now,
            UpdatedAt = now
        };
        await db.Insertable(menu).ExecuteCommandAsync(ct);
        return menu;
    }

    private static async Task<List<long>> EnsurePageButtonsAsync(
        ISqlSugarClient db,
        long pageMenuId,
        DateTime now,
        CancellationToken ct)
    {
        var desired = StandardButtons
            .Select((b, idx) => (PermCode: $"lc:{PageCode}:{b.Suffix}", b.Label, Sort: idx + 1))
            .ToList();

        var desiredCodes = desired.Select(d => d.PermCode).ToList();
        var existingByCode = (await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && m.Type == MenuType.Button
                         && m.PermissionCode != null && desiredCodes.Contains(m.PermissionCode))
                .ToListAsync(ct))
            .GroupBy(m => m.PermissionCode!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var toInsert = new List<SysMenu>();
        var resultIds = new List<long>(desired.Count);

        foreach (var (permCode, label, sort) in desired)
        {
            if (existingByCode.TryGetValue(permCode, out var found))
            {
                resultIds.Add(found.Id);
                continue;
            }

            var btn = new SysMenu
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                ParentId = pageMenuId,
                Type = MenuType.Button,
                Title = label,
                PermissionCode = permCode,
                Sort = sort,
                Visible = false,
                KeepAlive = false,
                Client = MenuClient.All,
                CreatedAt = now,
                UpdatedAt = now
            };
            toInsert.Add(btn);
            resultIds.Add(btn.Id);
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }

        return resultIds;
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

        if (adminRoleIds.Count == 0)
        {
            return;
        }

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

    private static async Task EnsureSerialRuleAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var exists = await db.Queryable<SysSerialRule>()
            .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.Code == OpeningNumberRules.Opening, ct);

        if (exists)
        {
            return;
        }

        await db.Insertable(new SysSerialRule
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Code = OpeningNumberRules.Opening,
            Name = "期初库存单编号",
            Pattern = OpeningNumberRules.DefaultOpeningPattern,
            ResetBy = SerialResetBy.Day,
            CreatedAt = now,
            UpdatedAt = now
        }).ExecuteCommandAsync(ct);
    }

    private static async Task EnsureTenantPageAsync(
        ISqlSugarClient db,
        long tenantId,
        PageConfig cfg,
        DocTypeDefinition def,
        long menuId,
        DateTime now,
        CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(cfg, AdminJsonOptions.Default);
        var page = await db.Queryable<LcPage>()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.Code == PageCode)
            .FirstAsync(ct);

        if (page is null)
        {
            page = new LcPage
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = PageCode,
                Name = PageTitle,
                Status = LcPageStatus.Published,
                DraftJson = json,
                PublishedVersion = 1,
                PublishedAt = now,
                MenuId = menuId,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(page).ExecuteCommandAsync(ct);

            await db.Insertable(new LcPageVersion
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageId = page.Id,
                Version = 1,
                ConfigJson = json,
                DdlJson = "[]",
                PublishedBy = 0,
                PublishedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            }).ExecuteCommandAsync(ct);
        }
        else if (page.MenuId != menuId)
        {
            await db.Updateable<LcPage>()
                .SetColumns(p => new LcPage { MenuId = menuId, UpdatedAt = now })
                .Where(p => p.Id == page.Id)
                .ExecuteCommandAsync(ct);
        }

        await db.Updateable<SysMenu>()
            .SetColumns(m => new SysMenu { LowCodeFormId = page.Id, UpdatedAt = now })
            .Where(m => m.Id == menuId && m.LowCodeFormId == null)
            .ExecuteCommandAsync(ct);

        await EnsureTableMetadataAsync(db, tenantId, page.Id, cfg, def, now, ct);
    }

    private static async Task EnsureTableMetadataAsync(
        ISqlSugarClient db,
        long tenantId,
        long pageId,
        PageConfig cfg,
        DocTypeDefinition def,
        DateTime now,
        CancellationToken ct)
    {
        var existingTables = (await db.Queryable<LcTable>()
                .Where(t => t.TenantId == tenantId && !t.IsDeleted && t.PageId == pageId)
                .ToListAsync(ct))
            .ToDictionary(t => t.Code, StringComparer.Ordinal);

        var tablesToInsert = new List<LcTable>();
        if (!existingTables.TryGetValue("header", out var headerTable))
        {
            headerTable = new LcTable
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageId = pageId,
                Role = LcTableRole.Header,
                Code = "header",
                PhysicalName = def.Tables.HeaderTable,
                Name = cfg.Basic.Name,
                Sort = 0,
                Status = LcMetaStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            };
            tablesToInsert.Add(headerTable);
            existingTables["header"] = headerTable;
        }

        var sort = 1;
        foreach (var detail in cfg.Details ?? [])
        {
            if (!existingTables.ContainsKey(detail.Code))
            {
                var phys = detail.Code switch
                {
                    "lines" => def.Tables.LineTable,
                    "barcodes" => def.Tables.BarcodeTable ?? $"{def.Tables.HeaderTable}_barcode",
                    _ => $"{def.Tables.HeaderTable}_{detail.Code}"
                };
                var tbl = new LcTable
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    PageId = pageId,
                    Role = LcTableRole.Detail,
                    Code = detail.Code,
                    PhysicalName = phys,
                    Name = detail.Title,
                    Sort = sort,
                    Status = LcMetaStatus.Active,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                tablesToInsert.Add(tbl);
                existingTables[detail.Code] = tbl;
            }
            sort++;
        }

        if (tablesToInsert.Count > 0)
        {
            await db.Insertable(tablesToInsert).ExecuteCommandAsync(ct);
        }

        var tableIds = existingTables.Values.Select(t => t.Id).ToList();
        var existingCols = (await db.Queryable<LcColumn>()
                .Where(c => c.TenantId == tenantId && !c.IsDeleted && tableIds.Contains(c.TableId))
                .ToListAsync(ct))
            .Select(c => (c.TableId, c.Code))
            .ToHashSet();

        var colsToInsert = new List<LcColumn>();
        void CollectCols(LcTable tbl, IEnumerable<FieldConfig> fields)
        {
            var cSort = 1;
            foreach (var f in fields)
            {
                if (!existingCols.Contains((tbl.Id, f.Code)))
                {
                    colsToInsert.Add(new LcColumn
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        TableId = tbl.Id,
                        Code = f.Code,
                        Name = f.Label,
                        DataType = f.DataType,
                        Length = f.Length,
                        Precision = f.Precision,
                        Scale = f.Scale,
                        Required = f.Required,
                        Unique = f.Unique,
                        Sort = cSort,
                        Status = LcMetaStatus.Active,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                    existingCols.Add((tbl.Id, f.Code));
                }
                cSort++;
            }
        }

        CollectCols(existingTables["header"], cfg.Header?.Fields ?? []);
        foreach (var d in cfg.Details ?? [])
        {
            if (existingTables.TryGetValue(d.Code, out var dtbl))
            {
                CollectCols(dtbl, d.Fields ?? []);
            }
        }

        if (colsToInsert.Count > 0)
        {
            await db.Insertable(colsToInsert).ExecuteCommandAsync(ct);
        }
    }

    private static List<FieldConfig> CreateBarcodeFields()
        =>
        [
            StringField("line_id", "明细行ID", 32, readOnly: true),
            new()
            {
                Code = "barcode_code",
                Label = "条码编号",
                DataType = "string",
                Length = 64,
                Control = "input",
                Required = true,
                List = new FieldListConfig { Show = true, Width = 170 }
            },
            DecimalField("qty", "数量", 18, 6, readOnly: true),
            StringField("lot_no", "批次号", 64, readOnly: true),
            StringField("warehouse_id", "仓库", 32, readOnly: true),
            StringField("location_id", "库位", 32, readOnly: true),
            StringField("action", "动作", 32, readOnly: true),
            BoolField("is_reversed", "已冲销", readOnly: true),
            StringField("remark", "备注", 500, readOnly: true)
        ];

    private static FieldConfig StringField(string code, string label, int length, bool readOnly = false, bool quickFilter = false)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "string",
            Length = length,
            Control = "input",
            Form = readOnly ? new FieldFormConfig { Readonly = true } : null,
            List = new FieldListConfig { Show = true, Width = 140, QuickFilter = quickFilter }
        };

    private static FieldConfig DecimalField(
        string code,
        string label,
        int precision,
        int scale,
        bool required = false,
        bool readOnly = false,
        string? slot = null,
        string? summary = null)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "decimal",
            Precision = precision,
            Scale = scale,
            Control = "decimal",
            Required = required,
            Slot = slot,
            Default = required ? null : new FieldDefaultConfig { Type = "const", Value = JsonSerializer.SerializeToElement(0m, AdminJsonOptions.Default) },
            Form = readOnly ? new FieldFormConfig { Readonly = true } : null,
            List = new FieldListConfig { Show = true, Width = 120, Summary = summary }
        };

    private static FieldConfig DateTimeField(string code, string label)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "datetime",
            Control = "datetime",
            List = new FieldListConfig { Show = true, Width = 160, Sortable = true, Condition = true }
        };

    private static FieldConfig BoolField(string code, string label, bool readOnly = false)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "bool",
            Control = "switch",
            Default = new FieldDefaultConfig { Type = "const", Value = JsonSerializer.SerializeToElement(false, AdminJsonOptions.Default) },
            Form = readOnly ? new FieldFormConfig { Readonly = true } : null,
            List = new FieldListConfig { Show = true, Width = 100 }
        };

    private static FieldConfig LookupPageField(string code, string label, int length, string pageCode, bool required = false, bool showInList = true)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "string",
            Length = length,
            Control = "lookup",
            Required = required,
            Source = new DataSourceRef
            {
                Type = "page",
                PageCode = pageCode,
                ValueField = "id",
                LabelField = "name"
            },
            List = new FieldListConfig { Show = showInList, Width = 150 }
        };
}
