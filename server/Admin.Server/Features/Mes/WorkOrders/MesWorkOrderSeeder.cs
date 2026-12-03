using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.SerialRules.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Features.Warehouse.Sales.Entities;
using SqlSugar;

namespace Admin.Server.Features.Mes.WorkOrders;

/// <summary>
/// 生产工单（B3-04/B3-05）菜单、权限码、流水号规则与单据流转规则幂等种子器。
/// </summary>
public static class MesWorkOrderSeeder
{
    public const string WorkOrdersMenuPath = "/mes/work-orders";
    public const string WorkOrdersMenuComponent = "mes/work-orders";

    public const string RuleSalOrderToWorkOrder = "sal_order_to_mes_wo";
    public const string RuleWorkOrderToProdIssue = "mes_wo_to_prod_issue";

    public static async Task SeedAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var now = DateTime.UtcNow;
            var mesDir = await EnsureMesDirectoryMenuAsync(db, now, ct);

            var (woMenu, woButtons) = await EnsureMenuAndButtonsAsync(
                db,
                parentId: mesDir.Id,
                title: "生产工单",
                path: WorkOrdersMenuPath,
                component: WorkOrdersMenuComponent,
                icon: "OrderedListOutlined",
                permissionCode: MesWorkOrderPermissions.Select,
                sort: 15,
                buttons:
                [
                    ("新增工单", MesWorkOrderPermissions.Create, 1),
                    ("编辑工单", MesWorkOrderPermissions.Update, 2),
                    ("删除工单", MesWorkOrderPermissions.Delete, 3),
                    ("下达工单", MesWorkOrderPermissions.Release, 4),
                    ("关闭工单", MesWorkOrderPermissions.Close, 5)
                ],
                now: now,
                ct: ct);

            var seededMenuIds = new List<long> { mesDir.Id, woMenu.Id };
            seededMenuIds.AddRange(woButtons.Select(b => b.Id));

            var tenantIds = await db.Queryable<SysTenant>()
                .Where(t => !t.IsDeleted)
                .Select(t => t.Id)
                .ToListAsync(ct);

            var transitions = BuildWorkOrderTransitions();
            var hasTransitionTable = db.DbMaintenance.IsAnyTable("lc_transition", false);
            var hasSerialRuleTable = db.DbMaintenance.IsAnyTable("sys_serial_rule", false);

            foreach (var tenantId in tenantIds.Where(id => id > 0).Distinct())
            {
                await GrantMenusAsync(db, tenantId, seededMenuIds, now, ct);

                if (hasSerialRuleTable)
                {
                    await EnsureSerialRuleAsync(db, tenantId, now, ct);
                }

                if (hasTransitionTable)
                {
                    await EnsureTransitionsAsync(db, tenantId, transitions, now, ct);
                }
            }
        }
    }

    public static IReadOnlyList<TransitionRuleConfig> BuildWorkOrderTransitions()
        =>
        [
            new TransitionRuleConfig
            {
                Code = RuleSalOrderToWorkOrder,
                Name = "销售订单下推生产工单",
                Enabled = true,
                Sources = [new TransitionEndpointRef { Page = SalesDocTypes.Order, Detail = "lines" }],
                Target = new TransitionTargetRef { Page = "mes_work_order", Detail = "header", Slot = "plan" },
                Remaining = new TransitionRemainingFormula { Plus = ["plan"], Minus = ["done"] },
                Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
                RequireSourceStatus = "audited",
                SourceRequired = false,
                TargetStatus = "draft",
                FieldMap = new TransitionFieldMap
                {
                    Head = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                    {
                        ["source_no"] = JsonSerializer.SerializeToElement("doc_no", AdminJsonOptions.Default),
                        ["source_page"] = JsonSerializer.SerializeToElement(SalesDocTypes.Order, AdminJsonOptions.Default)
                    },
                    Line = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                    {
                        ["material_id"] = JsonSerializer.SerializeToElement("material_id", AdminJsonOptions.Default),
                        ["uom_id"] = JsonSerializer.SerializeToElement("uom_id", AdminJsonOptions.Default),
                        ["plan_qty"] = JsonSerializer.SerializeToElement("qty", AdminJsonOptions.Default),
                        ["source_line_id"] = JsonSerializer.SerializeToElement("id", AdminJsonOptions.Default)
                    }
                },
                Writebacks = []
            },
            new TransitionRuleConfig
            {
                Code = RuleWorkOrderToProdIssue,
                Name = "生产工单下推生产领料单",
                Enabled = true,
                Sources = [new TransitionEndpointRef { Page = "mes_work_order", Detail = "materials" }],
                Target = new TransitionTargetRef { Page = "mes_prod_issue", Detail = "lines", Slot = "plan" },
                Remaining = new TransitionRemainingFormula { Plus = ["required_qty", "returned_qty"], Minus = ["issued_qty"] },
                Trigger = new TransitionTriggerSpec { Mode = "manualPull" },
                RequireSourceStatus = "audited",
                SourceRequired = true,
                TargetStatus = "draft",
                FieldMap = new TransitionFieldMap
                {
                    Head = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                    {
                        ["work_order_id"] = JsonSerializer.SerializeToElement("id", AdminJsonOptions.Default),
                        ["source_no"] = JsonSerializer.SerializeToElement("wo_no", AdminJsonOptions.Default),
                        ["warehouse_id"] = JsonSerializer.SerializeToElement("line_side_warehouse_id", AdminJsonOptions.Default)
                    },
                    Line = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                    {
                        ["material_id"] = JsonSerializer.SerializeToElement("material_id", AdminJsonOptions.Default),
                        ["uom_id"] = JsonSerializer.SerializeToElement("uom_id", AdminJsonOptions.Default),
                        ["qty"] = JsonSerializer.SerializeToElement("required_qty", AdminJsonOptions.Default),
                        ["source_line_id"] = JsonSerializer.SerializeToElement("id", AdminJsonOptions.Default)
                    }
                },
                Writebacks = []
            }
        ];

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

    private static async Task EnsureSerialRuleAsync(
        ISqlSugarClient db,
        long tenantId,
        DateTime now,
        CancellationToken ct)
    {
        var exists = await db.Queryable<SysSerialRule>()
            .AnyAsync(r => r.TenantId == tenantId && !r.IsDeleted && r.Code == MesWorkOrderNumberRules.WorkOrder, ct);

        if (exists)
            return;

        await db.Insertable(new SysSerialRule
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Code = MesWorkOrderNumberRules.WorkOrder,
            Name = "生产工单编号",
            Pattern = MesWorkOrderNumberRules.DefaultPattern,
            ResetBy = SerialResetBy.Day,
            CreatedAt = now,
            UpdatedAt = now
        }).ExecuteCommandAsync(ct);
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
        var sort = 100;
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
}
