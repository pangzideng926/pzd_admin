using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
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

public sealed class PrintTemplateTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededPrintAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededPrintAppFactory()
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

        public async Task DrainLogsAsync()
        {
            var queue = Factory.Services.GetRequiredService<IBackgroundLogQueue>();
            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue("background log queue should drain within timeout");
        }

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
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private static string BuildPurchaseOrderDesignJson() => """
    {
      "layout": { "columns": 2, "labelWidth": 120 },
      "main": {
        "code": "main",
        "name": "采购单主表",
        "fields": [
          {
            "id": "f1", "code": "order_no", "label": "采购单号", "widget": "input",
            "dataType": "string", "length": 32, "required": true, "unique": true,
            "list": { "show": true, "search": true, "sortable": true, "width": 160 }
          },
          {
            "id": "f2", "code": "supplier", "label": "供应商", "widget": "input",
            "dataType": "string", "length": 80, "required": true,
            "list": { "show": true, "search": true, "sortable": false, "width": 180 }
          },
          {
            "id": "f3", "code": "order_date", "label": "采购日期", "widget": "date",
            "dataType": "date",
            "list": { "show": true, "search": false, "sortable": true, "width": 120 }
          },
          {
            "id": "f4", "code": "total_amount", "label": "总金额", "widget": "number",
            "dataType": "decimal", "precision": 12, "scale": 2,
            "list": { "show": true, "search": false, "sortable": true, "width": 120 }
          },
          {
            "id": "f5", "code": "status", "label": "状态", "widget": "select",
            "dataType": "dict", "dictCode": "po_status",
            "list": { "show": true, "search": true, "sortable": false, "width": 100 }
          }
        ]
      },
      "details": [
        {
          "id": "d1",
          "code": "items",
          "name": "采购明细",
          "columns": [
            { "id": "c1", "code": "item_name", "label": "物品名称", "widget": "input", "dataType": "string", "length": 100, "required": true },
            { "id": "c2", "code": "qty", "label": "数量", "widget": "number", "dataType": "int", "required": true },
            { "id": "c3", "code": "unit_price", "label": "单价", "widget": "number", "dataType": "decimal", "precision": 10, "scale": 2 },
            { "id": "c4", "code": "amount", "label": "金额", "widget": "number", "dataType": "decimal", "precision": 12, "scale": 2 }
          ]
        }
      ]
    }
    """;

    private static async Task<string> CreateAndPublishPurchaseOrderAsync(HttpClient client, string token)
    {
        var createFormRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", token, new
        {
            code = "purchase_order",
            name = "采购单",
            designJson = BuildPurchaseOrderDesignJson(),
            schemaJson = """{"type":"object"}""",
            listJson = """{"columns":[]}"""
        }));
        createFormRes.StatusCode.Should().Be(HttpStatusCode.OK, await createFormRes.Content.ReadAsStringAsync());
        var formId = (await createFormRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formId}/publish", token, new
        {
            confirmDestructive = false
        }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return formId;
    }

    [Fact]
    public async Task PrintTemplate_CrudUniqueCodeAndCrossTenantIsolation_ShouldWork()
    {
        using var app = new SeededPrintAppFactory();
        var client = app.CreateClient();

        var defaultToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // Verify seeded print permissions in /auth/me and sys_tenant_menu
        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", defaultToken));
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var perms = (await meRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        perms.Should().Contain(
        [
            "print:template:view",
            "print:template:add",
            "print:template:edit",
            "print:template:delete"
        ]);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var printMenuCodes = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && m.PermissionCode.StartsWith("print:template:"))
                    .Select(m => new { m.Id, m.PermissionCode })
                    .ToListAsync();
                printMenuCodes.Select(x => x.PermissionCode).Should().BeEquivalentTo(
                [
                    "print:template:view",
                    "print:template:add",
                    "print:template:edit",
                    "print:template:delete"
                ]);

                var tenants = await db.Queryable<SysTenant>().Where(t => !t.IsDeleted).ToListAsync();
                foreach (var tenant in tenants)
                {
                    var grantedIds = (await db.Queryable<SysTenantMenu>()
                        .Where(tm => tm.TenantId == tenant.Id && !tm.IsDeleted)
                        .Select(tm => tm.MenuId)
                        .ToListAsync()).ToHashSet();
                    grantedIds.Should().Contain(printMenuCodes.Select(x => x.Id));
                }
            }
        }

        // Create template in default tenant
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", defaultToken, new
        {
            code = "po_default",
            name = "采购单标准模板",
            paperType = "A4",
            width = 210.0m,
            height = 297.0m,
            orientation = "portrait",
            templateJson = """{"panels":[{"index":0,"paperType":"A4","width":210,"height":297}]}""",
            sampleDataJson = """{"order_no":"PO-001"}""",
            fieldsJson = """{"mainFields":[{"field":"order_no","text":"采购单号"}]}""",
            status = 1
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var created = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var templateId = created.GetProperty("id").GetString()!;
        created.GetProperty("code").GetString().Should().Be("po_default");
        created.GetProperty("paperType").GetString().Should().Be("A4");
        created.GetProperty("width").GetDecimal().Should().Be(210m);
        created.GetProperty("height").GetDecimal().Should().Be(297m);
        created.GetProperty("orientation").GetString().Should().Be("portrait");
        created.GetProperty("status").GetInt32().Should().Be(1);

        // Duplicate code within same tenant should fail with 400
        var dupRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", defaultToken, new
        {
            code = "po_default",
            name = "重复编码模板",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = """{"panels":[]}""",
            status = 1
        }));
        dupRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Same code in another tenant (demo) succeeds (cross-tenant isolation)
        var demoCreateRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", demoToken, new
        {
            code = "po_default",
            name = "演示租户采购单模板",
            paperType = "A5",
            width = 148m,
            height = 210m,
            orientation = "landscape",
            templateJson = """{"panels":[{"index":0}]}""",
            status = 1
        }));
        demoCreateRes.StatusCode.Should().Be(HttpStatusCode.OK, await demoCreateRes.Content.ReadAsStringAsync());
        var demoTemplateId = (await demoCreateRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // Cross-tenant GET / PUT / DELETE blocked
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/{templateId}", demoToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/print/templates/{templateId}", demoToken, new
        {
            code = "po_default",
            name = "越权修改",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = """{"panels":[]}""",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/print/templates/{templateId}", demoToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Demo tenant code lookup returns demo's own template, not default's
        var demoByCode = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates/code/po_default", demoToken));
        demoByCode.StatusCode.Should().Be(HttpStatusCode.OK);
        (await demoByCode.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString().Should().Be(demoTemplateId);

        // Paged query with keyword & status
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates?page=1&pageSize=10&keyword=采购单标准", defaultToken));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var pageData = (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        pageData.GetProperty("total").GetInt32().Should().Be(1);
        pageData.GetProperty("items")[0].GetProperty("id").GetString().Should().Be(templateId);

        // Update template
        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/print/templates/{templateId}", defaultToken, new
        {
            code = "po_default_v2",
            name = "采购单标准模板V2",
            paperType = "Custom",
            width = 241m,
            height = 140m,
            orientation = "landscape",
            templateJson = """{"panels":[{"index":0,"width":241,"height":140}]}""",
            sampleDataJson = """{"order_no":"PO-002"}""",
            fieldsJson = """{"mainFields":[]}""",
            status = 1
        }));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateRes.Content.ReadAsStringAsync());
        var updated = (await updateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        updated.GetProperty("code").GetString().Should().Be("po_default_v2");
        updated.GetProperty("paperType").GetString().Should().Be("Custom");
        updated.GetProperty("width").GetDecimal().Should().Be(241m);
        updated.GetProperty("height").GetDecimal().Should().Be(140m);
        updated.GetProperty("orientation").GetString().Should().Be("landscape");

        // Delete template (soft delete)
        var deleteRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/print/templates/{templateId}", defaultToken));
        deleteRes.StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/{templateId}", defaultToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates/code/po_default_v2", defaultToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Verify OpLog recorded
        await app.DrainLogsAsync();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var opActions = await db.Queryable<SysOpLog>()
                    .Where(l => l.Module == "打印管理")
                    .Select(l => l.Action)
                    .ToListAsync();
                opActions.Should().Contain(["新增打印模板", "编辑打印模板", "删除打印模板"]);
            }
        }
    }

    [Fact]
    public async Task PrintTemplate_BindPurchaseOrderFormFieldsByFormByCodeAndPermissions_ShouldWork()
    {
        using var app = new SeededPrintAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");
        var formId = await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        // 1. GET /form-fields/{formId} returns mainFields and detailTables
        var fieldsRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/form-fields/{formId}", adminToken));
        fieldsRes.StatusCode.Should().Be(HttpStatusCode.OK, await fieldsRes.Content.ReadAsStringAsync());
        var fieldsData = (await fieldsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        fieldsData.GetProperty("formId").GetString().Should().Be(formId);
        fieldsData.GetProperty("formCode").GetString().Should().Be("purchase_order");
        fieldsData.GetProperty("formName").GetString().Should().Be("采购单");

        var mainFields = fieldsData.GetProperty("mainFields").EnumerateArray().ToList();
        mainFields.Select(x => x.GetProperty("field").GetString()!).Should().ContainInOrder(
            "order_no", "supplier", "order_date", "total_amount", "status");
        var statusField = mainFields.Single(x => x.GetProperty("field").GetString() == "status");
        statusField.GetProperty("dataType").GetString().Should().Be("dict");
        statusField.GetProperty("dictCode").GetString().Should().Be("po_status");

        var detailTables = fieldsData.GetProperty("detailTables").EnumerateArray().ToList();
        detailTables.Should().HaveCount(1);
        detailTables[0].GetProperty("code").GetString().Should().Be("items");
        detailTables[0].GetProperty("name").GetString().Should().Be("采购明细");
        var detailCols = detailTables[0].GetProperty("columns").EnumerateArray().ToList();
        detailCols.Select(x => x.GetProperty("field").GetString()!).Should().ContainInOrder(
            "item_name", "qty", "unit_price", "amount");

        // Demo tenant cannot inspect default tenant's form-fields
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/form-fields/{formId}", demoToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 2. Bind enabled & disabled templates to purchase_order
        var createEnabledRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", adminToken, new
        {
            code = "po_print_enabled",
            name = "采购单打印模板(启用)",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = """{"panels":[{"index":0}]}""",
            lowCodeFormId = formId,
            status = 1
        }));
        createEnabledRes.StatusCode.Should().Be(HttpStatusCode.OK, await createEnabledRes.Content.ReadAsStringAsync());
        var enabledData = (await createEnabledRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        enabledData.GetProperty("lowCodeFormId").GetString().Should().Be(formId);
        enabledData.GetProperty("lowCodeFormName").GetString().Should().Be("采购单");

        var createDisabledRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", adminToken, new
        {
            code = "po_print_disabled",
            name = "采购单打印模板(禁用)",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = """{"panels":[{"index":0}]}""",
            lowCodeFormId = formId,
            status = 0
        }));
        createDisabledRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Seed non-admin user without print:template:* and view-only user
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().Where(t => t.Code == "default").FirstAsync();
                var rootOrg = await db.Queryable<SysOrg>().Where(o => o.TenantId == defaultTenant.Id && o.ParentId == 0).FirstAsync();
                var viewMenu = await db.Queryable<SysMenu>().Where(m => m.PermissionCode == "print:template:view").FirstAsync();

                var roleViewOnly = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "打印只读",
                    Code = "print_view_only",
                    DataScope = Admin.Framework.DataScope.DataScopeType.All,
                    Status = 1
                };
                await db.Insertable(roleViewOnly).ExecuteCommandAsync();
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    RoleId = roleViewOnly.Id,
                    MenuId = viewMenu.Id
                }).ExecuteCommandAsync();

                var noPermUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "no_print_perm",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "无打印管理权限用户",
                    Status = 1
                };
                var viewOnlyUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "view_print_perm",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "只读打印用户",
                    Status = 1
                };
                await db.Insertable(new[] { noPermUser, viewOnlyUser }).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = viewOnlyUser.Id,
                    RoleId = roleViewOnly.Id
                }).ExecuteCommandAsync();
            }
        }

        var noPermToken = await LoginAndGetTokenAsync(client, "default", "no_print_perm", "Admin@123");
        var viewOnlyToken = await LoginAndGetTokenAsync(client, "default", "view_print_perm", "Admin@123");

        // Unauthenticated -> 401
        (await client.GetAsync("/api/v1/print/templates/code/po_print_enabled"))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Authenticated user without print:template:* gets 403 on template management endpoints
        var forbidList = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates", noPermToken));
        forbidList.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await forbidList.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetInt32().Should().Be(403);

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/form-fields/{formId}", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", noPermToken, new
        {
            code = "x",
            name = "x",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = "{}",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // View-only user can list & get form-fields, but gets 403 on add/edit/delete
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates", viewOnlyToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/form-fields/{formId}", viewOnlyToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/print/templates/{enabledData.GetProperty("id").GetString()}", viewOnlyToken, new
        {
            code = "po_print_enabled",
            name = "x",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = "{}",
            status = 1
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/print/templates/{enabledData.GetProperty("id").GetString()}", viewOnlyToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Authenticated user CAN access /by-form/{formId} and /code/{code}, returning only enabled templates
        var byFormRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/by-form/{formId}", noPermToken));
        byFormRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var byFormItems = (await byFormRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        byFormItems.Should().HaveCount(1);
        byFormItems[0].GetProperty("code").GetString().Should().Be("po_print_enabled");
        byFormItems[0].GetProperty("lowCodeFormName").GetString().Should().Be("采购单");

        var byCodeEnabled = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates/code/po_print_enabled", noPermToken));
        byCodeEnabled.StatusCode.Should().Be(HttpStatusCode.OK);
        (await byCodeEnabled.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("name").GetString().Should().Be("采购单打印模板(启用)");

        var byCodeDisabled = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates/code/po_print_disabled", noPermToken));
        byCodeDisabled.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
