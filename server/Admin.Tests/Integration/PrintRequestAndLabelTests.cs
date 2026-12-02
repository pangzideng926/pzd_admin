using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Print;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class PrintRequestAndLabelTests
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
        object? body = null,
        string? traceParent = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrWhiteSpace(traceParent))
        {
            req.Headers.TryAddWithoutValidation("traceparent", traceParent);
        }

        if (body is not null)
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return req;
    }

    private static async Task<string> CreateTemplateAsync(
        HttpClient client,
        string token,
        string code,
        string name,
        string templateType = "Document",
        string[]? requiredFields = null,
        string? fieldsJson = null,
        int status = 1)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", token, new
        {
            code,
            name,
            templateType,
            paperType = "Custom",
            width = 80m,
            height = 50m,
            orientation = "landscape",
            templateJson = """{"panels":[{"index":0,"width":80,"height":50}]}""",
            fieldsJson,
            requiredFields = requiredFields ?? [],
            status
        }));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task PrintTemplate_LabelTypesAndRequiredFields_ShouldPersistNormalizeAndFilter()
    {
        using var app = new SeededPrintAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 1. Create Document template with explicit RequiredFields (including duplicates & whitespace) + FieldsJson required
        var docId = await CreateTemplateAsync(
            client,
            adminToken,
            code: "doc_po_req",
            name: "采购单必填模板",
            templateType: "Document",
            requiredFields: [" order_no ", "supplier", "order_no", " "],
            fieldsJson: """{"mainFields":[{"field":"order_no","text":"单号","required":true},{"field":"buyer","text":"采购员","required":true}]}""");

        // 2. Create UnitLabel & LotLabel templates
        var unitId = await CreateTemplateAsync(
            client,
            adminToken,
            code: "unit_label_80x50",
            name: "单品码标签",
            templateType: "UnitLabel",
            requiredFields: ["barcode_no", "material_code"]);

        var lotId = await CreateTemplateAsync(
            client,
            adminToken,
            code: "lot_label_80x50",
            name: "批号码标签",
            templateType: "LotLabel",
            requiredFields: ["lot_no", "qty"]);

        // Verify persisted TemplateType & deduplicated RequiredFields
        var getUnitRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/print/templates/{unitId}", adminToken));
        getUnitRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var unitData = (await getUnitRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        unitData.GetProperty("templateType").GetString().Should().Be("UnitLabel");
        unitData.GetProperty("requiredFields").EnumerateArray().Select(x => x.GetString()!).Should().Equal("barcode_no", "material_code");

        var getDocByCodeRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates/code/doc_po_req", adminToken));
        getDocByCodeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var docData = (await getDocByCodeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        docData.GetProperty("templateType").GetString().Should().Be("Document");
        docData.GetProperty("requiredFields").EnumerateArray().Select(x => x.GetString()!)
            .Should().Equal("order_no", "supplier", "buyer");

        // 3. Update LotLabel -> ContainerLabel and modify RequiredFields
        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/print/templates/{lotId}", adminToken, new
        {
            code = "lot_label_80x50",
            name = "容器标签改版",
            templateType = "ContainerLabel",
            paperType = "Custom",
            width = 100m,
            height = 60m,
            orientation = "landscape",
            templateJson = """{"panels":[{"index":0,"width":100,"height":60}]}""",
            requiredFields = new[] { "container_no", " container_no ", "warehouse_code" },
            status = 1
        }));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK, await updateRes.Content.ReadAsStringAsync());
        var updatedData = (await updateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        updatedData.GetProperty("templateType").GetString().Should().Be("ContainerLabel");
        updatedData.GetProperty("requiredFields").EnumerateArray().Select(x => x.GetString()!)
            .Should().Equal("container_no", "warehouse_code");

        // 4. Filter paged templates by TemplateType
        var filterRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/templates?templateType=UnitLabel", adminToken));
        filterRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var filterItems = (await filterRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        filterItems.Should().ContainSingle(x => x.GetProperty("id").GetString() == unitId);

        // 5. Invalid TemplateType rejected with 400
        var invalidRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/templates", adminToken, new
        {
            code = "bad_type",
            name = "非法类型",
            templateType = "UnknownLabel",
            paperType = "A4",
            width = 210m,
            height = 297m,
            orientation = "portrait",
            templateJson = "{}",
            status = 1
        }));
        invalidRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        docId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task PrintRequest_IdempotencyMissingRequiredFieldsReprintAndTraceId_ShouldWork()
    {
        using var app = new SeededPrintAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        await CreateTemplateAsync(
            client,
            adminToken,
            code: "unit_lbl",
            name: "单品码标签",
            templateType: "UnitLabel",
            requiredFields: ["barcode_no", "material_code"],
            fieldsJson: """{"mainFields":[{"field":"lot_no","text":"批次号","required":true}]}""");

        await CreateTemplateAsync(
            client,
            demoToken,
            code: "unit_lbl",
            name: "演示租户单品码标签",
            templateType: "UnitLabel",
            requiredFields: ["barcode_no"]);

        // 1. Missing required fields (missing key, whitespace, null) -> 422 and 0 rows written
        var missingReqId = "req-missing-001";
        var missingRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", adminToken, new
        {
            requestId = missingReqId,
            templateCode = "unit_lbl",
            bizType = "barcode",
            bizIds = new[] { "BAR-001" },
            copies = 1,
            terminal = "Browser",
            records = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["barcode_no"] = "   ",
                    ["lot_no"] = null
                }
            }
        }));
        missingRes.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await missingRes.Content.ReadAsStringAsync());
        var missingJson = await missingRes.Content.ReadFromJsonAsync<JsonElement>();
        missingJson.GetProperty("code").GetInt32().Should().Be(422);
        var missingMsg = missingJson.GetProperty("message").GetString()!;
        missingMsg.Should().Contain("barcode_no").And.Contain("material_code").And.Contain("lot_no");
        var missingFields = missingJson.GetProperty("data").GetProperty("missingFields")
            .EnumerateArray().Select(x => x.GetString()!).ToList();
        missingFields.Should().Equal("barcode_no", "material_code", "lot_no");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<PrintRequest>().CountAsync(x => x.RequestId == missingReqId)).Should().Be(0);
            }
        }

        // 2. Submit valid print request with explicit traceparent -> writes 1 row, duplicated == false
        var reqId = "req-idem-001";
        const string expectedTraceId = "0af7651916cd43dd8448eb211c80319c";
        var firstRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/print/requests",
            adminToken,
            new
            {
                requestId = reqId,
                templateCode = "unit_lbl",
                bizType = "barcode",
                bizIds = new[] { "BAR-001", "BAR-002" },
                copies = 2,
                terminal = "Browser",
                printer = "Brother-QL800",
                isReprint = false,
                records = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["barcode_no"] = "BAR-001",
                        ["material_code"] = "MAT-01",
                        ["lot_no"] = "LOT-202611"
                    },
                    new Dictionary<string, object?>
                    {
                        ["barcode_no"] = "BAR-002",
                        ["material_code"] = "MAT-01",
                        ["lot_no"] = "LOT-202611"
                    }
                }
            },
            traceParent: $"00-{expectedTraceId}-b7ad6b7169203331-01"));
        firstRes.StatusCode.Should().Be(HttpStatusCode.OK, await firstRes.Content.ReadAsStringAsync());
        var firstData = (await firstRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var firstId = firstData.GetProperty("id").GetString()!;
        firstData.GetProperty("requestId").GetString().Should().Be(reqId);
        firstData.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        firstData.GetProperty("status").GetString().Should().Be("Submitted");
        firstData.GetProperty("copies").GetInt32().Should().Be(2);
        firstData.GetProperty("terminal").GetString().Should().Be("Browser");
        firstData.GetProperty("printer").GetString().Should().Be("Brother-QL800");
        firstData.GetProperty("isReprint").GetBoolean().Should().BeFalse();
        firstData.GetProperty("traceId").GetString().Should().Be(expectedTraceId);
        firstData.GetProperty("submittedByName").GetString().Should().Be("默认租户管理员");
        firstData.GetProperty("bizIds").EnumerateArray().Select(x => x.GetString()!).Should().Equal("BAR-001", "BAR-002");

        // 3. Duplicate submission with same RequestId -> returns first result with duplicated == true, still only 1 DB row
        var secondRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", adminToken, new
        {
            requestId = reqId,
            templateCode = "unit_lbl",
            bizType = "barcode",
            bizIds = new[] { "BAR-999" },
            copies = 9,
            terminal = "Pda",
            isReprint = true
        }));
        secondRes.StatusCode.Should().Be(HttpStatusCode.OK, await secondRes.Content.ReadAsStringAsync());
        var secondData = (await secondRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        secondData.GetProperty("id").GetString().Should().Be(firstId);
        secondData.GetProperty("duplicated").GetBoolean().Should().BeTrue();
        secondData.GetProperty("copies").GetInt32().Should().Be(2);
        secondData.GetProperty("terminal").GetString().Should().Be("Browser");
        secondData.GetProperty("isReprint").GetBoolean().Should().BeFalse();
        secondData.GetProperty("traceId").GetString().Should().Be(expectedTraceId);

        // 4. Same RequestId in demo tenant is isolated and succeeds as new (duplicated == false)
        var demoRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", demoToken, new
        {
            requestId = reqId,
            templateCode = "unit_lbl",
            bizType = "barcode",
            bizIds = new[] { "DEMO-BAR-1" },
            copies = 1,
            terminal = "Pda"
        }));
        demoRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var demoData = (await demoRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        demoData.GetProperty("duplicated").GetBoolean().Should().BeFalse();
        demoData.GetProperty("id").GetString().Should().NotBe(firstId);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var rows = await db.Queryable<PrintRequest>()
                    .Where(x => x.RequestId == reqId)
                    .ToListAsync();
                rows.Should().HaveCount(2);
                rows.Select(x => x.TenantId).Distinct().Should().HaveCount(2);
            }
        }

        // 5. Reprint request records IsReprint=true + TraceId, without mutating business table
        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new
        {
            draftJson = """
            {
              "basic": { "code": "po_print_check", "name": "打印测试采购单", "layout": "single", "audit": "none", "openMode": "tab" },
              "header": {
                "columns": 2,
                "fields": [
                  { "code": "order_no", "label": "单号", "control": "input", "dataType": "string", "length": 32, "required": true }
                ]
              },
              "details": [],
              "menu": { "parentId": "0", "sort": 1, "client": "All" }
            }
            """
        }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var pageId = (await createPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;
        (await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var createDocRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/po_print_check", adminToken, new
        {
            order_no = "PO-REPRINT-01"
        }));
        createDocRes.StatusCode.Should().Be(HttpStatusCode.OK, await createDocRes.Content.ReadAsStringAsync());
        var docRecordId = (await createDocRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var getBeforeRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_print_check/{docRecordId}", adminToken));
        getBeforeRes.StatusCode.Should().Be(HttpStatusCode.OK, await getBeforeRes.Content.ReadAsStringAsync());
        var beforeSnapshot = (await getBeforeRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetRawText();

        var reprintRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", adminToken, new
        {
            requestId = "req-reprint-001",
            templateCode = "unit_lbl",
            bizType = "po_print_check",
            bizIds = new[] { docRecordId },
            copies = 1,
            terminal = "Pda",
            printer = "Zebra-ZD421",
            isReprint = true
        }));
        reprintRes.StatusCode.Should().Be(HttpStatusCode.OK, await reprintRes.Content.ReadAsStringAsync());
        var reprintData = (await reprintRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        reprintData.GetProperty("isReprint").GetBoolean().Should().BeTrue();
        reprintData.GetProperty("terminal").GetString().Should().Be("Pda");
        reprintData.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();

        var getAfterRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/po_print_check/{docRecordId}", adminToken));
        getAfterRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterSnapshot = (await getAfterRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetRawText();
        afterSnapshot.Should().Be(beforeSnapshot);

        // Verify OpLog recorded 提交打印请求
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
                opActions.Should().Contain("提交打印请求");
            }
        }
    }

    [Fact]
    public async Task PrintRequest_QueryFiltersStatusUpdateSummaryAndMenuPermissions_ShouldWork()
    {
        using var app = new SeededPrintAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 1. Verify /print/requests menu & permission seeded and granted to tenants
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var reqMenu = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode == "print:request:select")
                    .FirstAsync();
                reqMenu.Should().NotBeNull();
                reqMenu.Title.Should().Be("打印记录");
                reqMenu.Path.Should().Be("/print/requests");
                reqMenu.Component.Should().Be("print/requests");

                var tenants = await db.Queryable<SysTenant>().Where(t => !t.IsDeleted).ToListAsync();
                foreach (var tenant in tenants)
                {
                    var hasGrant = await db.Queryable<SysTenantMenu>()
                        .AnyAsync(tm => tm.TenantId == tenant.Id && tm.MenuId == reqMenu.Id && !tm.IsDeleted);
                    hasGrant.Should().BeTrue();
                }

                // Seed a user without print:request:select permission
                var defaultTenant = tenants.Single(t => t.Code == "default");
                var rootOrg = await db.Queryable<SysOrg>()
                    .Where(o => o.TenantId == defaultTenant.Id && o.ParentId == 0)
                    .FirstAsync();
                await db.Insertable(new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "operator_no_req_perm",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "操作员A",
                    Status = 1
                }).ExecuteCommandAsync();
            }
        }

        var operatorToken = await LoginAndGetTokenAsync(client, "default", "operator_no_req_perm", "Admin@123");

        // Create enabled lot label template
        await CreateTemplateAsync(
            client,
            adminToken,
            code: "lot_lbl",
            name: "批号码标签",
            templateType: "LotLabel");

        // Unauthenticated -> 401
        (await client.GetAsync("/api/v1/print/requests")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync("/api/v1/print/requests/summary?bizType=barcode&bizIds=B1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // User without print:request:select gets 403 on GET /api/v1/print/requests, but can POST/PUT/summary
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/print/requests", operatorToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Submit 3 requests for summary & filter testing
        var r1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", adminToken, new
        {
            requestId = "req-sum-1",
            templateCode = "lot_lbl",
            bizType = "barcode",
            bizIds = new[] { "B1", "B2" },
            copies = 1,
            terminal = "Browser",
            printer = "P-A",
            isReprint = false
        }));
        r1Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var r1Id = (await r1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var r2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", operatorToken, new
        {
            requestId = "req-sum-2",
            templateCode = "lot_lbl",
            bizType = "barcode",
            bizIds = new[] { "B1" },
            copies = 2,
            terminal = "Pda",
            printer = "P-B",
            isReprint = true
        }));
        r2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var r2Id = (await r2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var r3Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/print/requests", adminToken, new
        {
            requestId = "req-sum-3",
            templateCode = "lot_lbl",
            bizType = "barcode",
            bizIds = new[] { "B1", "B2" },
            copies = 1,
            terminal = "Service",
            isReprint = false
        }));
        r3Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var r3Id = (await r3Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // Update statuses: r1 -> Printed, r3 -> Failed
        var markPrintedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/print/requests/{r1Id}/status", operatorToken, new
        {
            status = "Printed"
        }));
        markPrintedRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await markPrintedRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("status").GetString().Should().Be("Printed");

        var markFailedRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/print/requests/{r3Id}/status", adminToken, new
        {
            status = "Failed",
            errorMessage = "打印机脱机"
        }));
        markFailedRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var failedData = (await markFailedRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        failedData.GetProperty("status").GetString().Should().Be("Failed");
        failedData.GetProperty("errorMessage").GetString().Should().Be("打印机脱机");

        // Verify GET /summary with comma-separated & repeated bizIds (excludes Failed r3)
        var summaryCommaRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/print/requests/summary?bizType=barcode&bizIds=B1,B2,B3",
            operatorToken));
        summaryCommaRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var summaryComma = (await summaryCommaRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").EnumerateArray().ToList();
        summaryComma.Should().HaveCount(3);
        summaryComma.Single(x => x.GetProperty("bizId").GetString() == "B1").GetProperty("printCount").GetInt32().Should().Be(2);
        summaryComma.Single(x => x.GetProperty("bizId").GetString() == "B1").GetProperty("lastPrintedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        summaryComma.Single(x => x.GetProperty("bizId").GetString() == "B2").GetProperty("printCount").GetInt32().Should().Be(1);
        summaryComma.Single(x => x.GetProperty("bizId").GetString() == "B3").GetProperty("printCount").GetInt32().Should().Be(0);
        summaryComma.Single(x => x.GetProperty("bizId").GetString() == "B3").GetProperty("lastPrintedAt").ValueKind.Should().Be(JsonValueKind.Null);

        var summaryRepeatedRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/print/requests/summary?bizType=barcode&bizIds=B1&bizIds=B2",
            adminToken));
        summaryRepeatedRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var summaryRepeated = (await summaryRepeatedRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").EnumerateArray().ToList();
        summaryRepeated.Single(x => x.GetProperty("bizId").GetString() == "B1").GetProperty("printCount").GetInt32().Should().Be(2);
        summaryRepeated.Single(x => x.GetProperty("bizId").GetString() == "B2").GetProperty("printCount").GetInt32().Should().Be(1);

        // Verify GET /api/v1/print/requests filters
        var filterReprintRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/print/requests?isReprint=true&bizType=barcode&bizId=B1",
            adminToken));
        filterReprintRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var reprintItems = (await filterReprintRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        reprintItems.Should().ContainSingle(x => x.GetProperty("id").GetString() == r2Id);
        reprintItems[0].GetProperty("submittedByName").GetString().Should().Be("操作员A");

        var filterFailedRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/print/requests?status=Failed&keyword=req-sum-3",
            adminToken));
        filterFailedRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var failedItems = (await filterFailedRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        failedItems.Should().ContainSingle(x => x.GetProperty("id").GetString() == r3Id);
    }

    [Fact]
    public async Task PrintTemplateMigrator_ExistingLegacyTable_ShouldAddMissingColumnsIdempotently()
    {
        var dbName = $"print_mig_{Guid.NewGuid():N}";
        var connStr = $"Data Source={dbName};Mode=Memory;Cache=Shared";
        using var keepAlive = new SqliteConnection(connStr);
        await keepAlive.OpenAsync();

        var db = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = connStr,
            IsAutoCloseConnection = true,
            InitKeyType = InitKeyType.Attribute
        });

        // Create legacy print_template table WITHOUT template_type and required_fields_json
        await db.Ado.ExecuteCommandAsync("""
            CREATE TABLE "print_template" (
                "id" INTEGER PRIMARY KEY NOT NULL,
                "tenant_id" INTEGER NOT NULL,
                "created_by" INTEGER NOT NULL,
                "created_at" DATETIME NOT NULL,
                "updated_by" INTEGER NOT NULL,
                "updated_at" DATETIME NOT NULL,
                "is_deleted" INTEGER NOT NULL DEFAULT 0,
                "code" VARCHAR(64) NOT NULL,
                "name" VARCHAR(100) NOT NULL,
                "paper_type" VARCHAR(16) NOT NULL,
                "width" DECIMAL(10, 2) NOT NULL,
                "height" DECIMAL(10, 2) NOT NULL,
                "orientation" VARCHAR(16) NOT NULL,
                "template_json" TEXT NOT NULL,
                "sample_data_json" TEXT NULL,
                "fields_json" TEXT NULL,
                "low_code_form_id" INTEGER NULL,
                "status" INTEGER NOT NULL DEFAULT 1
            );
            """);

        var now = DateTime.UtcNow;
        await db.Ado.ExecuteCommandAsync(
            """
            INSERT INTO "print_template"
                ("id", "tenant_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
                 "code", "name", "paper_type", "width", "height", "orientation", "template_json", "status")
            VALUES
                (1001, 1, 1, @now, 1, @now, 0, 'legacy_tpl', '旧版模板', 'A4', 210, 297, 'portrait', '{}', 1)
            """,
            new SugarParameter("@now", now));

        // First migration adds 2 columns
        var firstAdded = await PrintTemplateMigrator.MigrateAsync(db);
        firstAdded.Should().Be(2);

        var cols = db.DbMaintenance
            .GetColumnInfosByTableName("print_template", false)
            .Select(c => c.DbColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        cols.Should().Contain(["template_type", "required_fields_json"]);

        var migratedRow = await db.Queryable<PrintTemplate>()
            .Where(x => x.Id == 1001)
            .FirstAsync();
        migratedRow.Should().NotBeNull();
        migratedRow.TemplateType.Should().Be(PrintTemplateTypes.Document);
        migratedRow.RequiredFieldsJson.Should().BeNull();

        // Second migration is idempotent (adds 0 columns)
        var secondAdded = await PrintTemplateMigrator.MigrateAsync(db);
        secondAdded.Should().Be(0);

        // Legacy 80x50 barcode label (top=106, height=28) is upgraded idempotently to top=98, height=36 (#63),
        // matching both legacy type="barcode" and seeded type="text" + options.textType="barcode".
        var legacyUnitJson = """
            {"panels":[{"index":0,"width":80,"height":50,"printElements":[
              {"options":{"left":10,"top":68,"height":15},"printElementType":{"type":"text"}},
              {"options":{"left":10,"top":84,"height":14},"printElementType":{"type":"text"}},
              {"options":{"left":10,"top":106,"height":28,"field":"code"},"printElementType":{"type":"barcode"}}
            ]}]}
            """;
        var legacyLotTextBarcodeJson = """
            {"panels":[{"index":0,"width":80,"height":50,"printElements":[
              {"options":{"left":10,"top":70,"width":110,"height":15,"field":"qty"},"printElementType":{"type":"text","title":"数量"}},
              {"options":{"left":10,"top":88,"width":105,"height":16,"field":"produceDate"},"printElementType":{"type":"text","title":"生产日期"}},
              {"options":{"left":10,"top":106,"width":205,"height":28,"field":"code","title":"条码号","textType":"barcode"},"printElementType":{"type":"text","title":"条码号"}}
            ]}]}
            """;
        await db.Insertable(new List<PrintTemplate>
        {
            new()
            {
                Id = 1002,
                TenantId = 1,
                CreatedBy = 1,
                CreatedAt = now,
                UpdatedBy = 1,
                UpdatedAt = now,
                Code = "bc_unit_label",
                Name = "单品码标准标签",
                TemplateType = PrintTemplateTypes.UnitLabel,
                PaperType = "Custom",
                Width = 80m,
                Height = 50m,
                Orientation = "portrait",
                TemplateJson = legacyUnitJson,
                Status = 1
            },
            new()
            {
                Id = 1003,
                TenantId = 1,
                CreatedBy = 1,
                CreatedAt = now,
                UpdatedBy = 1,
                UpdatedAt = now,
                Code = "bc_lot_label",
                Name = "批号码标准标签",
                TemplateType = PrintTemplateTypes.LotLabel,
                PaperType = "Custom",
                Width = 80m,
                Height = 50m,
                Orientation = "portrait",
                TemplateJson = legacyLotTextBarcodeJson,
                Status = 1
            }
        }).ExecuteCommandAsync();

        await PrintTemplateMigrator.MigrateAsync(db);
        var patchedUnit = await db.Queryable<PrintTemplate>().Where(x => x.Id == 1002).FirstAsync();
        patchedUnit!.TemplateJson.Should().Contain("\"top\":98");
        patchedUnit.TemplateJson.Should().Contain("\"height\":36");

        var patchedLot = await db.Queryable<PrintTemplate>().Where(x => x.Id == 1003).FirstAsync();
        patchedLot!.TemplateJson.Should().Contain("\"top\":98");
        patchedLot.TemplateJson.Should().Contain("\"height\":36");
        patchedLot.TemplateJson.Should().Contain("\"top\":84");
        patchedLot.TemplateJson.Should().Contain("\"height\":14");

        var lotBeforeSecondRun = patchedLot.TemplateJson;
        await PrintTemplateMigrator.MigrateAsync(db);
        var lotAfterSecondRun = await db.Queryable<PrintTemplate>().Where(x => x.Id == 1003).FirstAsync();
        lotAfterSecondRun!.TemplateJson.Should().Be(lotBeforeSecondRun);
    }
}
