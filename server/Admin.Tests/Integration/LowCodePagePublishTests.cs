using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class LowCodePagePublishTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededLowCodeAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededLowCodeAppFactory()
        {
            Factory = _baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:SeedOnStartup"] = "true"
                    });
                });
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public void Dispose()
        {
            Factory.Dispose();
            _baseFactory.Dispose();
        }
    }

    private static async Task<string> LoginAndGetTokenAsync(
        HttpClient client,
        string tenantCode,
        string account,
        string password)
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = "web"
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    private static HttpRequestMessage Authorized(
        HttpMethod method,
        string url,
        string token,
        object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: JsonOptions);
        return req;
    }

    private static PageConfig BuildPurchaseOrderConfig(
        string code = "purchase_order",
        string name = "采购单",
        string audit = "confirmAudit",
        int orderNoLen = 64,
        bool orderNoRequired = true,
        bool includeRemark = true,
        bool includeExtraCol = false,
        bool includeDetail = true,
        bool enableExport = true,
        bool includeCloseAction = true,
        bool includeReopenAction = false)
    {
        var headerFields = new List<FieldConfig>
        {
            new()
            {
                Code = "order_no",
                Label = "采购单号",
                DataType = "string",
                Length = orderNoLen,
                Control = "input",
                Required = orderNoRequired,
                Unique = true,
                List = new FieldListConfig { Show = true, Width = 160, Sortable = true, QuickFilter = true }
            },
            new()
            {
                Code = "amount",
                Label = "金额",
                DataType = "decimal",
                Precision = 18,
                Scale = 2,
                Control = "money",
                List = new FieldListConfig { Show = true, Summary = "sum" }
            }
        };

        if (includeRemark)
        {
            headerFields.Add(new FieldConfig
            {
                Code = "remark",
                Label = "备注",
                DataType = "string",
                Length = 100,
                Control = "input"
            });
        }

        if (includeExtraCol)
        {
            headerFields.Add(new FieldConfig
            {
                Code = "supplier",
                Label = "供应商",
                DataType = "string",
                Length = 120,
                Control = "input"
            });
        }

        var customActions = new List<CustomActionConfig>();
        if (includeCloseAction)
        {
            customActions.Add(new CustomActionConfig
            {
                Code = "close_order",
                Label = "关闭订单",
                Position = JsonDocument.Parse("\"toolbar\"").RootElement,
                Handler = "CloseOrderHandler",
                Multiple = true,
                Standalone = true
            });
        }

        if (includeReopenAction)
        {
            customActions.Add(new CustomActionConfig
            {
                Code = "reopen_order",
                Label = "重新打开",
                Position = JsonDocument.Parse("\"row\"").RootElement,
                Handler = "ReopenOrderHandler",
                Multiple = false,
                Standalone = true
            });
        }

        return new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = code,
                Name = name,
                Layout = includeDetail ? "masterDetail" : "single",
                Audit = audit,
                OpenMode = "drawer",
                Drawer = new DrawerConfig { Placement = "right", Size = 65 }
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields = headerFields
            },
            Details = includeDetail
                ?
                [
                    new DetailTableConfig
                    {
                        Code = "items",
                        Title = "采购明细",
                        AllowAdd = true,
                        AllowDelete = true,
                        Fields =
                        [
                            new FieldConfig { Code = "sku_name", Label = "商品名称", DataType = "string", Length = 100, Control = "input", Required = true },
                            new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true }
                        ]
                    }
                ]
                : [],
            Actions = new PageActionsConfig
            {
                Builtin = new BuiltinActionsConfig
                {
                    Add = true,
                    Edit = true,
                    Delete = true,
                    Export = enableExport,
                    Print = true,
                    Confirm = audit == "confirmAudit",
                    Audit = audit == "confirmAudit"
                },
                Custom = customActions
            },
            Prints = [],
            Rules = [],
            Menu = new PageMenuConfig
            {
                ParentId = "0",
                Icon = "ShoppingCartOutlined",
                Sort = 10,
                Client = "All"
            }
        };
    }

    [Fact]
    public async Task Seeder_ShouldGrantPagePermissionsToTenantAndKeepDataSourceSuperAdminOnly()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");

        var adminMe = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var adminPerms = adminMe.GetProperty("data").GetProperty("permissions")
            .EnumerateArray().Select(x => x.GetString()!).ToList();

        adminPerms.Should().Contain(["lowcode:page:select", "lowcode:page:create", "lowcode:page:update", "lowcode:page:delete", "lowcode:page:other"]);
        adminPerms.Should().NotContain(p => p.StartsWith("lowcode:datasource:", StringComparison.Ordinal));

        var superMe = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", superToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var superPerms = superMe.GetProperty("data").GetProperty("permissions")
            .EnumerateArray().Select(x => x.GetString()!).ToList();

        superPerms.Should().Contain(["lowcode:datasource:select", "lowcode:datasource:create", "lowcode:datasource:update", "lowcode:datasource:delete"]);
    }

    [Fact]
    public async Task PageCrudPublishGate409_DynamicButtonsAndRollback_ShouldWorkEndToEnd()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 创建租户管理员角色以验证同步授权
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var adminUser = await db.Queryable<SysUser>().FirstAsync(u => u.TenantId == defaultTenant.Id && u.Account == "admin" && !u.IsDeleted);
                var adminRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "租户管理员",
                    Code = "admin",
                    Status = 1
                };
                await db.Insertable(adminRole).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = adminUser.Id,
                    RoleId = adminRole.Id
                }).ExecuteCommandAsync();
            }
        }

        // 1. 服务端校验拒绝保留字段（version / row_version / progress 等）
        var badConfig = BuildPurchaseOrderConfig(code: "bad_page");
        badConfig.Header.Fields.Add(new FieldConfig { Code = "version", Label = "版本号", DataType = "int", Control = "int" });

        var badRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = badConfig }));
        badRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 创建草稿 -> 修改草稿编码（未发布允许改编码）
        var draftConfig = BuildPurchaseOrderConfig(code: "po_draft", name: "采购单草稿");
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = draftConfig }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var createdData = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var pageId = createdData.GetProperty("id").GetString()!;
        createdData.GetProperty("status").GetInt32().Should().Be(0);
        createdData.GetProperty("publishedVersion").GetInt32().Should().Be(0);

        var renameDraftConfig = BuildPurchaseOrderConfig(code: "purchase_order", name: "采购单");
        var updateDraftRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = renameDraftConfig }));
        updateDraftRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateDraftRes.Content.ReadAsStringAsync());

        // 列表与全量查询
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages?page=1&pageSize=10&keyword=purchase", adminToken));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);

        var allRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages/all", adminToken));
        allRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. 首次发布预览 & 发布
        var preview1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish-preview", adminToken));
        preview1.StatusCode.Should().Be(HttpStatusCode.OK);
        (await preview1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("hasDestructiveChanges").GetBoolean().Should().BeFalse();

        var publish1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        publish1.StatusCode.Should().Be(HttpStatusCode.OK, await publish1.Content.ReadAsStringAsync());
        var pub1Data = (await publish1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        pub1Data.GetProperty("status").GetInt32().Should().Be(1);
        pub1Data.GetProperty("publishedVersion").GetInt32().Should().Be(1);
        var menuId = pub1Data.GetProperty("menuId").GetString()!;

        // 验证 /auth/me 权限码实时生效（含审核按钮及自定义按钮）
        var meAfter1 = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var perms1 = meAfter1.GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        perms1.Should().Contain(
        [
            "lc:purchase_order:select",
            "lc:purchase_order:create",
            "lc:purchase_order:update",
            "lc:purchase_order:delete",
            "lc:purchase_order:export",
            "lc:purchase_order:other",
            "lc:purchase_order:audit",
            "lc:purchase_order:unaudit",
            "lc:purchase_order:action:close_order"
        ]);

        // 验证物理表（lc_{code}, lc_{code}_{detail}, version, progress, audit/流转列, header_id）、版本快照与菜单
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.DbMaintenance.IsAnyTable("lc_purchase_order", false).Should().BeTrue();
            db.DbMaintenance.IsAnyTable("lc_purchase_order_items", false).Should().BeTrue();

            var headerCols = db.DbMaintenance.GetColumnInfosByTableName("lc_purchase_order", false).Select(c => c.DbColumnName).ToList();
            headerCols.Should().Contain(["version", "progress", "doc_status", "confirmed_by", "confirmed_at", "audited_by", "audited_at", "closed_by", "closed_at", "no_source"]);

            var detailCols = db.DbMaintenance.GetColumnInfosByTableName("lc_purchase_order_items", false).Select(c => c.DbColumnName).ToList();
            detailCols.Should().Contain(["header_id", "sort", "version", "progress"]);

            var menu = await db.Queryable<SysMenu>().FirstAsync(m => m.Id == long.Parse(menuId) && !m.IsDeleted);
            menu.Path.Should().Be("/lc/purchase_order");
            menu.Component.Should().Be("lowcode/runtime");
            menu.LowCodeFormId.Should().Be(long.Parse(pageId));

            // 写入一条测试数据用于验证 DDL 变更及回滚保护
            await db.Ado.ExecuteCommandAsync(
                "INSERT INTO lc_purchase_order (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, version, progress, doc_status, no_source, order_no, amount, remark) " +
                "VALUES (5001, 1, 1, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 0, 0, 'PO-2026-01', 199.5, 'keep-me')");
        }

        // 已发布页面不允许修改编码
        var renamePublishedConfig = BuildPurchaseOrderConfig(code: "po_renamed", name: "改编码");
        var renamePublishedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = renamePublishedConfig }));
        renamePublishedRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. 安全更新并二次发布：新增列 + 关闭 export + 删除 close_order + 新增 reopen_order
        var v2Config = BuildPurchaseOrderConfig(
            code: "purchase_order",
            name: "采购订单V2",
            includeExtraCol: true,
            enableExport: false,
            includeCloseAction: false,
            includeReopenAction: true);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = v2Config })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var publish2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        publish2.StatusCode.Should().Be(HttpStatusCode.OK);
        (await publish2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("publishedVersion").GetInt32().Should().Be(2);

        var meAfter2 = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var perms2 = meAfter2.GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        perms2.Should().Contain("lc:purchase_order:action:reopen_order");
        perms2.Should().NotContain("lc:purchase_order:export");
        perms2.Should().NotContain("lc:purchase_order:action:close_order");

        // Spec §7.6：已移除的独立权限码 lc:purchase_order:action:close_order 的 SysMenu 软删除，但保留角色授权追溯记录
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var deletedCloseMenu = await db.Queryable<SysMenu>()
                    .ClearFilter()
                    .FirstAsync(m => m.PermissionCode == "lc:purchase_order:action:close_order");
                deletedCloseMenu.Should().NotBeNull();
                deletedCloseMenu.IsDeleted.Should().BeTrue();

                var retainedRoleGrant = await db.Queryable<SysRoleMenu>()
                    .AnyAsync(rm => rm.MenuId == deletedCloseMenu.Id && !rm.IsDeleted);
                retainedRoleGrant.Should().BeTrue();
            }
        }

        // 5. 有损更新（缩短长度 + 删除 remark）-> 40901 拦截 -> 二次确认发布
        var v3Config = BuildPurchaseOrderConfig(
            code: "purchase_order",
            name: "采购订单V3",
            orderNoLen: 32,
            includeRemark: false,
            includeExtraCol: true,
            enableExport: false,
            includeCloseAction: false,
            includeReopenAction: true);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = v3Config })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var blockedRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        blockedRes.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var blockedJson = await blockedRes.Content.ReadFromJsonAsync<JsonElement>();
        blockedJson.GetProperty("code").GetInt32().Should().Be(40901);
        blockedJson.GetProperty("data").GetProperty("requiresConfirmation").GetBoolean().Should().BeTrue();

        var confirmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = true }));
        confirmRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await confirmRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("publishedVersion").GetInt32().Should().Be(3);

        // 查询历史版本接口
        var versionsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{pageId}/versions", adminToken));
        versionsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var versions = (await versionsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        versions.Should().HaveCount(3);
        versions[0].GetProperty("version").GetInt32().Should().Be(3);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var parsedPageId = long.Parse(pageId);
                var poTable = await db.Queryable<LcTable>()
                    .FirstAsync(t => t.PageId == parsedPageId && t.PhysicalName == "lc_purchase_order" && !t.IsDeleted);
                var remarkCol = await db.Queryable<LcColumn>()
                    .FirstAsync(c => c.TableId == poTable.Id && c.Code == "remark" && !c.IsDeleted);
                remarkCol.Status.Should().Be(LcMetaStatus.Disabled);
                db.DbMaintenance.IsAnyColumn("lc_purchase_order", "remark", false).Should().BeTrue();

                var row = await db.Ado.SqlQuerySingleAsync<dynamic>("SELECT order_no, remark FROM lc_purchase_order WHERE id = 5001");
                ((string)row.order_no).Should().Be("PO-2026-01");
                ((string)row.remark).Should().Be("keep-me");
            }
        }

        // 6. 验证事务回滚：插入一条重复 order_no 且取消再加回唯一索引失败时，版本不增加且草稿保留
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Ado.ExecuteCommandAsync(
                "INSERT INTO lc_purchase_order (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, version, progress, doc_status, no_source, order_no, amount) " +
                "VALUES (5002, 1, 1, 1, '2026-01-01', 1, '2026-01-01', 0, 1, 0, 0, 0, 'PO-2026-02', NULL)");
        }

        // 将原本可空的 supplier 变更为必填（历史行 5001/5002 的 supplier 为 NULL，无默认值时 NOT NULL 约束会失败回滚）
        var badPublishCfg = BuildPurchaseOrderConfig(
            code: "purchase_order",
            name: "采购订单V4失败草稿",
            orderNoLen: 32,
            includeRemark: false,
            includeExtraCol: true,
            enableExport: false,
            includeCloseAction: false,
            includeReopenAction: true);
        badPublishCfg.Header.Fields.First(f => f.Code == "supplier").Required = true;
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = badPublishCfg })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var failedPub = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = true }));
        failedPub.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 发布失败后，已发布版本仍停留在 v3，草稿仍保持 V4 内容
        var pageAfterFail = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{pageId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        pageAfterFail.GetProperty("publishedVersion").GetInt32().Should().Be(3);
        pageAfterFail.GetProperty("name").GetString().Should().Be("采购订单V4失败草稿");
    }

    [Fact]
    public async Task Pages_ShouldEnforcePermissionsTenantIsolationAndDeleteCleanup()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();

        var defaultToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        var cfg1 = BuildPurchaseOrderConfig(code: "leave_req", name: "默认租户请假单", audit: "none", includeDetail: false);
        var res1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", defaultToken, new { config = cfg1 }));
        res1.StatusCode.Should().Be(HttpStatusCode.OK);
        var id1 = (await res1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var cfg2 = BuildPurchaseOrderConfig(code: "leave_req", name: "演示租户请假单", audit: "none", includeDetail: false);
        var res2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", demoToken, new { config = cfg2 }));
        res2.StatusCode.Should().Be(HttpStatusCode.OK);

        // 跨租户不可访问
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{id1}", demoToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 无权限普通用户返回 403
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var org = await db.Queryable<Admin.Server.Features.System.Orgs.Entities.SysOrg>()
                    .FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);

                await db.Insertable(new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = org.Id,
                    Account = "plain_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "普通用户",
                    Status = 1
                }).ExecuteCommandAsync();
            }
        }

        var plainToken = await LoginAndGetTokenAsync(client, "default", "plain_user", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages", plainToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 发布并删除后应一并清理菜单，支持同编码重建发布
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{id1}/publish", defaultToken, new { confirmDestructive = false })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/pages/{id1}", defaultToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{id1}", defaultToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SystemBindingPage_CreatePublishExtensionColumnsAndImmutability_ShouldWorkEndToEnd()
    {
        using var baseApp = new SeededLowCodeAppFactory();
        using var sysFactory = baseApp.Factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ISystemPageSource, DemoOrderSystemPageSource>();
                services.AddSingleton<ISystemPageWriter, DemoOrderSystemPageWriter>();
                services.AddSingleton<ISystemPageSourceRegistry, SystemPageSourceRegistry>();
            });
        });

        using (var scope = sysFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(typeof(SysDemoOrder), typeof(SysDemoOrderLine));
        }

        var client = sysFactory.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 1. 尝试修改系统必填字段属性 -> 400 拒绝
        var invalidSysCfg = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "demo_order_ui",
                Name = "系统销售订单",
                Category = "business",
                Storage = "system",
                SystemSource = "demo_order",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 64, Control = "serial", Required = false }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "订单明细",
                    Fields =
                    [
                        new FieldConfig { Code = "item_name", Label = "品名", DataType = "string", Length = 120, Control = "input", Required = true }
                    ]
                }
            ]
        };
        var invalidRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = invalidSysCfg }));
        invalidRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 合法系统表绑定配置（含 ext_ 扩展列 + 规范 PageAction[]）
        var validSysCfg = new PageConfig
        {
            Basic = invalidSysCfg.Basic,
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "订单号", DataType = "string", Length = 64, Control = "serial", Required = true },
                    new FieldConfig { Code = "customer_name", Label = "客户名称", DataType = "string", Length = 120, Control = "input", Required = true },
                    new FieldConfig { Code = "project_code", Label = "项目编码", DataType = "string", Length = 64, Control = "input" }
                ]
            },
            Details =
            [
                new DetailTableConfig
                {
                    Code = "lines",
                    Title = "订单明细",
                    Fields =
                    [
                        new FieldConfig { Code = "item_name", Label = "品名", DataType = "string", Length = 120, Control = "input", Required = true },
                        new FieldConfig { Code = "qty", Label = "数量", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                        new FieldConfig { Code = "unit_price", Label = "单价", DataType = "decimal", Precision = 18, Scale = 4, Control = "decimal", Required = true },
                        new FieldConfig { Code = "line_note", Label = "行备注", DataType = "string", Length = 100, Control = "input" }
                    ]
                }
            ],
            Actions = new PageActionCollection
            {
                new PageActionConfig { Code = "new", Label = "新增", Sort = 1, Scope = "toolbar", Handler = "builtin.new", Permission = "create", Enabled = true },
                new PageActionConfig { Code = "view", Label = "查看", Sort = 2, Scope = "row", Handler = "builtin.view", Permission = "select", Enabled = true },
                new PageActionConfig { Code = "confirm", Label = "确认", Sort = 3, Scope = "batch", Handler = "builtin.flow.confirm", Permission = "audit", Enabled = true }
            }
        };

        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = validSysCfg }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var createdData = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var pageId = createdData.GetProperty("id").GetString()!;
        createdData.GetProperty("storage").GetString().Should().Be("system");
        createdData.GetProperty("systemSource").GetString().Should().Be("demo_order");

        // 3. 发布并在 sys_demo_order / sys_demo_order_line 上仅追加 ext_* 扩展列
        var publishRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        publishRes.StatusCode.Should().Be(HttpStatusCode.OK, await publishRes.Content.ReadAsStringAsync());

        using (var scope = sysFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.DbMaintenance.IsAnyColumn("sys_demo_order", "ext_project_code", false).Should().BeTrue();
            db.DbMaintenance.IsAnyColumn("sys_demo_order_line", "ext_line_note", false).Should().BeTrue();
        }

        // 4. 发布后不允许修改 storage 或 systemSource
        var changeStorageCfg = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "demo_order_ui",
                Name = "系统销售订单",
                Category = "business",
                Storage = "auto",
                Layout = "masterDetail",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = validSysCfg.Header,
            Details = validSysCfg.Details,
            Actions = validSysCfg.Actions
        };
        var changeStorageRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = changeStorageCfg }));
        changeStorageRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SystemPage_Update_ShouldRejectDeletingAnySystemField_IncludingOptional()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 获取种子内置的 oth_in 系统页面
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages?page=1&pageSize=20&keyword=oth_in", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var listData = (await listRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        var othInItem = listData.EnumerateArray().First(x => x.GetProperty("code").GetString() == "oth_in");
        var pageId = othInItem.GetProperty("id").GetString()!;
        var config = JsonSerializer.Deserialize<PageConfig>(othInItem.GetProperty("draftJson").GetString()!, JsonOptions)!;

        // 1. 删除非必填单头系统字段 warehouse_id -> 应返回 400 并附明确锁定提示
        var headerRemovedConfig = JsonSerializer.Deserialize<PageConfig>(othInItem.GetProperty("draftJson").GetString()!, JsonOptions)!;
        headerRemovedConfig.Header.Fields.RemoveAll(f => string.Equals(f.Code, "warehouse_id", StringComparison.OrdinalIgnoreCase));

        var removeHeaderRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = headerRemovedConfig }));
        removeHeaderRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var removeHeaderMsg = (await removeHeaderRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString();
        removeHeaderMsg.Should().Contain("系统内置页面不允许删除系统字段");
        removeHeaderMsg.Should().Contain("warehouse_id");

        // 2. 删除非必填明细系统字段 lot_no -> 应返回 400 并附明确锁定提示
        var detailRemovedConfig = JsonSerializer.Deserialize<PageConfig>(othInItem.GetProperty("draftJson").GetString()!, JsonOptions)!;
        detailRemovedConfig.Details[0].Fields.RemoveAll(f => string.Equals(f.Code, "lot_no", StringComparison.OrdinalIgnoreCase));

        var removeDetailRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = detailRemovedConfig }));
        removeDetailRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var removeDetailMsg = (await removeDetailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString();
        removeDetailMsg.Should().Contain("系统内置页面不允许删除系统字段");
        removeDetailMsg.Should().Contain("lot_no");

        // 3. 保留全部系统字段仅修改 remark 标签 -> 应保存成功
        var validEditConfig = config;
        validEditConfig.Header.Fields.First(f => f.Code == "remark").Label = "单据备注";
        var validRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config = validEditConfig }));
        validRes.StatusCode.Should().Be(HttpStatusCode.OK, await validRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PublishPreview_ShouldReturnConfigChanges_WhenConfigOrLabelsChangeWithoutDdlChange()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 获取已发布的系统内置页面 oth_in（PublishedVersion == 1）
        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/pages?page=1&pageSize=20&keyword=oth_in", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var othInItem = (await listRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items")
            .EnumerateArray().First(x => x.GetProperty("code").GetString() == "oth_in");
        var pageId = othInItem.GetProperty("id").GetString()!;
        var config = JsonSerializer.Deserialize<PageConfig>(othInItem.GetProperty("draftJson").GetString()!, JsonOptions)!;

        // 修改页面名称、单头 remark 标签、单头字段列表展示、明细字段标签以及操作/规则配置（物理表结构不变）
        config.Basic.Name = "其他入库单(已调整)";
        var remarkField = config.Header.Fields.First(f => f.Code == "remark");
        remarkField.Label = "单据备注";
        remarkField.List = new FieldListConfig { Show = true, Width = 240 };

        var detailLineRemark = config.Details[0].Fields.First(f => f.Code == "remark");
        detailLineRemark.Label = "明细备注";

        config.Rules ??= [];
        config.Rules.Add(new PageRuleConfig
        {
            Id = "rule_check_remark",
            Type = "validate",
            Scope = RuleScope.ForHeader(),
            Level = "warn",
            Message = "建议填写备注"
        });

        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}", adminToken, new { config }));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateRes.Content.ReadAsStringAsync());

        var previewRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish-preview", adminToken));
        previewRes.StatusCode.Should().Be(HttpStatusCode.OK, await previewRes.Content.ReadAsStringAsync());

        var previewData = (await previewRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        previewData.GetProperty("hasDestructiveChanges").GetBoolean().Should().BeFalse();
        previewData.GetProperty("changes").GetArrayLength().Should().Be(0);
        previewData.GetProperty("hasConfigChanges").GetBoolean().Should().BeTrue();

        var configChanges = previewData.GetProperty("configChanges").EnumerateArray().ToList();
        configChanges.Should().Contain(c =>
            c.GetProperty("scope").GetString() == "basic"
            && c.GetProperty("changeType").GetString() == "Modify"
            && c.GetProperty("before").GetString() == "其他入库单"
            && c.GetProperty("after").GetString() == "其他入库单(已调整)");
        configChanges.Should().Contain(c =>
            c.GetProperty("scope").GetString() == "header"
            && c.GetProperty("targetCode").GetString() == "remark"
            && c.GetProperty("changeType").GetString() == "Modify"
            && c.GetProperty("before").GetString() == "备注"
            && c.GetProperty("after").GetString() == "单据备注");
        configChanges.Should().Contain(c =>
            c.GetProperty("scope").GetString() == "detail"
            && c.GetProperty("changeType").GetString() == "Modify"
            && c.GetProperty("before").GetString() == "备注"
            && c.GetProperty("after").GetString() == "明细备注");
        configChanges.Should().Contain(c =>
            c.GetProperty("scope").GetString() == "rule"
            && c.GetProperty("targetCode").GetString() == "rule_check_remark"
            && c.GetProperty("changeType").GetString() == "Add");
    }
}
