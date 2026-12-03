using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.SystemBinding;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Purchase;

/// <summary>
/// 采购仓储模块幂等初始化种子数据：
/// 1) 「采购仓储」目录菜单（<c>/pur</c>，sort 45）与 7 个已发布系统绑定低代码页面及标准/独立权限按钮；
/// 2) 7 条单据编号规则（<see cref="SysSerialRule"/>）；
/// 3) 8 条 P1～P5 及退货单据流转规则（<see cref="LcTransition"/>）；
/// 4) 面向全部活跃租户与管理员角色的菜单/按钮授权。
/// </summary>
public static class PurchaseSeeder
{
    public const string RootDirectoryPath = "/pur";
    public const string RootDirectoryTitle = "采购仓储";
    public const int RootDirectorySort = 45;

    private sealed record PageSeedSpec(
        string PageCode,
        string Title,
        string Icon,
        int Sort,
        string SerialRuleCode,
        string SerialRuleName,
        string SerialPattern,
        IReadOnlyList<(string PermCode, string Label)> ExtraButtons,
        Func<PageSeedSpec, long, PageConfig> ConfigBuilder);

    private static readonly IReadOnlyList<PageSeedSpec> PageSpecs =
    [
        new(PurchaseDocTypes.Order, "采购订单", "ShoppingCartOutlined", 1,
            PurchaseNumberRules.Order, "采购订单编号", PurchaseNumberRules.DefaultOrderPattern,
            [], BuildOrderPageConfig),
        new(PurchaseDocTypes.Delivery, "送货单", "CarOutlined", 2,
            PurchaseNumberRules.Delivery, "采购送货单编号", PurchaseNumberRules.DefaultDeliveryPattern,
            [], BuildDeliveryPageConfig),
        new(PurchaseDocTypes.Receive, "暂收单", "InboxOutlined", 3,
            PurchaseNumberRules.Receive, "采购暂收单编号", PurchaseNumberRules.DefaultReceivePattern,
            [], BuildReceivePageConfig),
        new(PurchaseDocTypes.Iqc, "来料检验单", "SafetyCertificateOutlined", 4,
            PurchaseNumberRules.Iqc, "来料检验单编号", PurchaseNumberRules.DefaultIqcPattern,
            [], BuildIqcPageConfig),
        new(PurchaseDocTypes.Receipt, "采购入库单", "ImportOutlined", 5,
            PurchaseNumberRules.Receipt, "采购入库单编号", PurchaseNumberRules.DefaultReceiptPattern,
            [], BuildReceiptPageConfig),
        new(PurchaseDocTypes.TempReceipt, "暂收入库单", "ContainerOutlined", 6,
            PurchaseNumberRules.TempReceipt, "暂收入库单编号", PurchaseNumberRules.DefaultTempReceiptPattern,
            [], BuildTempReceiptPageConfig),
        new(PurchaseDocTypes.Return, "采购退货单", "RollbackOutlined", 7,
            PurchaseNumberRules.Return, "采购退货单编号", PurchaseNumberRules.DefaultReturnPattern,
            [
                (PurchasePermissions.ReturnOverReturn, "超退"),
                (PurchasePermissions.ReturnAuditNoSource, "无源审核")
            ],
            BuildReturnPageConfig)
    ];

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

    /// <summary>
    /// 幂等执行采购仓储模块种子初始化。
    /// </summary>
    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var definitions = new PurchaseDocTypeProvider()
                .GetDefinitions()
                .ToDictionary(d => d.Code, StringComparer.Ordinal);

            // 1. 平台级目录与页面菜单（幂等）
            var dirMenu = await EnsureDirectoryMenuAsync(db, now, ct);
            var configs = BuildAllPageConfigs(dirMenu.Id);
            var configsByCode = configs.ToDictionary(c => c.Basic.Code, StringComparer.Ordinal);

            // 启动期硬校验：全部 7 页必须通过 PageConfigValidator.Validate + ValidateAgainstSystemSource
            foreach (var cfg in configs)
            {
                var def = definitions[cfg.Basic.Code];
                var sysSource = new DocumentSystemPageSource(def);
                var errors = PageConfigValidator.Validate(cfg)
                    .Concat(PageConfigValidator.ValidateAgainstSystemSource(cfg, sysSource))
                    .ToList();
                if (errors.Count > 0)
                {
                    var detail = string.Join("; ", errors.Select(e => $"{e.Code}:{e.Path}:{e.Message}"));
                    throw new InvalidOperationException($"采购页面 '{cfg.Basic.Code}' PageConfig 校验失败: {detail}");
                }
            }

            var transitions = BuildAllTransitions();
            foreach (var rule in transitions)
            {
                TransitionRuleValidator.ValidateAndThrow(rule, configsByCode, []);
            }

            var pageMenuIdsByCode = new Dictionary<string, long>(StringComparer.Ordinal);
            var allMenuIds = new List<long> { dirMenu.Id };

            foreach (var spec in PageSpecs)
            {
                var pageMenu = await EnsurePageMenuAsync(db, dirMenu.Id, spec, now, ct);
                pageMenuIdsByCode[spec.PageCode] = pageMenu.Id;
                allMenuIds.Add(pageMenu.Id);

                var btnIds = await EnsurePageButtonsAsync(db, pageMenu.Id, spec, now, ct);
                allMenuIds.AddRange(btnIds);
            }

