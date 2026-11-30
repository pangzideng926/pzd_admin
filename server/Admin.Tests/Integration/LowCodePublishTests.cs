using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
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

public sealed class LowCodePublishTests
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

    private static string BuildPurchaseOrderDesign(
        string orderNoLen = "64",
        bool includeRemark = true,
        bool includeExtraCol = false,
        bool includeDetail = true)
    {
        var remarkField = includeRemark
            ? """,{ "id": "f3", "code": "remark", "label": "备注", "widget": "input", "dataType": "string", "length": 100 }"""
            : string.Empty;
        var extraCol = includeExtraCol
            ? """,{ "id": "f4", "code": "supplier", "label": "供应商", "widget": "input", "dataType": "string", "length": 120 }"""
            : string.Empty;
        var detailsJson = includeDetail
            ? """
              [
                {
                  "id": "d1",
                  "code": "items",
                  "name": "采购明细",
                  "columns": [
                    { "id": "c1", "code": "sku_name", "label": "商品名称", "widget": "input", "dataType": "string", "length": 100, "required": true },
                    { "id": "c2", "code": "qty", "label": "数量", "widget": "number", "dataType": "int", "required": true }
                  ]
                }
              ]
              """
            : "[]";

        return $$"""
        {
          "layout": { "columns": 2, "labelWidth": 120 },
          "main": {
            "code": "main",
            "name": "采购主表",
            "fields": [
              { "id": "f1", "code": "order_no", "label": "采购单号", "widget": "input", "dataType": "string", "length": {{orderNoLen}}, "required": true, "unique": true },
              { "id": "f2", "code": "amount", "label": "金额", "widget": "number", "dataType": "decimal", "precision": 18, "scale": 2 }{{remarkField}}{{extraCol}}
            ]
          },
          "details": {{detailsJson}}
        }
        """;
    }

    [Fact]
    public async Task LowCodeCrudAndPublishFlow_ShouldValidateCreatePublishGate409AndSyncMenus()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();

        // Seeded default admin should have lowcode:form:* permissions
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var mePerms = (await meRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        mePerms.Should().Contain(["lowcode:form:view", "lowcode:form:add", "lowcode:form:edit", "lowcode:form:delete", "lowcode:form:publish"]);

        // Create a role in default tenant & assign to admin user so we also verify admin-role menu granting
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

        // 1. Server-side validation rejects reserved field name even if client sends it
        const string badDesign = """
        {
          "layout": { "columns": 2, "labelWidth": 120 },
          "main": {
            "code": "main",
            "name": "主表",
            "fields": [
              { "id": "f1", "code": "tenant_id", "label": "租户", "widget": "input", "dataType": "string", "length": 50 }
            ]
          },
          "details": []
        }
        """;
        var badRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", adminToken, new
        {
            code = "bad_form",
            name = "非法表单",
            designJson = badDesign
        }));
        badRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. Create valid form
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", adminToken, new
        {
            code = "purchase_order",
            name = "采购单",
            designJson = BuildPurchaseOrderDesign()
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var createdJson = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        var formId = createdJson.GetProperty("data").GetProperty("id").GetString()!;
        createdJson.GetProperty("data").GetProperty("status").GetInt32().Should().Be(0);
        createdJson.GetProperty("data").GetProperty("version").GetInt32().Should().Be(0);

        // Verify list & get endpoints
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/forms?page=1&pageSize=10&keyword=purchase", adminToken));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await pageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);

        var allRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/forms/all", adminToken));
        allRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. First publish-preview & publish
        var preview1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formId}/publish-preview", adminToken));
        preview1.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview1Json = await preview1.Content.ReadFromJsonAsync<JsonElement>();
        preview1Json.GetProperty("data").GetProperty("hasDestructiveChanges").GetBoolean().Should().BeFalse();

        var publish1 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formId}/publish", adminToken, new
        {
            confirmDestructive = false
        }));
        publish1.StatusCode.Should().Be(HttpStatusCode.OK, await publish1.Content.ReadAsStringAsync());
        var publish1Json = await publish1.Content.ReadFromJsonAsync<JsonElement>();
        publish1Json.GetProperty("data").GetProperty("status").GetInt32().Should().Be(1);
        publish1Json.GetProperty("data").GetProperty("version").GetInt32().Should().Be(1);
        var menuId = publish1Json.GetProperty("data").GetProperty("menuId").GetString()!;
        menuId.Should().NotBeNullOrEmpty();

        // Verify physical tables created + 5 menu permissions granted + /auth/me updated
        var meAfter1 = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        var meAfter1Data = (await meAfter1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var permsAfter1 = meAfter1Data.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        permsAfter1.Should().Contain(
        [
            "lc:purchase_order:view",
            "lc:purchase_order:add",
            "lc:purchase_order:edit",
            "lc:purchase_order:delete",
            "lc:purchase_order:print"
        ]);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.DbMaintenance.IsAnyTable("lc_purchase_order_main", false).Should().BeTrue();
            db.DbMaintenance.IsAnyTable("lc_purchase_order_items", false).Should().BeTrue();

            var menu = await db.Queryable<SysMenu>().FirstAsync(m => m.Id == long.Parse(menuId) && !m.IsDeleted);
            menu.Should().NotBeNull();
            menu.Path.Should().Be("/lowcode/runtime/purchase_order");
            menu.Component.Should().Be("lowcode/runtime");
            menu.PermissionCode.Should().Be("lc:purchase_order:view");
            menu.LowCodeFormId.Should().Be(long.Parse(formId));
            menu.Client.Should().Be(MenuClient.All);

            var childBtns = await db.Queryable<SysMenu>().Where(m => m.ParentId == menu.Id && !m.IsDeleted).ToListAsync();
            childBtns.Should().HaveCount(4);

            // Insert sample row into physical table to verify row preservation across subsequent DDL
            await db.Ado.ExecuteCommandAsync(
                "INSERT INTO lc_purchase_order_main (id, tenant_id, org_id, created_by, created_at, updated_by, updated_at, is_deleted, order_no, amount, remark) " +
                "VALUES (5001, 1, 1, 1, '2026-01-01', 1, '2026-01-01', 0, 'PO-2026-01', 199.5, 'keep-me')");
        }

        // 4. Re-publish with safe change (title change + new column) -> updates title only, NO duplicate menus
        var updateSafe = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/forms/{formId}", adminToken, new
        {
            name = "采购订单V2",
            designJson = BuildPurchaseOrderDesign(orderNoLen: "64", includeRemark: true, includeExtraCol: true)
        }));
        updateSafe.StatusCode.Should().Be(HttpStatusCode.OK);

        var publish2 = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formId}/publish", adminToken, new
        {
            confirmDestructive = false
        }));
        publish2.StatusCode.Should().Be(HttpStatusCode.OK);
        (await publish2.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("version").GetInt32().Should().Be(2);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.DbMaintenance.IsAnyColumn("lc_purchase_order_main", "supplier", false).Should().BeTrue();

            var menusForForm = await db.Queryable<SysMenu>()
                .Where(m => m.LowCodeFormId == long.Parse(formId) && !m.IsDeleted)
                .ToListAsync();
            menusForForm.Should().HaveCount(5); // 1 menu + 4 buttons, no duplicates!
            menusForForm.Single(m => m.Type == MenuType.Menu).Title.Should().Be("采购订单V2");
        }

        // 5. Re-publish with destructive changes (narrow order_no 64->32, remove remark) -> 409 gate then confirm
        var updateDestructive = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/forms/{formId}", adminToken, new
        {
            name = "采购订单V3",
            designJson = BuildPurchaseOrderDesign(orderNoLen: "32", includeRemark: false, includeExtraCol: true)
        }));
        updateDestructive.StatusCode.Should().Be(HttpStatusCode.OK);

        var publishBlocked = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formId}/publish", adminToken, new
        {
            confirmDestructive = false
        }));
        publishBlocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var blockedJson = await publishBlocked.Content.ReadFromJsonAsync<JsonElement>();
        blockedJson.GetProperty("code").GetInt32().Should().Be(40901);
        blockedJson.GetProperty("data").GetProperty("requiresConfirmation").GetBoolean().Should().BeTrue();
        blockedJson.GetProperty("data").GetProperty("changes").GetArrayLength().Should().BeGreaterThan(0);

        // Confirm destructive publish
        var publishConfirmed = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formId}/publish", adminToken, new
        {
            confirmDestructive = true
        }));
        publishConfirmed.StatusCode.Should().Be(HttpStatusCode.OK, await publishConfirmed.Content.ReadAsStringAsync());
        (await publishConfirmed.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("version").GetInt32().Should().Be(3);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                // Removed column marked Disabled in lc_column, physical column & data preserved!
                var remarkMeta = await db.Queryable<LcColumn>()
                    .FirstAsync(c => c.Code == "remark" && !c.IsDeleted);
                remarkMeta.Should().NotBeNull();
                remarkMeta.Status.Should().Be(LcMetaStatus.Disabled);

                db.DbMaintenance.IsAnyColumn("lc_purchase_order_main", "remark", false).Should().BeTrue();

                var existingRow = await db.Ado.SqlQuerySingleAsync<dynamic>(
                    "SELECT order_no, remark FROM lc_purchase_order_main WHERE id = 5001");
                ((string)existingRow.order_no).Should().Be("PO-2026-01");
                ((string)existingRow.remark).Should().Be("keep-me");
            }
        }
    }

    [Fact]
    public async Task LowCodeForms_ShouldEnforcePermissionsAndTenantIsolation()
    {
        using var app = new SeededLowCodeAppFactory();
        var client = app.CreateClient();

        var defaultAdminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // Create same form code in both tenants (isolated by tenant_id)
        var res1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", defaultAdminToken, new
        {
            code = "leave_req",
            name = "默认租户请假单",
            designJson = BuildPurchaseOrderDesign()
        }));
        res1.StatusCode.Should().Be(HttpStatusCode.OK);
        var id1 = (await res1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var res2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", demoAdminToken, new
        {
            code = "leave_req",
            name = "演示租户请假单",
            designJson = BuildPurchaseOrderDesign()
        }));
        res2.StatusCode.Should().Be(HttpStatusCode.OK);

        // Demo tenant cannot read default tenant's form
        var crossGet = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/forms/{id1}", demoAdminToken));
        crossGet.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // User without lowcode permissions gets 403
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
        var forbiddenRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/forms", plainToken));
        forbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Delete form in default tenant
        var delRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lowcode/forms/{id1}", defaultAdminToken));
        delRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var getAfterDel = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/forms/{id1}", defaultAdminToken));
        getAfterDel.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
