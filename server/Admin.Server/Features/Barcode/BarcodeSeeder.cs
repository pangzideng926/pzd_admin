using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.Barcode;

/// <summary>
/// 条码与容器中心幂等种子器：
/// 1. 创建“条码中心”目录菜单、3 个页面菜单与操作按钮权限并授权租户与管理员角色；
/// 2. 为各租户创建 5 条默认编号规则；
/// 3. 为各租户创建 3 套可直接预览打印的标签模板（单品码/批号码/容器码）。
/// </summary>
public static class BarcodeSeeder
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
                }

                await EnsureSerialRulesAsync(db, tenantId, now, ct);
                await EnsurePrintTemplatesAsync(db, tenantId, now, ct);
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
            title: "条码中心",
            path: "/barcode",
            component: null,
            icon: "BarcodeOutlined",
            permissionCode: null,
            sort: 35,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(dir.Id);

        var generateMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "条码生成",
            path: "/barcode/generate",
            component: "barcode/generate",
            icon: "PlusSquareOutlined",
            permissionCode: "barcode:generate:create",
            sort: 1,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(generateMenu.Id);

        var recordsMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "条码记录",
            path: "/barcode/records",
            component: "barcode/records",
            icon: "UnorderedListOutlined",
            permissionCode: "barcode:barcode:select",
            sort: 2,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(recordsMenu.Id);

        var recordButtons = new (string Title, string PermissionCode, int Sort)[]
        {
            ("补打条码", "barcode:barcode:other", 1),
            ("更多功能", "lc:barcode:other", 2),
            ("作废条码", "lc:barcode:action:void", 3),
            ("拆分条码", "lc:barcode:action:split", 4),
            ("合并条码", "lc:barcode:action:merge", 5),
            ("换码", "lc:barcode:action:replace", 6),
            ("在库补码", "barcode:barcode:create", 7)
        };

        foreach (var (title, permCode, sort) in recordButtons)
        {
            var btn = await EnsureButtonAsync(db, recordsMenu.Id, title, permCode, sort, now, ct);
            grantedMenuIds.Add(btn.Id);
        }

        var containersMenu = await EnsureMenuByPathAsync(
            db,
            parentId: dir.Id,
            type: MenuType.Menu,
            title: "容器管理",
            path: "/barcode/containers",
            component: "barcode/containers",
            icon: "InboxOutlined",
            permissionCode: "barcode:container:select",
            sort: 3,
            visible: true,
            client: MenuClient.All,
            now: now,
            ct: ct);
        grantedMenuIds.Add(containersMenu.Id);

        var containerBtn = await EnsureButtonAsync(
            db,
            containersMenu.Id,
            title: "容器操作",
            permissionCode: "barcode:container:update",
            sort: 1,
            now: now,
            ct: ct);
        grantedMenuIds.Add(containerBtn.Id);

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

    private static async Task EnsureSerialRulesAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("sys_serial_rule", false))
        {
            return;
        }

        var definitions = new (string Code, string Name, string Pattern, string ResetBy)[]
        {
            (BarcodeSerialRuleCodes.UnitBarcode, "单品条码规则", BarcodeSerialRuleCodes.DefaultUnitPattern, SerialResetBy.Day),
            (BarcodeSerialRuleCodes.LotBarcode, "批号条码规则", BarcodeSerialRuleCodes.DefaultLotPattern, SerialResetBy.Day),
            (BarcodeSerialRuleCodes.ContainerBarcode, "容器条码规则", BarcodeSerialRuleCodes.DefaultContainerPattern, SerialResetBy.Day),
            (BarcodeSerialRuleCodes.LotNo, "批号规则", BarcodeSerialRuleCodes.DefaultLotNoPattern, SerialResetBy.Day),
            (BarcodeSerialRuleCodes.GenerateBatchNo, "条码生成批次号规则", BarcodeSerialRuleCodes.DefaultBatchNoPattern, SerialResetBy.Day)
        };

        var codes = definitions.Select(d => d.Code).ToList();
        var existingCodes = (await db.Queryable<SysSerialRule>()
                .Where(r => r.TenantId == tenantId && codes.Contains(r.Code) && !r.IsDeleted)
                .Select(r => r.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = definitions
            .Where(d => !existingCodes.Contains(d.Code))
            .Select(d => new SysSerialRule
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = d.Code,
                Name = d.Name,
                Pattern = d.Pattern,
                ResetBy = d.ResetBy,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }
    }

    private static async Task EnsurePrintTemplatesAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("print_template", false))
        {
            return;
        }

        var specs = BuildLabelTemplateSpecs();
        var codes = specs.Select(s => s.Code).ToList();

        var existingCodes = (await db.Queryable<PrintTemplate>()
                .Where(t => t.TenantId == tenantId && codes.Contains(t.Code) && !t.IsDeleted)
                .Select(t => t.Code)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var toInsert = specs
            .Where(s => !existingCodes.Contains(s.Code))
            .Select(s => new PrintTemplate
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                Code = s.Code,
                Name = s.Name,
                TemplateType = s.TemplateType,
                PaperType = "Custom",
                Width = s.Width,
                Height = s.Height,
                Orientation = "landscape",
                TemplateJson = s.TemplateJson,
                SampleDataJson = s.SampleDataJson,
                FieldsJson = s.FieldsJson,
                RequiredFieldsJson = """["code"]""",
                LowCodeFormId = null,
                Status = PrintTemplateStatus.Enabled,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }
    }

    private sealed record LabelTemplateSeedSpec(
        string Code,
        string Name,
        string TemplateType,
        decimal Width,
        decimal Height,
        string TemplateJson,
        string FieldsJson,
        string SampleDataJson);

    private static IReadOnlyList<LabelTemplateSeedSpec> BuildLabelTemplateSpecs()
    {
        var unitTemplateJson = BuildHiprintLabelJson(
            width: 80,
            height: 50,
            elements:
            [
                QrElement(left: 10, top: 10, size: 54, field: "code", title: "条码二维码"),
                TextElement(left: 72, top: 10, width: 145, height: 18, field: "materialName", title: "物料名称", fontSize: 11, fontWeight: "700"),
                TextElement(left: 72, top: 30, width: 145, height: 16, field: "materialCode", title: "品号"),
                TextElement(left: 72, top: 48, width: 145, height: 16, field: "materialSpec", title: "规格"),
                TextElement(left: 10, top: 68, width: 205, height: 15, field: "lotNo", title: "批号"),
                TextElement(left: 10, top: 84, width: 205, height: 14, field: "produceDate", title: "生产日期"),
                BarcodeElement(left: 10, top: 98, width: 205, height: 36, field: "code", title: "条码号")
            ]);

        var unitFieldsJson = JsonSerializer.Serialize(new
        {
            mainFields = new object[]
            {
                new { field = "code", text = "条码号", dataType = "string", required = true },
                new { field = "materialCode", text = "品号", dataType = "string" },
                new { field = "materialName", text = "品名", dataType = "string" },
                new { field = "materialSpec", text = "规格", dataType = "string" },
                new { field = "lotNo", text = "批号", dataType = "string" },
                new { field = "qty", text = "数量", dataType = "decimal" },
                new { field = "uomName", text = "单位", dataType = "string" },
                new { field = "produceDate", text = "生产日期", dataType = "date" },
                new { field = "expireDate", text = "有效期", dataType = "date" }
            },
            detailTables = Array.Empty<object>()
        }, AdminJsonOptions.Default);

        var unitSampleJson = JsonSerializer.Serialize(new
        {
            code = "U-20261130-000001",
            materialCode = "MAT-UNIT-01",
            materialName = "伺服电机",
            materialSpec = "750W / 220V",
            lotNo = "LOT-20261130-0001",
            qty = 1,
            uomName = "台",
            produceDate = "2026-11-30",
            expireDate = "2028-11-30"
        }, AdminJsonOptions.Default);

        var lotTemplateJson = BuildHiprintLabelJson(
            width: 80,
            height: 50,
            elements:
            [
                QrElement(left: 10, top: 10, size: 54, field: "code", title: "条码二维码"),
                TextElement(left: 72, top: 10, width: 145, height: 18, field: "materialName", title: "物料名称", fontSize: 11, fontWeight: "700"),
                TextElement(left: 72, top: 30, width: 145, height: 16, field: "materialCode", title: "品号"),
                TextElement(left: 72, top: 48, width: 145, height: 16, field: "lotNo", title: "批号"),
                TextElement(left: 10, top: 68, width: 110, height: 15, field: "qty", title: "数量"),
                TextElement(left: 122, top: 68, width: 95, height: 15, field: "uomName", title: "单位"),
                TextElement(left: 10, top: 84, width: 105, height: 14, field: "produceDate", title: "生产日期"),
                TextElement(left: 118, top: 84, width: 100, height: 14, field: "expireDate", title: "有效期"),
                BarcodeElement(left: 10, top: 98, width: 205, height: 36, field: "code", title: "条码号")
            ]);

        var lotFieldsJson = JsonSerializer.Serialize(new
        {
            mainFields = new object[]
            {
                new { field = "code", text = "条码号", dataType = "string", required = true },
                new { field = "materialCode", text = "品号", dataType = "string" },
                new { field = "materialName", text = "品名", dataType = "string" },
                new { field = "materialSpec", text = "规格", dataType = "string" },
                new { field = "lotNo", text = "批号", dataType = "string" },
                new { field = "qty", text = "数量", dataType = "decimal" },
                new { field = "uomName", text = "单位", dataType = "string" },
                new { field = "produceDate", text = "生产日期", dataType = "date" },
                new { field = "expireDate", text = "有效期", dataType = "date" },
                new { field = "generateBatchNo", text = "生成批次", dataType = "string" }
            },
            detailTables = Array.Empty<object>()
        }, AdminJsonOptions.Default);

        var lotSampleJson = JsonSerializer.Serialize(new
        {
            code = "L-20261130-000001",
            materialCode = "MAT-LOT-01",
            materialName = "树脂粒子",
            materialSpec = "25KG/袋",
            lotNo = "LOT-20261130-0001",
            qty = 25,
            uomName = "千克",
            produceDate = "2026-11-30",
            expireDate = "2027-05-30",
            generateBatchNo = "BG-20261130-0001"
        }, AdminJsonOptions.Default);

        var containerTemplateJson = BuildHiprintLabelJson(
            width: 100,
            height: 60,
            elements:
            [
                QrElement(left: 12, top: 12, size: 64, field: "code", title: "容器二维码"),
                TextElement(left: 86, top: 12, width: 180, height: 20, field: "containerTypeName", title: "容器类型", fontSize: 12, fontWeight: "700"),
                TextElement(left: 86, top: 36, width: 180, height: 16, field: "kind", title: "容器分类"),
                TextElement(left: 86, top: 54, width: 180, height: 16, field: "capacity", title: "容量"),
                TextElement(left: 12, top: 84, width: 130, height: 16, field: "warehouseName", title: "仓库"),
                TextElement(left: 146, top: 84, width: 125, height: 16, field: "locationName", title: "库位"),
                BarcodeElement(left: 12, top: 106, width: 256, height: 34, field: "code", title: "容器编码")
            ]);

        var containerFieldsJson = JsonSerializer.Serialize(new
        {
            mainFields = new object[]
            {
                new { field = "code", text = "容器编码", dataType = "string", required = true },
                new { field = "containerTypeCode", text = "容器类型编码", dataType = "string" },
                new { field = "containerTypeName", text = "容器类型", dataType = "string" },
                new { field = "kind", text = "容器分类", dataType = "string" },
                new { field = "capacity", text = "容量上限", dataType = "decimal" },
                new { field = "warehouseName", text = "所在仓库", dataType = "string" },
                new { field = "locationName", text = "所在库位", dataType = "string" }
            },
            detailTables = Array.Empty<object>()
        }, AdminJsonOptions.Default);

        var containerSampleJson = JsonSerializer.Serialize(new
        {
            code = "C-20261130-00001",
            containerTypeCode = "CT-PALLET",
            containerTypeName = "标准托盘",
            kind = "pallet",
            capacity = 20,
            warehouseName = "原材料仓",
            locationName = "A01-01"
        }, AdminJsonOptions.Default);

        var itemTemplateJson = BuildHiprintLabelJson(
            width: 80,
            height: 50,
            elements:
            [
                QrElement(left: 10, top: 10, size: 54, field: "materialCode", title: "品号二维码"),
                TextElement(left: 72, top: 10, width: 145, height: 18, field: "materialName", title: "物料名称", fontSize: 11, fontWeight: "700"),
                TextElement(left: 72, top: 30, width: 145, height: 16, field: "materialCode", title: "品号"),
                TextElement(left: 72, top: 48, width: 145, height: 16, field: "materialSpec", title: "规格"),
                TextElement(left: 10, top: 68, width: 110, height: 15, field: "uomName", title: "单位"),
                TextElement(left: 122, top: 68, width: 95, height: 15, field: "qty", title: "数量"),
                TextElement(left: 10, top: 84, width: 205, height: 14, field: "lotNo", title: "批号"),
                BarcodeElement(left: 10, top: 98, width: 205, height: 36, field: "materialCode", title: "品号条码")
            ]);

        var itemFieldsJson = JsonSerializer.Serialize(new
        {
            mainFields = new object[]
            {
                new { field = "materialCode", text = "品号", dataType = "string", required = true },
                new { field = "materialName", text = "品名", dataType = "string" },
                new { field = "materialSpec", text = "规格", dataType = "string" },
                new { field = "uomName", text = "单位", dataType = "string" },
                new { field = "qty", text = "数量", dataType = "decimal" },
                new { field = "lotNo", text = "批号", dataType = "string" }
            },
            detailTables = Array.Empty<object>()
        }, AdminJsonOptions.Default);

        var itemSampleJson = JsonSerializer.Serialize(new
        {
            materialCode = "MAT-ITEM-01",
            materialName = "标准紧固件 M8",
            materialSpec = "304不锈钢",
            uomName = "个",
            qty = 100,
            lotNo = "无码品号"
        }, AdminJsonOptions.Default);

        return
        [
            new("bc_unit_label", "单品码标准标签", PrintTemplateTypes.UnitLabel, 80m, 50m, unitTemplateJson, unitFieldsJson, unitSampleJson),
            new("bc_lot_label", "批号码标准标签", PrintTemplateTypes.LotLabel, 80m, 50m, lotTemplateJson, lotFieldsJson, lotSampleJson),
            new("bc_container_label", "容器码标准标签", PrintTemplateTypes.ContainerLabel, 100m, 60m, containerTemplateJson, containerFieldsJson, containerSampleJson),
            new("bc_item_label", "品号物料标准标签", PrintTemplateTypes.ItemLabel, 80m, 50m, itemTemplateJson, itemFieldsJson, itemSampleJson)
        ];
    }

    private static string BuildHiprintLabelJson(int width, int height, object[] elements)
    {
        var ptHeight = (int)Math.Round(height * 2.83464567);
        var doc = new
        {
            panels = new[]
            {
                new
                {
                    index = 0,
                    name = "主面板",
                    width,
                    height,
                    paperHeader = 0,
                    paperFooter = Math.Max(60, ptHeight - 4),
                    paperNumberDisabled = true,
                    printElements = elements
                }
            }
        };

        return JsonSerializer.Serialize(doc, AdminJsonOptions.Default);
    }

    private static object QrElement(int left, int top, int size, string field, string title) => new
    {
        options = new { left, top, width = size, height = size, field, title, textType = "qrcode" },
        printElementType = new { type = "text", title }
    };

    private static object BarcodeElement(int left, int top, int width, int height, string field, string title) => new
    {
        options = new { left, top, width, height, field, title, textType = "barcode" },
        printElementType = new { type = "text", title }
    };

    private static object TextElement(
        int left,
        int top,
        int width,
        int height,
        string field,
        string title,
        int fontSize = 9,
        string fontWeight = "400") => new
    {
        options = new { left, top, width, height, field, title, fontSize, fontWeight },
        printElementType = new { type = "text", title }
    };
}