            // 2. 多租户资产：LcPage/LcPageVersion/LcTable/LcColumn + SysSerialRule + LcTransition + 授权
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
                    await EnsureSerialRulesAsync(db, tenantId, now, ct);
                }

                await EnsureTenantPagesAsync(db, tenantId, configsByCode, definitions, pageMenuIdsByCode, now, ct);

                if (tenantId > 0)
                {
                    await EnsureTransitionsAsync(db, tenantId, transitions, now, ct);
                }
            }
        }
    }

    /// <summary>
    /// 构造全部 7 个已发布采购单据页面的 <see cref="PageConfig"/>。
    /// </summary>
    public static IReadOnlyList<PageConfig> BuildAllPageConfigs(long parentMenuId = 0)
    {
        var configs = PageSpecs.Select(spec => spec.ConfigBuilder(spec, parentMenuId)).ToList();
        PageLookupEnhancementMigrator.ApplyToConfigs(configs);
        return configs;
    }

    /// <summary>
    /// 构造采购 P1～P5 及退货的 8 条单据流转规则（<see cref="TransitionRuleConfig"/>）。
    /// </summary>
    public static IReadOnlyList<TransitionRuleConfig> BuildAllTransitions()
    {
        return
        [
            BuildTransitionRule(
                code: "pur_order_to_receipt",
                name: "采购订单转采购入库单",
                sourcePage: PurchaseDocTypes.Order,
                targetPage: PurchaseDocTypes.Receipt,
                plusSlots: ["plan"],
                minusSlots: ["done"],
                extraLineMap: new Dictionary<string, string>(StringComparer.Ordinal) { ["unit_price"] = "unit_price" },
                description: "P1 直入路径：采购订单下推/拉单生成采购入库单（由 ReceiptChainWritebackExtension 负责链路回写）"),

            BuildTransitionRule(
                code: "pur_order_to_delivery",
                name: "采购订单转送货单",
                sourcePage: PurchaseDocTypes.Order,
                targetPage: PurchaseDocTypes.Delivery,
                plusSlots: ["plan"],
                minusSlots: ["done"],
                extraLineMap: null,
                description: "采购订单下推/拉单生成送货单"),

            BuildTransitionRule(
                code: "pur_delivery_to_receipt",
                name: "送货单转采购入库单",
                sourcePage: PurchaseDocTypes.Delivery,
                targetPage: PurchaseDocTypes.Receipt,
                plusSlots: ["plan"],
                minusSlots: ["done"],
                extraLineMap: null,
                description: "P2 送货直入路径：送货单下推/拉单生成采购入库单（由 ReceiptChainWritebackExtension 负责链路回写）"),

            BuildTransitionRule(
                code: "pur_delivery_to_receive",
                name: "送货单转暂收单",
                sourcePage: PurchaseDocTypes.Delivery,
                targetPage: PurchaseDocTypes.Receive,
                plusSlots: ["plan"],
                minusSlots: ["done"],
                extraLineMap: null,
                description: "P3/P5 送货暂收路径：送货单下推/拉单生成暂收单"),

            BuildTransitionRule(
                code: "pur_order_to_receive",
                name: "采购订单转暂收单",
                sourcePage: PurchaseDocTypes.Order,
                targetPage: PurchaseDocTypes.Receive,
                plusSlots: ["plan"],
                minusSlots: ["done"],
                extraLineMap: null,
                description: "P4 订单暂收路径：采购订单下推/拉单生成暂收单"),

            BuildTransitionRule(
                code: "pur_receive_to_temp_receipt",
                name: "暂收单转暂收入库单",
                sourcePage: PurchaseDocTypes.Receive,
                targetPage: PurchaseDocTypes.TempReceipt,
                plusSlots: ["plan"],
                minusSlots: ["done"],
                extraLineMap: null,
                description: "P3/P4 免检暂收入库路径：暂收单下推/拉单生成暂收入库单（由 ReceiptChainWritebackExtension 负责链路回写）"),

            BuildTransitionRule(
                code: "pur_iqc_to_receipt",
                name: "来料检验单转采购入库单",
                sourcePage: PurchaseDocTypes.Iqc,
                targetPage: PurchaseDocTypes.Receipt,
                plusSlots: ["ok"],
                minusSlots: ["done"],
                extraLineMap: new Dictionary<string, string>(StringComparer.Ordinal) { ["receive_line_id"] = "receive_line_id" },
                description: "P5 检验入库路径：来料检验单按合格数量(ok - done)下推/拉单生成采购入库单"),

            BuildTransitionRule(
                code: "pur_receipt_to_return",
                name: "采购入库单转采购退货单",
                sourcePage: PurchaseDocTypes.Receipt,
                targetPage: PurchaseDocTypes.Return,
                plusSlots: ["plan"],
                minusSlots: ["returned"],
                extraLineMap: new Dictionary<string, string>(StringComparer.Ordinal) { ["unit_price"] = "unit_price" },
                description: "采购退货路径：采购入库单按可退数量(plan - returned)下推/拉单生成采购退货单（由 ReturnWritebackExtension 负责回写）")
        ];
    }

    private static TransitionRuleConfig BuildTransitionRule(
        string code,
        string name,
        string sourcePage,
        string targetPage,
        List<string> plusSlots,
        List<string> minusSlots,
        Dictionary<string, string>? extraLineMap,
        string description)
    {
        var headMap = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["partner_id"] = JsonSerializer.SerializeToElement("partner_id", AdminJsonOptions.Default),
            ["warehouse_id"] = JsonSerializer.SerializeToElement("warehouse_id", AdminJsonOptions.Default),
            ["source_doc_no"] = JsonSerializer.SerializeToElement("doc_no", AdminJsonOptions.Default)
        };

        var lineMap = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["material_id"] = JsonSerializer.SerializeToElement("material_id", AdminJsonOptions.Default),
            ["uom_id"] = JsonSerializer.SerializeToElement("uom_id", AdminJsonOptions.Default),
            ["warehouse_id"] = JsonSerializer.SerializeToElement("warehouse_id", AdminJsonOptions.Default),
            ["location_id"] = JsonSerializer.SerializeToElement("location_id", AdminJsonOptions.Default),
            ["to_warehouse_id"] = JsonSerializer.SerializeToElement("to_warehouse_id", AdminJsonOptions.Default),
            ["to_location_id"] = JsonSerializer.SerializeToElement("to_location_id", AdminJsonOptions.Default),
            ["lot_no"] = JsonSerializer.SerializeToElement("lot_no", AdminJsonOptions.Default)
        };

        if (extraLineMap is not null)
        {
            foreach (var kv in extraLineMap)
            {
                lineMap[kv.Key] = JsonSerializer.SerializeToElement(kv.Value, AdminJsonOptions.Default);
            }
        }

        return new TransitionRuleConfig
        {
            Code = code,
            Name = name,
            Sources = [new TransitionEndpointRef { Page = sourcePage, Detail = "lines" }],
            Target = new TransitionTargetRef { Page = targetPage, Detail = "lines", Slot = "plan" },
            Remaining = new TransitionRemainingFormula { Plus = plusSlots, Minus = minusSlots },
            Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
            RequireSourceStatus = "audited",
            SourceRequired = string.Equals(targetPage, PurchaseDocTypes.Return, StringComparison.Ordinal),
            TargetStatus = "draft",
            FieldMap = new TransitionFieldMap
            {
                Head = headMap,
                Line = lineMap
            },
            // 链路 executed_qty / returned_qty 由 PurchaseExtensions（ReceiptChainWritebackExtension / ReturnWritebackExtension）统一回写，
            // 此处保持空 Writebacks 以免在相同槽位重复累加。
            Writebacks = []
        };
    }

    #region 菜单、按钮与租户/角色授权

    private static async Task<SysMenu> EnsureDirectoryMenuAsync(
        ISqlSugarClient db,
        DateTime now,
        CancellationToken ct)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Directory && m.Path == RootDirectoryPath)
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
            Title = RootDirectoryTitle,
            Path = RootDirectoryPath,
            Icon = "ShoppingCartOutlined",
            PermissionCode = null,
            Sort = RootDirectorySort,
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
        PageSeedSpec spec,
        DateTime now,
        CancellationToken ct)
    {
        var routePath = $"/lc/{spec.PageCode}";
        var permCode = $"lc:{spec.PageCode}:select";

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
            Title = spec.Title,
            Path = routePath,
            Component = "LowCodeRuntime",
            Icon = spec.Icon,
            PermissionCode = permCode,
            Sort = spec.Sort,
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
        PageSeedSpec spec,
        DateTime now,
        CancellationToken ct)
    {
        var desired = new List<(string PermCode, string Label, int Sort)>(StandardButtons.Length + spec.ExtraButtons.Count);
        var sort = 1;
        foreach (var (suffix, label) in StandardButtons)
        {
            desired.Add(($"lc:{spec.PageCode}:{suffix}", label, sort++));
        }
        foreach (var (permCode, label) in spec.ExtraButtons)
        {
            desired.Add((permCode, label, sort++));
        }

        var desiredCodes = desired.Select(d => d.PermCode).ToList();
        var existing = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type == MenuType.Button
                     && m.PermissionCode != null && desiredCodes.Contains(m.PermissionCode))
            .ToListAsync(ct);

        var existingByCode = existing
            .GroupBy(m => m.PermissionCode!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var toInsert = new List<SysMenu>();
        var resultIds = new List<long>(desired.Count);

        foreach (var (permCode, label, btnSort) in desired)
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
                Sort = btnSort,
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
            foreach (var rid in urRoleIds)
            {
                adminRoleIds.Add(rid);
            }
        }

        var namedAdminRoleIds = await db.Queryable<SysRole>()
            .Where(r => r.TenantId == tenantId && !r.IsDeleted
                     && (r.Code == "admin" || r.Code == "tenant_admin" || r.Code == "super_admin"))
            .Select(r => r.Id)
            .ToListAsync(ct);
        foreach (var rid in namedAdminRoleIds)
        {
            adminRoleIds.Add(rid);
        }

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

    #endregion

    #region 租户页面、版本、物理表元数据、编号规则与流转规则

    private static async Task EnsureTenantPagesAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyDictionary<string, PageConfig> configsByCode,
        IReadOnlyDictionary<string, Documents.Abstractions.DocTypeDefinition> definitions,
        IReadOnlyDictionary<string, long> pageMenuIdsByCode,
        DateTime now,
        CancellationToken ct)
    {
        var pageCodes = PageSpecs.Select(s => s.PageCode).ToList();
        var existingPages = await db.Queryable<LcPage>()
            .Where(p => p.TenantId == tenantId && !p.IsDeleted && pageCodes.Contains(p.Code))
            .ToListAsync(ct);
        var pagesByCode = existingPages
            .GroupBy(p => p.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var spec in PageSpecs)
        {
            var cfg = configsByCode[spec.PageCode];
            var def = definitions[spec.PageCode];
            var json = JsonSerializer.Serialize(cfg, AdminJsonOptions.Default);
            var menuId = pageMenuIdsByCode[spec.PageCode];

            if (!pagesByCode.TryGetValue(spec.PageCode, out var page))
            {
                page = new LcPage
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Code = spec.PageCode,
                    Name = spec.Title,
                    Status = LcPageStatus.Published,
                    DraftJson = json,
                    PublishedVersion = 1,
                    PublishedAt = now,
                    MenuId = menuId,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(page).ExecuteCommandAsync(ct);

                var version = new LcPageVersion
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
                };
                await db.Insertable(version).ExecuteCommandAsync(ct);
            }
            else
            {
                var targetVersion = Math.Max(1, page.PublishedVersion);
                var existingVersion = await db.Queryable<LcPageVersion>()
                    .Where(v => v.TenantId == tenantId && !v.IsDeleted && v.PageId == page.Id && v.Version == targetVersion)
                    .FirstAsync(ct);

                if (existingVersion is null)
                {
                    await db.Insertable(new LcPageVersion
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        PageId = page.Id,
                        Version = targetVersion,
                        ConfigJson = json,
                        DdlJson = "[]",
                        PublishedBy = 0,
                        PublishedAt = now,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync(ct);
                }
                else if (TryMergeMissingBuiltinFields(existingVersion.ConfigJson, cfg, out var mergedVersionJson))
                {
                    await db.Updateable<LcPageVersion>()
                        .SetColumns(v => new LcPageVersion { ConfigJson = mergedVersionJson, UpdatedAt = now })
                        .Where(v => v.Id == existingVersion.Id)
                        .ExecuteCommandAsync(ct);
                }

                var draftUpdated = TryMergeMissingBuiltinFields(page.DraftJson, cfg, out var mergedDraftJson);
                if (page.MenuId != menuId || draftUpdated)
                {
                    await db.Updateable<LcPage>()
                        .SetColumns(p => new LcPage
                        {
                            MenuId = menuId,
                            DraftJson = draftUpdated ? mergedDraftJson : p.DraftJson,
                            UpdatedAt = now
                        })
                        .Where(p => p.Id == page.Id)
                        .ExecuteCommandAsync(ct);
                }
            }

            // 同步菜单关联的 LowCodeFormId（首个有效租户的页面为准）
            await db.Updateable<SysMenu>()
                .SetColumns(m => new SysMenu { LowCodeFormId = page.Id, UpdatedAt = now })
                .Where(m => m.Id == menuId && m.LowCodeFormId == null)
                .ExecuteCommandAsync(ct);

            await EnsureTableMetadataAsync(db, tenantId, page.Id, cfg, def, now, ct);
        }
    }

    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 幂等补齐既有存量页面草稿/发布快照中缺失的系统单头或明细字段（不覆盖用户已有字段定义）。
    /// </summary>
    private static bool TryMergeMissingBuiltinFields(
        string? rawJson,
        PageConfig templateConfig,
        out string mergedJson)
    {
        mergedJson = rawJson ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        PageConfig? existingConfig;
        try
        {
            existingConfig = JsonSerializer.Deserialize<PageConfig>(rawJson, CaseInsensitiveJsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (existingConfig is null)
        {
            return false;
        }

        var headerChanged = AppendMissingFields(existingConfig.Header.Fields, templateConfig.Header.Fields);
        var detailsChanged = false;

        foreach (var tmplDetail in templateConfig.Details ?? [])
        {
            var existingDetail = existingConfig.Details?
                .FirstOrDefault(d => string.Equals(d.Code, tmplDetail.Code, StringComparison.OrdinalIgnoreCase));
            if (existingDetail is not null)
            {
                detailsChanged |= AppendMissingFields(existingDetail.Fields, tmplDetail.Fields);
            }
        }

        if (!headerChanged && !detailsChanged)
        {
            return false;
        }

        var rootNode = JsonNode.Parse(rawJson) as JsonObject;
        if (rootNode is null)
        {
            mergedJson = JsonSerializer.Serialize(existingConfig, AdminJsonOptions.Default);
            return true;
        }

        if (headerChanged)
        {
            rootNode["header"] = JsonSerializer.SerializeToNode(existingConfig.Header, AdminJsonOptions.Default);
        }

        if (detailsChanged)
        {
            rootNode["details"] = JsonSerializer.SerializeToNode(existingConfig.Details, AdminJsonOptions.Default);
        }

        mergedJson = rootNode.ToJsonString(AdminJsonOptions.Default);
        return true;
    }

    private static bool AppendMissingFields(
        List<FieldConfig> targetFields,
        IReadOnlyList<FieldConfig>? templateFields)
    {
        if (templateFields is null || templateFields.Count == 0)
        {
            return false;
        }

        var existingCodes = targetFields
            .Select(f => f.Code)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var changed = false;
        foreach (var field in templateFields)
        {
            if (string.IsNullOrWhiteSpace(field.Code) || !existingCodes.Add(field.Code))
            {
                continue;
            }

            targetFields.Add(field);
            changed = true;
        }

        return changed;
    }

    private static async Task EnsureTableMetadataAsync(
        ISqlSugarClient db,
        long tenantId,
        long pageId,
        PageConfig cfg,
        Documents.Abstractions.DocTypeDefinition def,
        DateTime now,
        CancellationToken ct)
    {
        var existingTables = await db.Queryable<LcTable>()
            .Where(t => t.TenantId == tenantId && !t.IsDeleted && t.PageId == pageId)
            .ToListAsync(ct);

        var tablesByCode = existingTables
            .GroupBy(t => t.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var tablesToInsert = new List<LcTable>();

        if (!tablesByCode.TryGetValue("header", out var headerTable))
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
            tablesByCode["header"] = headerTable;
        }

        var detailSort = 1;
        foreach (var detail in cfg.Details ?? [])
        {
            if (!tablesByCode.ContainsKey(detail.Code))
            {
                var physical = (string.Equals(detail.Code, "barcodes", StringComparison.Ordinal)
                    ? def.Tables.BarcodeTable
                    : def.Tables.LineTable) ?? $"{def.Tables.HeaderTable}_{detail.Code}";
                var detailTable = new LcTable
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    PageId = pageId,
                    Role = LcTableRole.Detail,
                    Code = detail.Code,
                    PhysicalName = physical,
                    Name = detail.Title,
                    Sort = detailSort,
                    Status = LcMetaStatus.Active,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                tablesToInsert.Add(detailTable);
                tablesByCode[detail.Code] = detailTable;
            }
            detailSort++;
        }

        if (tablesToInsert.Count > 0)
        {
            await db.Insertable(tablesToInsert).ExecuteCommandAsync(ct);
        }

        await EnsureColumnsAsync(db, tenantId, headerTable.Id, cfg.Header.Fields, now, ct);
        foreach (var detail in cfg.Details ?? [])
        {
            if (tablesByCode.TryGetValue(detail.Code, out var dTable))
            {
                await EnsureColumnsAsync(db, tenantId, dTable.Id, detail.Fields, now, ct);
            }
        }
    }

    private static async Task EnsureColumnsAsync(
        ISqlSugarClient db,
        long tenantId,
        long tableId,
        IReadOnlyList<FieldConfig> fields,
        DateTime now,
        CancellationToken ct)
    {
        var existingCodes = (await db.Queryable<LcColumn>()
                .Where(c => c.TenantId == tenantId && !c.IsDeleted && c.TableId == tableId)
                .Select(c => c.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var cols = new List<LcColumn>();
        var sort = 1;
        foreach (var field in fields)
        {
            if (existingCodes.Contains(field.Code))
            {
                sort++;
                continue;
            }

            cols.Add(new LcColumn
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                TableId = tableId,
                Code = field.Code,
                Name = field.Label,
                DataType = field.DataType,
                Length = field.Length,
                Precision = field.Precision,
                Scale = field.Scale,
                Required = field.Required,
                Unique = field.Unique,
                DefaultValue = field.Default?.Value is { ValueKind: not JsonValueKind.Null } v ? v.ToString() : null,
                DictCode = field.Source?.DictCode,
                Status = LcMetaStatus.Active,
                Sort = sort++,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        if (cols.Count > 0)
        {
            await db.Insertable(cols).ExecuteCommandAsync(ct);
        }
    }

    private static async Task EnsureSerialRulesAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var ruleCodes = PageSpecs.Select(s => s.SerialRuleCode).ToList();
        var existing = (await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == tenantId && !r.IsDeleted && ruleCodes.Contains(r.Code))
                .Select(r => r.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = PageSpecs
            .Where(s => !existing.Contains(s.SerialRuleCode))
            .Select(s => new SysSerialRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = s.SerialRuleCode,
                Name = s.SerialRuleName,
                Pattern = s.SerialPattern,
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

    private static async Task EnsureTransitionsAsync(
        ISqlSugarClient db,
        long tenantId,
        IReadOnlyList<TransitionRuleConfig> rules,
        DateTime now,
        CancellationToken ct)
    {
        var codes = rules.Select(r => r.Code).ToList();
        var existing = (await db.Queryable<LcTransition>()
                .Where(t => t.TenantId == tenantId && !t.IsDeleted && codes.Contains(t.Code))
                .Select(t => t.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = new List<LcTransition>();
        var sort = 1;
        foreach (var rule in rules)
        {
            if (existing.Contains(rule.Code))
            {
                sort++;
                continue;
            }

            toInsert.Add(new LcTransition
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = rule.Code,
                Name = rule.Name,
                SourcePage = rule.Sources[0].Page,
                TargetPage = rule.Target.Page,
                ConfigJson = JsonSerializer.Serialize(rule, AdminJsonOptions.Default),
                Enabled = true,
                Sort = sort++,
                Description = $"{rule.Sources[0].Page} -> {rule.Target.Page}",
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }
    }

    #endregion

    #region 7 个单据 PageConfig 构造器（严格对齐 DocumentSystemPageSource）

    private static PageConfig BuildOrderPageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: false);
        headerFields.AddRange(
        [
            DateTimeField("order_date", "订单日期"),
            DateTimeField("delivery_date", "预计交期"),
            DecimalField("total_amount", "订单总额", 18, 4, readOnly: true),
            DecimalField("tax_rate", "税率(%)", 8, 4),
            StringField("currency", "币种", 16),
            StringField("contact_name", "联系人", 64),
            StringField("contact_phone", "联系电话", 32),
            BoolField("auto_closed", "自动关闭", readOnly: true)
        ]);

        var lineFields = CreateCommonLineFields(
            qtyLabel: "订单数量",
            executedLabel: "已入库数量",
            slotExtras:
            [
                DecimalField("received_qty", "已收货数量", 18, 6, readOnly: true),
                DecimalField("returned_qty", "已退货数量", 18, 6, readOnly: true, slot: "returned")
            ],
            extraLineFields:
            [
                DecimalField("unit_price", "单价", 18, 6),
                DecimalField("tax_rate", "税率(%)", 8, 4),
                DecimalField("tax_amount", "税额", 18, 4),
                DecimalField("amount", "金额", 18, 4, readOnly: true, summary: "sum"),
                DateTimeField("delivery_date", "行交期")
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "source", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildDeliveryPageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: false);
        headerFields.AddRange(
        [
            DateTimeField("delivery_date", "送货日期"),
            StringField("carrier", "承运商", 64),
            StringField("tracking_no", "物流单号", 64, quickFilter: true)
        ]);

        var lineFields = CreateCommonLineFields(
            qtyLabel: "送货数量",
            executedLabel: "已入库数量",
            slotExtras:
            [
                DecimalField("received_qty", "已暂收数量", 18, 6, readOnly: true)
            ],
            extraLineFields:
            [
                DateTimeField("produce_date", "生产日期"),
                DateTimeField("expire_date", "有效期至")
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "business", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildReceivePageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: true);
        headerFields.Add(DateTimeField("receive_date", "暂收日期"));

        var lineFields = CreateCommonLineFields(
            qtyLabel: "暂收数量",
            executedLabel: "已入库数量",
            slotExtras:
            [
                DecimalField("received_qty", "已暂收数量", 18, 6, readOnly: true),
                DecimalField("qualified_qty", "合格数量", 18, 6, readOnly: true, slot: "ok"),
                DecimalField("unqualified_qty", "不合格数量", 18, 6, readOnly: true, slot: "ng")
            ],
            extraLineFields:
            [
                BoolField("has_iqc", "已生检验单", readOnly: true),
                StringField("iqc_id", "检验单ID", 32, readOnly: true),
                StringField("iqc_line_id", "检验单行ID", 32, readOnly: true),
                StringField("iqc_conclusion", "检验结论", 32, readOnly: true)
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "business", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildIqcPageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var conclusionOptions = CreateIqcConclusionOptions();
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: false);
        headerFields.AddRange(
        [
            DateTimeField("inspect_date", "检验日期"),
            LookupEntityField("inspector_id", "检验员", 32, "user", "id", "name"),
            StringField("receive_id", "暂收单ID", 32, readOnly: true),
            IntField("recheck_count", "复检次数"),
            SelectField("conclusion", "检验结论", 32, conclusionOptions, quickFilter: true),
            LookupPageField("defect_category_id", "不良分类", 32, "qm_defect_category"),
            LookupPageField("defect_id", "不良项", 32, "qm_defect"),
            TextAreaStringField("defect_desc", "不良说明", 500),
            StringField("inspect_plan_id", "检验方案ID", 32, readOnly: true),
            StringField("inspect_plan_code", "检验方案编码", 64, readOnly: true, quickFilter: true),
            StringField("inspect_plan_version", "检验方案版本", 32, readOnly: true),
            StringField("sampling_mode", "抽样方式", 16, readOnly: true),
            NullableDecimalField("sample_qty", "应抽样数量", 18, 6, readOnly: true),
            StringField("aql_code_letter", "样本量字码", 8, readOnly: true),
            NullableIntField("aql_ac", "接收数Ac", readOnly: true),
            NullableIntField("aql_re", "拒收数Re", readOnly: true),
            StringField("aql_severity", "检验严格度", 16, readOnly: true),
            StringField("nc_id", "质量异常单ID", 32, readOnly: true)
        ]);

        var lineFields = CreateCommonLineFields(
            qtyLabel: "报检数量",
            executedLabel: "已检验入库数量",
            slotExtras:
            [
                DecimalField("qualified_qty", "合格数量", 18, 6, readOnly: false, slot: "ok"),
                DecimalField("unqualified_qty", "不合格数量", 18, 6, readOnly: false, slot: "ng")
            ],
            extraLineFields:
            [
                StringField("receive_id", "暂收单ID", 32, readOnly: true),
                StringField("receive_line_id", "暂收行ID", 32, readOnly: true),
                DecimalField("inspect_qty", "抽检数量", 18, 6),
                IntField("recheck_count", "复检次数"),
                SelectField("conclusion", "检验结论", 32, conclusionOptions, readOnly: true),
                LookupPageField("defect_category_id", "不良分类", 32, "qm_defect_category"),
                LookupPageField("defect_id", "不良项", 32, "qm_defect"),
                StringField("defect_desc", "不良说明", 500)
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "quality", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildReceiptPageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: true);
        headerFields.AddRange(
        [
            DateTimeField("receipt_date", "入库日期"),
            StringField("receipt_path", "收货路径", 16, readOnly: true)
        ]);

        var lineFields = CreateCommonLineFields(
            qtyLabel: "入库数量",
            executedLabel: "已入库数量",
            slotExtras:
            [
                DecimalField("returned_qty", "已退货数量", 18, 6, readOnly: true, slot: "returned")
            ],
            extraLineFields:
            [
                DecimalField("unit_price", "单价", 18, 6),
                DecimalField("amount", "金额", 18, 4),
                StringField("receive_line_id", "暂收行ID", 32, readOnly: true),
                StringField("iqc_line_id", "检验行ID", 32, readOnly: true)
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "business", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildTempReceiptPageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: true);
        headerFields.Add(DateTimeField("receipt_date", "入库日期"));

        var lineFields = CreateCommonLineFields(
            qtyLabel: "入库数量",
            executedLabel: "已入库数量",
            slotExtras:
            [
                DecimalField("returned_qty", "已退货数量", 18, 6, readOnly: true, slot: "returned")
            ],
            extraLineFields:
            [
                StringField("receive_line_id", "暂收行ID", 32, readOnly: true)
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "business", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildReturnPageConfig(PageSeedSpec spec, long parentMenuId)
    {
        var headerFields = CreateCommonHeaderFields(spec, includeAutoAudit: true);
        headerFields.AddRange(
        [
            DateTimeField("return_date", "退货日期"),
            TextAreaStringField("return_reason", "退货原因", 500),
            BoolField("is_over_return", "是否超退"),
            BoolField("over_return_approved", "超退审批")
        ]);

        var lineFields = CreateCommonLineFields(
            qtyLabel: "退货数量",
            executedLabel: "已退货数量",
            slotExtras: [],
            extraLineFields:
            [
                StringField("return_reason", "退货原因", 500),
                BoolField("is_over_return", "是否超退"),
                BoolField("over_return_approved", "超退审批"),
                DecimalField("unit_price", "单价", 18, 6),
                DecimalField("amount", "金额", 18, 4)
            ]);

        return BuildDocumentPageConfig(spec, parentMenuId, category: "business", headerFields, lineFields, includeExecuteActions: false);
    }

    private static PageConfig BuildDocumentPageConfig(
        PageSeedSpec spec,
        long parentMenuId,
        string category,
        List<FieldConfig> headerFields,
        List<FieldConfig> lineFields,
        bool includeExecuteActions,
        List<PageRuleConfig>? rules = null)
    {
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

        if (includeExecuteActions)
        {
            actions.Add(new PageActionConfig
            {
                Code = "execute",
                Label = "执行出库",
                Sort = 16,
                Scope = "batch",
                Handler = "execute",
                Permission = "other",
                Enabled = true,
                BlockedWhenHeld = true,
                EnabledWhen = JsonDocument.Parse("""{"and":[{"==":[{"var":"doc_status"},2]},{"!=":[{"var":"progress"},2]}]}""").RootElement,
                DisabledReason = "仅已审核且未全部执行的单据可执行"
            });
            actions.Add(new PageActionConfig
            {
                Code = "unexecute",
                Label = "反执行",
                Sort = 17,
                Scope = "batch",
                Handler = "unexecute",
                Permission = "other",
                Enabled = true,
                BlockedWhenHeld = true,
                EnabledWhen = JsonDocument.Parse("""{">":[{"var":"progress"},0]}""").RootElement,
                DisabledReason = "仅存在已执行数量的单据可反执行"
            });
        }

        return new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = spec.PageCode,
                Name = spec.Title,
                Category = category,
                Storage = "system",
                SystemSource = spec.PageCode,
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer",
                Drawer = new DrawerConfig { Placement = "right", Size = 75 },
                Description = $"{spec.Title}（系统绑定低代码页面）"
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
                    Title = "单据明细",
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
            Rules = rules,
            Menu = new PageMenuConfig
            {
                ParentId = parentMenuId.ToString(CultureInfo.InvariantCulture),
                Icon = spec.Icon,
                Sort = spec.Sort,
                Client = "All"
            }
        };
    }

    private static List<FieldConfig> CreateCommonHeaderFields(PageSeedSpec spec, bool includeAutoAudit)
    {
        var fields = new List<FieldConfig>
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
                    Value = JsonSerializer.SerializeToElement(spec.SerialPattern, AdminJsonOptions.Default)
                },
                Form = new FieldFormConfig { Readonly = true },
                List = new FieldListConfig { Show = true, Width = 170, Sortable = true, QuickFilter = true, Condition = true }
            },
            new()
            {
                Code = "partner_id",
                Label = "供应商",
                DataType = "string",
                Length = 32,
                Control = "lookup",
                Source = new DataSourceRef
                {
                    Type = "page",
                    PageCode = "md_partner",
                    ValueField = "id",
                    LabelField = "name",
                    Params = JsonSerializer.SerializeToElement(new { partner_type = "supplier" }, AdminJsonOptions.Default)
                },
                List = new FieldListConfig { Show = true, Width = 160, QuickFilter = true, Condition = true }
            },
            LookupPageField("warehouse_id", "仓库", 32, "md_warehouse", showInList: true),
            StringField("source_doc_no", "来源单号", 64, readOnly: true, quickFilter: true)
        };

        if (includeAutoAudit)
        {
            fields.Add(BoolField("auto_audit", "保存即审核"));
        }

        fields.Add(new FieldConfig
        {
            Code = "remark",
            Label = "备注",
            DataType = "text",
            Length = 500,
            Control = "textarea",
            Form = new FieldFormConfig { Span = 2 },
            List = new FieldListConfig { Show = false, Width = 200 }
        });

        return fields;
    }

    private static List<FieldConfig> CreateCommonLineFields(
        string qtyLabel,
        string executedLabel,
        IReadOnlyList<FieldConfig> slotExtras,
        IReadOnlyList<FieldConfig> extraLineFields)
    {
        var fields = new List<FieldConfig>
        {
            LookupPageField("material_id", "物料", 32, "md_material", required: true),
            LookupPageField("uom_id", "单位", 32, "md_uom"),
            DecimalField("qty", qtyLabel, 18, 6, required: true, slot: "plan", summary: "sum"),
            DecimalField("executed_qty", executedLabel, 18, 6, readOnly: true, slot: "done", summary: "sum"),
            LookupPageField("warehouse_id", "仓库", 32, "md_warehouse"),
            LookupPageField("location_id", "库位", 32, "md_location"),
            LookupPageField("to_warehouse_id", "目标仓库", 32, "md_warehouse"),
            LookupPageField("to_location_id", "目标库位", 32, "md_location"),
            StringField("lot_no", "批次号", 64),
            StringField("remark", "备注", 500)
        };

        fields.AddRange(slotExtras);
        fields.AddRange(extraLineFields);
        return fields;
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

    private static List<DataSourceOptionItem> CreateIqcConclusionOptions()
        =>
        [
            new() { Value = JsonSerializer.SerializeToElement(PurchaseIqcConclusions.Pending, AdminJsonOptions.Default), Label = "待检" },
            new() { Value = JsonSerializer.SerializeToElement(PurchaseIqcConclusions.Qualified, AdminJsonOptions.Default), Label = "合格" },
            new() { Value = JsonSerializer.SerializeToElement(PurchaseIqcConclusions.PartialQualified, AdminJsonOptions.Default), Label = "部分合格" },
            new() { Value = JsonSerializer.SerializeToElement(PurchaseIqcConclusions.Unqualified, AdminJsonOptions.Default), Label = "不合格" }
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

    private static FieldConfig TextAreaStringField(string code, string label, int length)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "string",
            Length = length,
            Control = "textarea",
            Form = new FieldFormConfig { Span = 2 },
            List = new FieldListConfig { Show = false, Width = 200 }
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

    private static FieldConfig NullableDecimalField(
        string code,
        string label,
        int precision,
        int scale,
        bool readOnly = false)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "decimal",
            Precision = precision,
            Scale = scale,
            Control = "decimal",
            Form = readOnly ? new FieldFormConfig { Readonly = true } : null,
            List = new FieldListConfig { Show = true, Width = 120 }
        };

    private static FieldConfig IntField(string code, string label)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "int",
            Control = "int",
            Default = new FieldDefaultConfig { Type = "const", Value = JsonSerializer.SerializeToElement(0, AdminJsonOptions.Default) },
            List = new FieldListConfig { Show = true, Width = 100 }
        };

    private static FieldConfig NullableIntField(string code, string label, bool readOnly = false)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "int",
            Control = "int",
            Form = readOnly ? new FieldFormConfig { Readonly = true } : null,
            List = new FieldListConfig { Show = true, Width = 100 }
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

    private static FieldConfig SelectField(string code, string label, int length, List<DataSourceOptionItem> options, bool readOnly = false, bool quickFilter = false)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "string",
            Length = length,
            Control = "select",
            Source = new DataSourceRef { Type = "options", Options = options },
            Form = readOnly ? new FieldFormConfig { Readonly = true } : null,
            List = new FieldListConfig { Show = true, Width = 130, QuickFilter = quickFilter }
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

    private static FieldConfig LookupEntityField(string code, string label, int length, string entity, string valueField, string labelField)
        => new()
        {
            Code = code,
            Label = label,
            DataType = "string",
            Length = length,
            Control = "lookup",
            Source = new DataSourceRef
            {
                Type = "entity",
                Entity = entity,
                ValueField = valueField,
                LabelField = labelField
            },
            List = new FieldListConfig { Show = true, Width = 130 }
        };

    #endregion
}
