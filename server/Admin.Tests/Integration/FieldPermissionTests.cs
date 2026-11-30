using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles;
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

public sealed class FieldPermissionTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class FieldPermAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public FieldPermAppFactory()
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
                builder.ConfigureServices(services =>
                {
                    services.AddFieldPermServices();
                });
            });
        }

        public HttpClient CreateClient()
        {
            var client = Factory.CreateClient();
            using var scope = Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            db.CodeFirst.InitTables(typeof(SysFieldPerm));
            return client;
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
            "dataType": "string", "length": 80, "required": true, "defaultValue": "默认供应商",
            "list": { "show": true, "search": true, "sortable": false, "width": 180 }
          },
          {
            "id": "f3", "code": "secret_cost", "label": "内部成本", "widget": "number",
            "dataType": "decimal", "precision": 12, "scale": 2, "required": true, "defaultValue": "88.50",
            "list": { "show": true, "search": true, "sortable": true, "width": 120 }
          },
          {
            "id": "f4", "code": "req_no_default", "label": "隐藏必填无默认", "widget": "input",
            "dataType": "string", "length": 50, "required": true,
            "list": { "show": false, "search": false, "sortable": false }
          },
          {
            "id": "f5", "code": "status", "label": "状态", "widget": "select",
            "dataType": "dict", "dictCode": "po_status", "defaultValue": "draft",
            "list": { "show": true, "search": true, "sortable": false, "width": 100 }
          },
          {
            "id": "f6", "code": "remark", "label": "备注", "widget": "textarea",
            "dataType": "string", "length": 200,
            "list": { "show": true, "search": true, "sortable": false }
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
            { "id": "c3", "code": "unit_price", "label": "单价", "widget": "number", "dataType": "decimal", "precision": 10, "scale": 2, "defaultValue": "25.00" },
            { "id": "c4", "code": "cost_price", "label": "底价", "widget": "number", "dataType": "decimal", "precision": 10, "scale": 2, "required": true, "defaultValue": "15.00" }
          ]
        }
      ]
    }
    """;

    private static async Task SeedPurchaseOrderDictAsync(HttpClient client, string token)
    {
        var typeRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/dicts/types", token, new
        {
            name = "采购单状态",
            code = "po_status",
            status = 1
        }));
        typeRes.StatusCode.Should().Be(HttpStatusCode.OK, await typeRes.Content.ReadAsStringAsync());
        var typeId = (await typeRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        foreach (var (label, value, sort) in new[]
        {
            ("草稿", "draft", 1),
            ("已审核", "approved", 2)
        })
        {
            var itemRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/dicts/items", token, new
            {
                dictTypeId = typeId,
                label,
                value,
                sort,
                status = 1
            }));
            itemRes.StatusCode.Should().Be(HttpStatusCode.OK, await itemRes.Content.ReadAsStringAsync());
        }
    }

    private static async Task<long> CreateAndPublishPurchaseOrderAsync(HttpClient client, string token)
    {
        var createFormRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", token, new
        {
            code = "purchase_order",
            name = "采购单",
            designJson = BuildPurchaseOrderDesignJson(),
            schemaJson = """{"type":"object"}""",
            listJson = """{"columns":[{"code":"order_no","search":true,"sortable":true},{"code":"supplier","search":true,"sortable":false},{"code":"secret_cost","search":true,"sortable":true},{"code":"status","search":true,"sortable":false},{"code":"remark","search":true,"sortable":false}]}"""
        }));
        createFormRes.StatusCode.Should().Be(HttpStatusCode.OK, await createFormRes.Content.ReadAsStringAsync());
        var formIdStr = (await createFormRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lowcode/forms/{formIdStr}/publish", token, new
        {
            confirmDestructive = false
        }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return long.Parse(formIdStr, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task GetAndPutRoleFieldPermissions_ShouldReturnGroupedFieldsValidateModesAndReplaceInTransaction()
    {
        using var app = new FieldPermAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        await SeedPurchaseOrderDictAsync(client, adminToken);
        var formId = await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        long roleId;
        long noPermUserRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "采购专员",
                    Code = "po_staff",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                var noPermRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "无角色权限用户",
                    Code = "no_role_perm",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                await db.Insertable(new[] { role, noPermRole }).ExecuteCommandAsync();
                roleId = role.Id;
                noPermUserRoleId = noPermRole.Id;

                var noPermUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "no_role_perm_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "普通用户",
                    Status = 1
                };
                await db.Insertable(noPermUser).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = noPermUser.Id,
                    RoleId = noPermUserRoleId
                }).ExecuteCommandAsync();
            }
        }

        // 1. Permission check: unprivileged user gets 403
        var noPermToken = await LoginAndGetTokenAsync(client, "default", "no_role_perm_user", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{formId}", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{formId}", noPermToken, new
        {
            items = new[] { new { fieldPath = "supplier", mode = "ReadOnly" } }
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Cross-tenant isolation: demo_admin cannot access default tenant's role/form
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{formId}", demoAdminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 3. Initial GET returns grouped main + detail fields, all defaulting to Editable
        var getInitRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{formId}", adminToken));
        getInitRes.StatusCode.Should().Be(HttpStatusCode.OK, await getInitRes.Content.ReadAsStringAsync());
        var initData = (await getInitRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        initData.GetProperty("formId").GetString().Should().Be(formId.ToString(CultureInfo.InvariantCulture));
        initData.GetProperty("formCode").GetString().Should().Be("purchase_order");
        initData.GetProperty("formName").GetString().Should().Be("采购单");

        var groups = initData.GetProperty("groups").EnumerateArray().ToList();
        groups.Should().HaveCount(2);

        var mainGroup = groups[0];
        mainGroup.GetProperty("role").GetInt32().Should().Be(1);
        var mainFields = mainGroup.GetProperty("fields").EnumerateArray().ToList();
        mainFields.Should().Contain(f =>
            f.GetProperty("fieldPath").GetString() == "order_no"
            && f.GetProperty("code").GetString() == "order_no"
            && f.GetProperty("label").GetString() == "采购单号"
            && f.GetProperty("dataType").GetString() == "string"
            && f.GetProperty("mode").GetString() == "Editable");

        var detailGroup = groups[1];
        detailGroup.GetProperty("role").GetInt32().Should().Be(2);
        detailGroup.GetProperty("tableCode").GetString().Should().Be("items");
        var detailFields = detailGroup.GetProperty("fields").EnumerateArray().ToList();
        detailFields.Should().Contain(f =>
            f.GetProperty("fieldPath").GetString() == "items.cost_price"
            && f.GetProperty("code").GetString() == "cost_price"
            && f.GetProperty("mode").GetString() == "Editable");

        // 4. PUT validates mode values (400 on invalid mode)
        var badPutRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "Forbidden" }
            }
        }));
        badPutRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 5. PUT persists field perms and replaces previous rows in transaction
        var putRes1 = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "Hidden" },
                new { fieldPath = "supplier", mode = "ReadOnly" },
                new { fieldPath = "items.cost_price", mode = "Hidden" }
            }
        }));
        putRes1.StatusCode.Should().Be(HttpStatusCode.OK, await putRes1.Content.ReadAsStringAsync());

        var putRes2 = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "ReadOnly" },
                new { fieldPath = "items.unit_price", mode = "Hidden" }
            }
        }));
        putRes2.StatusCode.Should().Be(HttpStatusCode.OK, await putRes2.Content.ReadAsStringAsync());

        var getUpdatedRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{formId}", adminToken));
        var updatedGroups = (await getUpdatedRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("groups").EnumerateArray().ToList();

        var updatedMainFields = updatedGroups[0].GetProperty("fields").EnumerateArray()
            .ToDictionary(x => x.GetProperty("fieldPath").GetString()!, x => x.GetProperty("mode").GetString()!);
        updatedMainFields["secret_cost"].Should().Be("ReadOnly");
        updatedMainFields["supplier"].Should().Be("Editable"); // replaced by putRes2

        var updatedDetailFields = updatedGroups[1].GetProperty("fields").EnumerateArray()
            .ToDictionary(x => x.GetProperty("fieldPath").GetString()!, x => x.GetProperty("mode").GetString()!);
        updatedDetailFields["items.unit_price"].Should().Be("Hidden");
        updatedDetailFields["items.cost_price"].Should().Be("Editable"); // replaced by putRes2

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var activeCount = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM sys_field_perm WHERE role_id = @roleId AND form_id = @formId AND is_deleted = 0",
                new SugarParameter("@roleId", roleId),
                new SugarParameter("@formId", formId)), CultureInfo.InvariantCulture);
            activeCount.Should().Be(2);

            var deletedCount = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM sys_field_perm WHERE role_id = @roleId AND form_id = @formId AND is_deleted = 1",
                new SugarParameter("@roleId", roleId),
                new SugarParameter("@formId", formId)), CultureInfo.InvariantCulture);
            deletedCount.Should().Be(3);
        }
    }

    [Fact]
    public async Task SingleRole_ShouldStripHiddenOnReadApplyDefaultOnCreateAndPreserveOnUpdate()
    {
        using var app = new FieldPermAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        await SeedPurchaseOrderDictAsync(client, adminToken);
        var formId = await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        long roleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);

                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:view" && !m.IsDeleted);
                var addMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:add" && !m.IsDeleted);
                var editMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:edit" && !m.IsDeleted);

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "受限采购员",
                    Code = "restricted_buyer",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                await db.Insertable(role).ExecuteCommandAsync();
                roleId = role.Id;

                await db.Insertable(new[] { viewMenu, addMenu, editMenu }.Select(m => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    RoleId = roleId,
                    MenuId = m.Id
                }).ToList()).ExecuteCommandAsync();

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "restricted_buyer_1",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "受限采购员1",
                    Status = 1
                };
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    UserId = user.Id,
                    RoleId = roleId
                }).ExecuteCommandAsync();
            }
        }

        // Configure Hidden / ReadOnly / Editable on main and detail fields
        var putPermRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "Hidden" },
                new { fieldPath = "remark", mode = "Hidden" },
                new { fieldPath = "req_no_default", mode = "Hidden" },
                new { fieldPath = "supplier", mode = "ReadOnly" },
                new { fieldPath = "status", mode = "ReadOnly" },
                new { fieldPath = "items.cost_price", mode = "Hidden" },
                new { fieldPath = "items.unit_price", mode = "ReadOnly" }
            }
        }));
        putPermRes.StatusCode.Should().Be(HttpStatusCode.OK, await putPermRes.Content.ReadAsStringAsync());

        var buyerToken = await LoginAndGetTokenAsync(client, "default", "restricted_buyer_1", "Admin@123");

        // 1. /meta returns resolved fieldPermissions for buyer, empty for admin
        var buyerMeta = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", buyerToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var buyerFp = buyerMeta.GetProperty("data").GetProperty("fieldPermissions");
        buyerFp.GetProperty("secret_cost").GetString().Should().Be("Hidden");
        buyerFp.GetProperty("remark").GetString().Should().Be("Hidden");
        buyerFp.GetProperty("supplier").GetString().Should().Be("ReadOnly");
        buyerFp.GetProperty("items.cost_price").GetString().Should().Be("Hidden");
        buyerFp.GetProperty("items.unit_price").GetString().Should().Be("ReadOnly");

        var adminMeta = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        adminMeta.GetProperty("data").GetProperty("fieldPermissions").EnumerateObject().Should().BeEmpty();

        // 2. POST: Hidden & ReadOnly client tampering ignored, metadata DefaultValue applied, no false required error
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", buyerToken, new
        {
            order_no = "PO-FP-001",
            supplier = "黑客篡改供应商",
            secret_cost = 9999.99m,
            status = "approved",
            remark = "HIDDEN_SECRET_KW",
            items = new object[]
            {
                new { item_name = "芯片", qty = 5, unit_price = 999.00m, cost_price = 888.00m }
            }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var recordId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // Admin verifies true DB values (defaults applied, client payload ignored)
        var adminGetRes = await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{recordId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var adminRec = adminGetRes.GetProperty("data");
        adminRec.GetProperty("order_no").GetString().Should().Be("PO-FP-001");
        adminRec.GetProperty("supplier").GetString().Should().Be("默认供应商");
        adminRec.GetProperty("secret_cost").GetDecimal().Should().Be(88.50m);
        adminRec.GetProperty("status").GetString().Should().Be("draft");
        adminRec.GetProperty("remark").ValueKind.Should().Be(JsonValueKind.Null);
        adminRec.GetProperty("req_no_default").GetString().Should().Be(string.Empty);
        var adminItem = adminRec.GetProperty("items")[0];
        var detailRowId = adminItem.GetProperty("id").GetString()!;
        adminItem.GetProperty("unit_price").GetDecimal().Should().Be(25.00m);
        adminItem.GetProperty("cost_price").GetDecimal().Should().Be(15.00m);

        // Update hidden remark via admin so we can verify hidden fields aren't returned or keyword-searched
        var adminUpdateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/purchase_order/{recordId}", adminToken, new
        {
            order_no = "PO-FP-001",
            supplier = "真实供应商A",
            secret_cost = 123.45m,
            req_no_default = "SECRET_REQ",
            status = "approved",
            remark = "TOP_SECRET_REMARK",
            items = new object[]
            {
                new { id = detailRowId, item_name = "芯片", qty = 5, unit_price = 30.00m, cost_price = 20.00m }
            }
        }));
        adminUpdateRes.StatusCode.Should().Be(HttpStatusCode.OK, await adminUpdateRes.Content.ReadAsStringAsync());

        // 3. Query /page strips Hidden main fields and rejects filter/sort on Hidden fields
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", buyerToken, new
        {
            page = 1,
            pageSize = 10
        }));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK, await pageRes.Content.ReadAsStringAsync());
        var pageItem = (await pageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items")[0];
        pageItem.TryGetProperty("secret_cost", out _).Should().BeFalse();
        pageItem.TryGetProperty("remark", out _).Should().BeFalse();
        pageItem.TryGetProperty("req_no_default", out _).Should().BeFalse();
        pageItem.GetProperty("supplier").GetString().Should().Be("真实供应商A");
        pageItem.GetProperty("status").GetString().Should().Be("approved");

        // Keyword search must not match Hidden column values
        var kwHiddenRes = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", buyerToken, new
        {
            page = 1,
            pageSize = 10,
            keyword = "TOP_SECRET_REMARK"
        }))).Content.ReadFromJsonAsync<JsonElement>();
        kwHiddenRes.GetProperty("data").GetProperty("total").GetInt32().Should().Be(0);

        // Cannot filter or sort on Hidden field
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", buyerToken, new
        {
            page = 1,
            pageSize = 10,
            filters = new Dictionary<string, object> { ["secret_cost"] = 123.45m }
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", buyerToken, new
        {
            page = 1,
            pageSize = 10,
            sortBy = "secret_cost",
            sortDesc = true
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 4. GET /{id} strips Hidden main & detail columns
        var buyerGetRes = await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{recordId}", buyerToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var buyerRec = buyerGetRes.GetProperty("data");
        buyerRec.TryGetProperty("secret_cost", out _).Should().BeFalse();
        buyerRec.TryGetProperty("remark", out _).Should().BeFalse();
        buyerRec.GetProperty("supplier").GetString().Should().Be("真实供应商A");
        var buyerItem = buyerRec.GetProperty("items")[0];
        buyerItem.TryGetProperty("cost_price", out _).Should().BeFalse();
        buyerItem.GetProperty("unit_price").GetDecimal().Should().Be(30.00m);
        buyerItem.GetProperty("item_name").GetString().Should().Be("芯片");

        // 5. PUT /{id}: tampering Hidden & ReadOnly fields is ignored and existing DB values preserved
        var buyerPutRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/purchase_order/{recordId}", buyerToken, new
        {
            order_no = "PO-FP-001-REV",
            supplier = "恶意篡改供应商",
            secret_cost = 1.00m,
            req_no_default = "HACKED",
            status = "draft",
            remark = "HACKED_REMARK",
            items = new object[]
            {
                new { id = detailRowId, item_name = "升级芯片", qty = 10, unit_price = 1.00m, cost_price = 1.00m }
            }
        }));
        buyerPutRes.StatusCode.Should().Be(HttpStatusCode.OK, await buyerPutRes.Content.ReadAsStringAsync());

        var adminAfterPut = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{recordId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        adminAfterPut.GetProperty("order_no").GetString().Should().Be("PO-FP-001-REV");
        adminAfterPut.GetProperty("supplier").GetString().Should().Be("真实供应商A");
        adminAfterPut.GetProperty("secret_cost").GetDecimal().Should().Be(123.45m);
        adminAfterPut.GetProperty("req_no_default").GetString().Should().Be("SECRET_REQ");
        adminAfterPut.GetProperty("status").GetString().Should().Be("approved");
        adminAfterPut.GetProperty("remark").GetString().Should().Be("TOP_SECRET_REMARK");
        var adminAfterItem = adminAfterPut.GetProperty("items")[0];
        adminAfterItem.GetProperty("item_name").GetString().Should().Be("升级芯片");
        adminAfterItem.GetProperty("qty").GetInt32().Should().Be(10);
        adminAfterItem.GetProperty("unit_price").GetDecimal().Should().Be(30.00m);
        adminAfterItem.GetProperty("cost_price").GetDecimal().Should().Be(20.00m);
    }

    [Fact]
    public async Task MultiRoleUnionAndCacheInvalidation_ShouldPickMostPermissiveModeAndInvalidateImmediatelyOnPut()
    {
        using var app = new FieldPermAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        await SeedPurchaseOrderDictAsync(client, adminToken);
        var formId = await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        long roleAId, roleBId, disabledRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);

                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:view" && !m.IsDeleted);
                var addMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:add" && !m.IsDeleted);
                var editMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:purchase_order:edit" && !m.IsDeleted);

                var roleA = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "角色A",
                    Code = "union_role_a",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                var roleB = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "角色B",
                    Code = "union_role_b",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                var disabledRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "停用角色",
                    Code = "union_role_disabled",
                    DataScope = DataScopeType.All,
                    Status = 0
                };
                await db.Insertable(new[] { roleA, roleB, disabledRole }).ExecuteCommandAsync();
                roleAId = roleA.Id;
                roleBId = roleB.Id;
                disabledRoleId = disabledRole.Id;

                await db.Insertable(new[] { viewMenu, addMenu, editMenu }.Select(m => new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    RoleId = roleAId,
                    MenuId = m.Id
                }).ToList()).ExecuteCommandAsync();

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "multi_role_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "多角色用户",
                    Status = 1
                };
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = user.Id, RoleId = roleAId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = user.Id, RoleId = roleBId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = user.Id, RoleId = disabledRoleId }
                }).ExecuteCommandAsync();
            }
        }

        // Disabled role has Editable on secret_cost, but Status == 0 must be ignored
        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{disabledRoleId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "Editable" },
                new { fieldPath = "remark", mode = "Editable" }
            }
        }));

        // roleA: secret_cost=Hidden, supplier=Hidden, remark=Hidden, status=Hidden, items.cost_price=Hidden
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleAId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "Hidden" },
                new { fieldPath = "supplier", mode = "Hidden" },
                new { fieldPath = "remark", mode = "Hidden" },
                new { fieldPath = "status", mode = "Hidden" },
                new { fieldPath = "items.cost_price", mode = "Hidden" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // roleB:
        // - secret_cost = ReadOnly   => Hidden + ReadOnly = ReadOnly
        // - supplier = Editable      => Hidden + Editable = Editable
        // - remark = Hidden          => Hidden + Hidden = Hidden
        // - status = NOT configured  => Hidden + unconfigured(Editable) = Editable!
        // - items.cost_price = ReadOnly => Hidden + ReadOnly = ReadOnly
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleBId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "ReadOnly" },
                new { fieldPath = "supplier", mode = "Editable" },
                new { fieldPath = "remark", mode = "Hidden" },
                new { fieldPath = "items.cost_price", mode = "ReadOnly" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var multiToken = await LoginAndGetTokenAsync(client, "default", "multi_role_user", "Admin@123");

        // Create a record via admin first
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-UNION-001",
            supplier = "多角色供应商",
            secret_cost = 66.00m,
            req_no_default = "REQ",
            status = "draft",
            remark = "机密备注",
            items = new[] { new { item_name = "主板", qty = 2, unit_price = 100.00m, cost_price = 55.00m } }
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var recordId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // 1. Verify /meta resolves union accurately (and warms cache)
        var meta1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", multiToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("fieldPermissions");
        meta1.GetProperty("secret_cost").GetString().Should().Be("ReadOnly");
        meta1.GetProperty("remark").GetString().Should().Be("Hidden");
        meta1.GetProperty("items.cost_price").GetString().Should().Be("ReadOnly");
        meta1.TryGetProperty("supplier", out _).Should().BeFalse(); // Editable
        meta1.TryGetProperty("status", out _).Should().BeFalse();   // Unconfigured on roleB => Editable

        // Verify GET /{id} reflects union: remark stripped, secret_cost & items.cost_price visible
        var get1 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{recordId}", multiToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        get1.TryGetProperty("remark", out _).Should().BeFalse();
        get1.GetProperty("secret_cost").GetDecimal().Should().Be(66.00m);
        get1.GetProperty("supplier").GetString().Should().Be("多角色供应商");
        get1.GetProperty("items")[0].GetProperty("cost_price").GetDecimal().Should().Be(55.00m);

        // 2. Immediately mutate roleB via PUT: secret_cost -> Editable, status -> Hidden, remark -> ReadOnly
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleBId}/field-perms/{formId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "secret_cost", mode = "Editable" },
                new { fieldPath = "supplier", mode = "Editable" },
                new { fieldPath = "remark", mode = "ReadOnly" },
                new { fieldPath = "status", mode = "Hidden" },
                new { fieldPath = "items.cost_price", mode = "ReadOnly" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Cache must invalidate immediately!
        var meta2 = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", multiToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("fieldPermissions");
        meta2.TryGetProperty("secret_cost", out _).Should().BeFalse(); // now Editable
        meta2.GetProperty("remark").GetString().Should().Be("ReadOnly");
        meta2.GetProperty("status").GetString().Should().Be("Hidden");

        var get2 = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{recordId}", multiToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        get2.GetProperty("remark").GetString().Should().Be("机密备注");
        get2.TryGetProperty("status", out _).Should().BeFalse(); // now Hidden & stripped!
    }
}
