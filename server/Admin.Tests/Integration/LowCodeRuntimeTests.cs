using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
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

public sealed class LowCodeRuntimeTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededRuntimeAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededRuntimeAppFactory()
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
            req.Content = JsonContent.Create(body, options: JsonOptions);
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
          },
          {
            "id": "f6", "code": "remark", "label": "备注", "widget": "textarea",
            "dataType": "string", "length": 200,
            "list": { "show": false, "search": false, "sortable": false }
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

        foreach (var (label, value, status, sort) in new[]
        {
            ("草稿", "draft", 1, 1),
            ("已审核", "approved", 1, 2),
            ("已作废", "archived", 0, 3)
        })
        {
            var itemRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/dicts/items", token, new
            {
                dictTypeId = typeId,
                label,
                value,
                sort,
                status
            }));
            itemRes.StatusCode.Should().Be(HttpStatusCode.OK, await itemRes.Content.ReadAsStringAsync());
        }
    }

    private static async Task<string> CreateAndPublishPurchaseOrderAsync(HttpClient client, string token)
    {
        var createFormRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/forms", token, new
        {
            code = "purchase_order",
            name = "采购单",
            designJson = BuildPurchaseOrderDesignJson(),
            schemaJson = """{"type":"object"}""",
            listJson = """{"columns":[{"code":"order_no","search":true,"sortable":true},{"code":"supplier","search":true,"sortable":false},{"code":"order_date","search":false,"sortable":true},{"code":"total_amount","search":false,"sortable":true},{"code":"status","search":true,"sortable":false}]}"""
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
    public async Task PurchaseOrderRuntime_CrudQueryUpdateRollbackDeleteAndDiffLog_ShouldWorkEndToEnd()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        await SeedPurchaseOrderDictAsync(client, adminToken);
        await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        // 1. Verify menu + 5 dynamic permission codes in /auth/me
        var meRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", adminToken));
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var mePerms = (await meRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        mePerms.Should().Contain(
        [
            "lc:purchase_order:view",
            "lc:purchase_order:add",
            "lc:purchase_order:edit",
            "lc:purchase_order:delete",
            "lc:purchase_order:print"
        ]);

        // 2. Verify GET /meta
        var metaRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", adminToken));
        metaRes.StatusCode.Should().Be(HttpStatusCode.OK, await metaRes.Content.ReadAsStringAsync());
        var metaData = (await metaRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        metaData.GetProperty("code").GetString().Should().Be("purchase_order");
        metaData.GetProperty("version").GetInt32().Should().Be(1);
        metaData.GetProperty("tables").GetArrayLength().Should().Be(2);
        metaData.GetProperty("fieldPermissions").ValueKind.Should().Be(JsonValueKind.Object);

        // 3. Create 2 master-detail records
        var create1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-2026-001",
            supplier = "华东科技",
            order_date = "2026-11-30",
            total_amount = 350.50m,
            status = "draft",
            remark = "首批采购",
            items = new object[]
            {
                new { item_name = "显示器", qty = 1, unit_price = 250.50m, amount = 250.50m },
                new { item_name = "键盘", qty = 2, unit_price = 50.00m, amount = 100.00m }
            }
        }));
        create1Res.StatusCode.Should().Be(HttpStatusCode.OK, await create1Res.Content.ReadAsStringAsync());
        var id1 = (await create1Res.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;
        id1.Should().NotBeNullOrWhiteSpace();

        var create2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-2026-002",
            supplier = "北方供应链",
            order_date = "2026-12-01",
            total_amount = 900.00m,
            status = "approved",
            items = new object[]
            {
                new { item_name = "服务器", qty = 1, unit_price = 900.00m, amount = 900.00m }
            }
        }));
        create2Res.StatusCode.Should().Be(HttpStatusCode.OK, await create2Res.Content.ReadAsStringAsync());
        var id2 = (await create2Res.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // 4. Query /page with searchable filter + sortable sort
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            filters = new Dictionary<string, object> { ["status"] = "approved", ["supplier"] = "北方" },
            sortBy = "total_amount",
            sortDesc = true
        }));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK, await pageRes.Content.ReadAsStringAsync());
        var pageData = (await pageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        pageData.GetProperty("total").GetInt32().Should().Be(1);
        var pageItem = pageData.GetProperty("items")[0];
        pageItem.GetProperty("id").ValueKind.Should().Be(JsonValueKind.String);
        pageItem.GetProperty("id").GetString().Should().Be(id2);
        pageItem.GetProperty("order_no").GetString().Should().Be("PO-2026-002");

        // Keyword search
        var kwPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            keyword = "华东",
            sortBy = "order_no",
            sortDesc = false
        }));
        kwPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await kwPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);

        // Reject non-searchable filter with 400
        var badFilterRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            filters = new Dictionary<string, object> { ["order_date"] = "2026-11-30" }
        }));
        badFilterRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Reject non-sortable sortBy with 400
        var badSortRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", adminToken, new
        {
            page = 1,
            pageSize = 10,
            sortBy = "supplier",
            sortDesc = false
        }));
        badSortRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 5. GET /{id}
        var get1Res = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{id1}", adminToken));
        get1Res.StatusCode.Should().Be(HttpStatusCode.OK, await get1Res.Content.ReadAsStringAsync());
        var get1Data = (await get1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        get1Data.GetProperty("id").GetString().Should().Be(id1);
        get1Data.GetProperty("orgId").ValueKind.Should().Be(JsonValueKind.String);
        get1Data.GetProperty("order_no").GetString().Should().Be("PO-2026-001");
        get1Data.GetProperty("order_date").GetString().Should().Be("2026-11-30");
        get1Data.GetProperty("total_amount").GetDecimal().Should().Be(350.50m);
        var items1 = get1Data.GetProperty("items").EnumerateArray().ToList();
        items1.Should().HaveCount(2);
        var row1Id = items1[0].GetProperty("id").GetString()!;
        var row2Id = items1[1].GetProperty("id").GetString()!;
        items1[0].GetProperty("mainId").GetString().Should().Be(id1);
        items1[0].GetProperty("item_name").GetString().Should().Be("显示器");

        // 6. PUT /{id}: update row 1, delete row 2 (omitted), add row 3 (no id)
        var putRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/purchase_order/{id1}", adminToken, new
        {
            order_no = "PO-2026-001",
            supplier = "华东科技-更新",
            order_date = "2026-11-30",
            total_amount = 651.00m,
            status = "approved",
            remark = "已更新",
            items = new object[]
            {
                new { id = row1Id, item_name = "4K显示器", qty = 2, unit_price = 250.50m, amount = 501.00m },
                new { item_name = "鼠标", qty = 3, unit_price = 50.00m, amount = 150.00m }
            }
        }));
        putRes.StatusCode.Should().Be(HttpStatusCode.OK, await putRes.Content.ReadAsStringAsync());

        var getAfterPut = await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{id1}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var dataAfterPut = getAfterPut.GetProperty("data");
        dataAfterPut.GetProperty("supplier").GetString().Should().Be("华东科技-更新");
        dataAfterPut.GetProperty("status").GetString().Should().Be("approved");
        var updatedItems = dataAfterPut.GetProperty("items").EnumerateArray().ToList();
        updatedItems.Should().HaveCount(2);
        updatedItems[0].GetProperty("id").GetString().Should().Be(row1Id);
        updatedItems[0].GetProperty("item_name").GetString().Should().Be("4K显示器");
        updatedItems[0].GetProperty("qty").GetInt32().Should().Be(2);
        updatedItems[1].GetProperty("id").GetString().Should().NotBe(row2Id);
        updatedItems[1].GetProperty("item_name").GetString().Should().Be("鼠标");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var row2Deleted = await db.Ado.GetScalarAsync(
                "SELECT is_deleted FROM lc_purchase_order_items WHERE id = @id",
                new SugarParameter("@id", long.Parse(row2Id, CultureInfo.InvariantCulture)));
            Convert.ToInt32(row2Deleted, CultureInfo.InvariantCulture).Should().Be(1);
        }

        // 7. Validation errors: duplicate unique, invalid/inactive dict, decimal scale, string length
        var dupRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-2026-001",
            supplier = "测试",
            items = Array.Empty<object>()
        }));
        dupRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await dupRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("errors").EnumerateArray()
            .Should().Contain(e => e.GetProperty("field").GetString() == "order_no");

        var badDictRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-2026-BAD-DICT",
            supplier = "测试",
            status = "archived", // disabled dict item!
            items = Array.Empty<object>()
        }));
        badDictRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 8. Transaction rollback test (POST): main passes, row 2 fails required -> NEITHER main NOR row 1 written!
        var rollbackPostRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-ROLLBACK-001",
            supplier = "回滚测试供应商",
            total_amount = 100.00m,
            status = "draft",
            items = new object[]
            {
                new { item_name = "有效明细", qty = 1, unit_price = 100.00m, amount = 100.00m },
                new { item_name = "", qty = 1, unit_price = 10.00m, amount = 10.00m }
            }
        }));
        rollbackPostRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var rbPostJson = await rollbackPostRes.Content.ReadFromJsonAsync<JsonElement>();
        rbPostJson.GetProperty("data").GetProperty("errors").EnumerateArray()
            .Should().Contain(e => e.GetProperty("field").GetString() == "items[1].item_name");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var mainCount = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM lc_purchase_order_main WHERE order_no = 'PO-ROLLBACK-001'"), CultureInfo.InvariantCulture);
            mainCount.Should().Be(0);

            var orphanDetailCount = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM lc_purchase_order_items WHERE item_name = '有效明细'"), CultureInfo.InvariantCulture);
            orphanDetailCount.Should().Be(0);
        }

        // 9. Transaction rollback test (PUT): main passes, detail has invalid decimal scale -> main & detail unchanged!
        var rollbackPutRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/purchase_order/{id1}", adminToken, new
        {
            order_no = "PO-2026-001",
            supplier = "不应被修改的供应商",
            total_amount = 999.99m,
            status = "draft",
            items = new object[]
            {
                new { id = row1Id, item_name = "不应被修改的明细", qty = 99, unit_price = 1.234m, amount = 1.00m }
            }
        }));
        rollbackPutRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var verifyIntactRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{id1}", adminToken));
        var intactData = (await verifyIntactRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        intactData.GetProperty("supplier").GetString().Should().Be("华东科技-更新");
        intactData.GetProperty("items").GetArrayLength().Should().Be(2);

        // 10. Batch DELETE soft-deletes main & detail rows
        var delRes = await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            ids = new[] { id1, id2 }
        }));
        delRes.StatusCode.Should().Be(HttpStatusCode.OK, await delRes.Content.ReadAsStringAsync());

        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{id1}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var activeMain = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM lc_purchase_order_main WHERE is_deleted = 0"), CultureInfo.InvariantCulture);
            activeMain.Should().Be(0);

            var activeItems = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM lc_purchase_order_items WHERE is_deleted = 0"), CultureInfo.InvariantCulture);
            activeItems.Should().Be(0);
        }

        // Reusing order_no from soft-deleted record should now succeed
        var reuseRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", adminToken, new
        {
            order_no = "PO-2026-001",
            supplier = "复用单号供应商",
            items = Array.Empty<object>()
        }));
        reuseRes.StatusCode.Should().Be(HttpStatusCode.OK, await reuseRes.Content.ReadAsStringAsync());

        // 11. Verify sys_log_diff entries for Insert, Update, Delete
        await app.DrainLogsAsync();
        var diffPageRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/logs/diff?tableName=lc_purchase_order_main&page=1&pageSize=20",
            adminToken));
        diffPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var diffItems = (await diffPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();

        diffItems.Should().Contain(x =>
            x.GetProperty("diffType").GetString() == "Insert"
            && x.GetProperty("primaryKey").GetString() == id1
            && x.GetProperty("afterJson").GetString()!.Contains("PO-2026-001"));

        diffItems.Should().Contain(x =>
            x.GetProperty("diffType").GetString() == "Update"
            && x.GetProperty("primaryKey").GetString() == id1
            && x.GetProperty("beforeJson").GetString()!.Contains("华东科技")
            && x.GetProperty("afterJson").GetString()!.Contains("华东科技-更新"));

        diffItems.Should().Contain(x =>
            x.GetProperty("diffType").GetString() == "Delete"
            && x.GetProperty("primaryKey").GetString() == id1);
    }

    [Fact]
    public async Task PurchaseOrderRuntime_ShouldEnforceDynamicPermissionsCrossTenantIsolationAndDataScope()
    {
        using var app = new SeededRuntimeAppFactory();
        var client = app.CreateClient();

        var defaultAdminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        await SeedPurchaseOrderDictAsync(client, defaultAdminToken);
        await CreateAndPublishPurchaseOrderAsync(client, defaultAdminToken);

        // Setup users & roles for permission and DataScope tests in default tenant
        long org1Id, org2Id;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);

                var org1 = new SysOrg
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    ParentId = rootOrg.Id,
                    Name = "采购一部",
                    Code = "PO_DEPT_1",
                    Type = 2,
                    Sort = 1,
                    TreePath = $"{rootOrg.TreePath}",
                    Status = 1
                };
                org1.TreePath = $"{rootOrg.TreePath}{org1.Id}/";

                var org2 = new SysOrg
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    ParentId = rootOrg.Id,
                    Name = "采购二部",
                    Code = "PO_DEPT_2",
                    Type = 2,
                    Sort = 2,
                    TreePath = $"{rootOrg.TreePath}",
                    Status = 1
                };
                org2.TreePath = $"{rootOrg.TreePath}{org2.Id}/";

                await db.Insertable(new[] { org1, org2 }).ExecuteCommandAsync();
                org1Id = org1.Id;
                org2Id = org2.Id;

                var viewMenu = await db.Queryable<SysMenu>()
                    .FirstAsync(m => m.PermissionCode == "lc:purchase_order:view" && !m.IsDeleted);
                var addMenu = await db.Queryable<SysMenu>()
                    .FirstAsync(m => m.PermissionCode == "lc:purchase_order:add" && !m.IsDeleted);
                var editMenu = await db.Queryable<SysMenu>()
                    .FirstAsync(m => m.PermissionCode == "lc:purchase_order:edit" && !m.IsDeleted);
                var delMenu = await db.Queryable<SysMenu>()
                    .FirstAsync(m => m.PermissionCode == "lc:purchase_order:delete" && !m.IsDeleted);

                // Role 1: view-only + Self scope
                var roleViewSelf = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "采购查看(仅本人)",
                    Code = "po_view_self",
                    DataScope = DataScopeType.Self,
                    Status = 1
                };

                // Role 2: full CRUD + Self scope
                var roleCrudSelf = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "采购经办(仅本人)",
                    Code = "po_crud_self",
                    DataScope = DataScopeType.Self,
                    Status = 1
                };

                // Role 3: full CRUD + Org scope
                var roleCrudOrg = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    Name = "采购主管(本部门)",
                    Code = "po_crud_org",
                    DataScope = DataScopeType.Org,
                    Status = 1
                };

                await db.Insertable(new[] { roleViewSelf, roleCrudSelf, roleCrudOrg }).ExecuteCommandAsync();

                var roleMenus = new List<SysRoleMenu>
                {
                    new() { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, RoleId = roleViewSelf.Id, MenuId = viewMenu.Id }
                };
                foreach (var role in new[] { roleCrudSelf, roleCrudOrg })
                {
                    foreach (var menu in new[] { viewMenu, addMenu, editMenu, delMenu })
                    {
                        roleMenus.Add(new SysRoleMenu
                        {
                            Id = SnowFlakeSingle.Instance.NextId(),
                            TenantId = defaultTenant.Id,
                            RoleId = role.Id,
                            MenuId = menu.Id
                        });
                    }
                }
                await db.Insertable(roleMenus).ExecuteCommandAsync();

                var noPermUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = org1Id,
                    Account = "no_perm_buyer",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "无权限用户",
                    Status = 1
                };
                var viewOnlyUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = org1Id,
                    Account = "view_buyer",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "只读采购员",
                    Status = 1
                };
                var org1SelfUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = org1Id,
                    Account = "org1_self",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "一部本人",
                    Status = 1
                };
                var org1MgrUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = org1Id,
                    Account = "org1_mgr",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "一部主管",
                    Status = 1
                };
                var org2SelfUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = org2Id,
                    Account = "org2_self",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "二部本人",
                    Status = 1
                };

                await db.Insertable(new[] { noPermUser, viewOnlyUser, org1SelfUser, org1MgrUser, org2SelfUser }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = viewOnlyUser.Id, RoleId = roleViewSelf.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = org1SelfUser.Id, RoleId = roleCrudSelf.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = org1MgrUser.Id, RoleId = roleCrudOrg.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defaultTenant.Id, UserId = org2SelfUser.Id, RoleId = roleCrudSelf.Id }
                }).ExecuteCommandAsync();
            }
        }

        // 1. Dynamic permissions: no-perm user gets 403 with code=403
        var noPermToken = await LoginAndGetTokenAsync(client, "default", "no_perm_buyer", "Admin@123");
        var forbidMeta = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", noPermToken));
        forbidMeta.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await forbidMeta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetInt32().Should().Be(403);

        var forbidCreate = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", noPermToken, new
        {
            order_no = "PO-NO-PERM",
            supplier = "X"
        }));
        forbidCreate.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // View-only user can call meta & page, gets 403 on add/edit/delete
        var viewToken = await LoginAndGetTokenAsync(client, "default", "view_buyer", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", viewToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", viewToken, new { page = 1, pageSize = 10 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", viewToken, new { order_no = "PO-V", supplier = "X" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/lowcode/purchase_order/1", viewToken, new { order_no = "PO-V", supplier = "X" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lowcode/purchase_order", viewToken, new { ids = new[] { 1L } })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. DataScope enforcement: Self vs Org
        var org1SelfToken = await LoginAndGetTokenAsync(client, "default", "org1_self", "Admin@123");
        var org1MgrToken = await LoginAndGetTokenAsync(client, "default", "org1_mgr", "Admin@123");
        var org2SelfToken = await LoginAndGetTokenAsync(client, "default", "org2_self", "Admin@123");

        var r1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", org1SelfToken, new
        {
            order_no = "PO-ORG1-SELF",
            supplier = "一部员工供应商",
            items = new[] { new { item_name = "物料A", qty = 1 } }
        }));
        r1.StatusCode.Should().Be(HttpStatusCode.OK);
        var idOrg1Self = (await r1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var r2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", org1MgrToken, new
        {
            order_no = "PO-ORG1-MGR",
            supplier = "一部主管供应商",
            items = new[] { new { item_name = "物料B", qty = 2 } }
        }));
        r2.StatusCode.Should().Be(HttpStatusCode.OK);
        var idOrg1Mgr = (await r2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var r3 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order", org2SelfToken, new
        {
            order_no = "PO-ORG2-SELF",
            supplier = "二部员工供应商",
            items = new[] { new { item_name = "物料C", qty = 3 } }
        }));
        r3.StatusCode.Should().Be(HttpStatusCode.OK);
        var idOrg2Self = (await r3.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // org1Self (Self scope) sees ONLY idOrg1Self
        var pSelf = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", org1SelfToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>();
        pSelf.GetProperty("data").GetProperty("total").GetInt32().Should().Be(1);
        pSelf.GetProperty("data").GetProperty("items")[0].GetProperty("id").GetString().Should().Be(idOrg1Self);

        // org1Self cannot GET / PUT / DELETE org1Mgr's record
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{idOrg1Mgr}", org1SelfToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lowcode/purchase_order/{idOrg1Mgr}", org1SelfToken, new
        {
            order_no = "PO-ORG1-MGR",
            supplier = "越权修改"
        }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Delete, "/api/v1/lowcode/purchase_order", org1SelfToken, new
        {
            ids = new[] { idOrg1Mgr }
        }))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // org1Mgr (Org scope) sees BOTH org1Self and org1Mgr, does NOT see org2Self
        var pOrg = await (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lowcode/purchase_order/page", org1MgrToken, new { page = 1, pageSize = 20 })))
            .Content.ReadFromJsonAsync<JsonElement>();
        pOrg.GetProperty("data").GetProperty("total").GetInt32().Should().Be(2);
        var orgOrders = pOrg.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("id").GetString()!).ToList();
        orgOrders.Should().BeEquivalentTo([idOrg1Self, idOrg1Mgr]);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{idOrg2Self}", org1MgrToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 3. Cross-tenant isolation: demo tenant cannot see default tenant's form or data
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lowcode/purchase_order/meta", demoAdminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lowcode/purchase_order/{idOrg1Self}", demoAdminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
