using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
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

/// <summary>
/// 查询方案、用户列配置、CSV 导出、打印数据组装、列表汇总及页面角色×字段矩阵集成测试。
/// </summary>
public sealed class LowCodeFieldPermAndExportTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededAppFactory()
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
        {
            req.Content = JsonContent.Create(body, options: JsonOptions);
        }
        return req;
    }

    private static PageConfig BuildSalesOrderConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "sales_order",
            Name = "销售订单",
            Layout = "masterDetail",
            Audit = "none",
            OpenMode = "drawer"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig
                {
                    Code = "order_no",
                    Label = "订单编号",
                    DataType = "string",
                    Length = 50,
                    Control = "input",
                    Required = true,
                    Unique = true,
                    List = new FieldListConfig { Show = true, Sortable = true, QuickFilter = true }
                },
                new FieldConfig
                {
                    Code = "customer",
                    Label = "客户名称",
                    DataType = "string",
                    Length = 100,
                    Control = "input",
                    Required = true,
                    List = new FieldListConfig { Show = true, Sortable = true, QuickFilter = true, Condition = true }
                },
                new FieldConfig
                {
                    Code = "total_amount",
                    Label = "订单金额",
                    DataType = "decimal",
                    Precision = 12,
                    Scale = 2,
                    Control = "money",
                    Required = true,
                    List = new FieldListConfig { Show = true, Sortable = true, Condition = true, Summary = "sum" }
                },
                new FieldConfig
                {
                    Code = "cost_amount",
                    Label = "内部成本",
                    DataType = "decimal",
                    Precision = 12,
                    Scale = 2,
                    Control = "money",
                    List = new FieldListConfig { Show = true, Summary = "avg" }
                }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "lines",
                Title = "订单明细",
                AllowAdd = true,
                AllowDelete = true,
                Fields =
                [
                    new FieldConfig { Code = "sku", Label = "商品编码", DataType = "string", Length = 50, Control = "input", Required = true },
                    new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                    new FieldConfig { Code = "unit_cost", Label = "采购底价", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal" }
                ]
            }
        ],
        Actions = new PageActionsConfig
        {
            Builtin = new BuiltinActionsConfig
            {
                Add = true,
                Edit = true,
                Delete = true,
                Export = true,
                Print = true
            }
        },
        Menu = new PageMenuConfig { ParentId = "0", Sort = 20, Client = "All" }
    };

    private static async Task<long> CreateAndPublishAsync(HttpClient client, string token, PageConfig config)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new { config }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var pageIdStr = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var pubRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageIdStr}/publish", token, new
        {
            confirmDestructive = false
        }));
        pubRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubRes.Content.ReadAsStringAsync());
        return long.Parse(pageIdStr, CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task UserSchemesAndColumns_ShouldPersistPerUserAndClearPreviousDefaultInTransaction()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        await CreateAndPublishAsync(client, adminToken, BuildSalesOrderConfig());

        // 创建同租户的另一位用户（拥有 view 权限）验证方案与列配置按用户严格隔离
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);
                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:sales_order:select" && !m.IsDeleted);

                var role = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "销售查看", Code = "so_viewer_pref", DataScope = DataScopeType.All, Status = 1 };
                var user2 = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "so_user2", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "用户二", Status = 1 };
                await db.Insertable(role).ExecuteCommandAsync();
                await db.Insertable(user2).ExecuteCommandAsync();
                await db.Insertable(new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = user2.Id, RoleId = role.Id }).ExecuteCommandAsync();
                await db.Insertable(new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = role.Id, MenuId = viewMenu.Id }).ExecuteCommandAsync();
            }
        }

        var user2Token = await LoginAndGetTokenAsync(client, "default", "so_user2", "Admin@123");

        // 1. 新建方案 1（设为默认）
        var s1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/schemes", adminToken, new
        {
            name = "大额订单",
            queryJson = "{\"conditions\":[{\"field\":\"total_amount\",\"op\":\"gt\",\"value\":1000}]}",
            isDefault = true,
            sort = 1
        }));
        s1Res.StatusCode.Should().Be(HttpStatusCode.OK, await s1Res.Content.ReadAsStringAsync());
        var s1Id = (await s1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 2. 新建方案 2（设为默认 -> 应清除方案 1 的默认标记）
        var s2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/schemes", adminToken, new
        {
            name = "重要客户",
            queryJson = "{\"conditions\":[{\"field\":\"customer\",\"op\":\"contains\",\"value\":\"VIP\"}]}",
            isDefault = true,
            sort = 2
        }));
        s2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var s2Id = (await s2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var listRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/sales_order/schemes", adminToken));
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var schemes = (await listRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        schemes.Should().HaveCount(2);
        schemes.Single(s => s.GetProperty("id").GetString() == s1Id).GetProperty("isDefault").GetBoolean().Should().BeFalse();
        schemes.Single(s => s.GetProperty("id").GetString() == s2Id).GetProperty("isDefault").GetBoolean().Should().BeTrue();

        // 3. 用户 2 看不到用户 1 的方案，也不能修改/删除
        var user2Schemes = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/sales_order/schemes", user2Token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        user2Schemes.Should().BeEmpty();
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/sales_order/schemes/{s1Id}", user2Token)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 4. 更新与删除方案
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/sales_order/schemes/{s1Id}", adminToken, new
        {
            name = "大额订单修订",
            queryJson = "{}",
            isDefault = true,
            sort = 1
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var afterUpdate = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/sales_order/schemes", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        afterUpdate.Single(s => s.GetProperty("id").GetString() == s1Id).GetProperty("isDefault").GetBoolean().Should().BeTrue();
        afterUpdate.Single(s => s.GetProperty("id").GetString() == s2Id).GetProperty("isDefault").GetBoolean().Should().BeFalse();

        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/sales_order/schemes/{s2Id}", adminToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. 列配置 GET / PUT（按用户隔离 + ShowSystemFields + 本页/全部合计个人覆盖）
        var initCols = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/sales_order/columns", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        initCols.GetProperty("showSystemFields").GetBoolean().Should().BeFalse();
        initCols.GetProperty("showPageSummary").ValueKind.Should().Be(JsonValueKind.Null);
        initCols.GetProperty("showTotalSummary").ValueKind.Should().Be(JsonValueKind.Null);

        var putColsRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/lc/sales_order/columns", adminToken, new
        {
            showSystemFields = true,
            showPageSummary = false,
            showTotalSummary = false,
            columns = new object[]
            {
                new { code = "order_no", visible = true, width = 200, pin = (string?)"left" },
                new { code = "customer", visible = true, width = 160, pin = (string?)null },
                new { code = "cost_amount", visible = false, width = 120, pin = (string?)"right" }
            }
        }));
        putColsRes.StatusCode.Should().Be(HttpStatusCode.OK, await putColsRes.Content.ReadAsStringAsync());

        var adminCols = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/sales_order/columns", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        adminCols.GetProperty("showSystemFields").GetBoolean().Should().BeTrue();
        adminCols.GetProperty("showPageSummary").GetBoolean().Should().BeFalse();
        adminCols.GetProperty("showTotalSummary").GetBoolean().Should().BeFalse();
        adminCols.GetProperty("columns").GetArrayLength().Should().Be(3);

        // 重置为 null 表示跟随页面配置默认
        var resetColsRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/lc/sales_order/columns", adminToken, new
        {
            showSystemFields = false,
            showPageSummary = (bool?)null,
            showTotalSummary = (bool?)null,
            columns = Array.Empty<object>()
        }));
        resetColsRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var adminColsReset = (await resetColsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        adminColsReset.GetProperty("showPageSummary").ValueKind.Should().Be(JsonValueKind.Null);
        adminColsReset.GetProperty("showTotalSummary").ValueKind.Should().Be(JsonValueKind.Null);

        var user2Cols = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/sales_order/columns", user2Token)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        user2Cols.GetProperty("showSystemFields").GetBoolean().Should().BeFalse();
        user2Cols.GetProperty("showPageSummary").ValueKind.Should().Be(JsonValueKind.Null);
        user2Cols.GetProperty("showTotalSummary").ValueKind.Should().Be(JsonValueKind.Null);
        user2Cols.GetProperty("columns").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task PageRoleFieldMatrix_ExportCsv_PrintData_AndSummary_ShouldEnforcePermissionsAndFieldVisibility()
    {
        using var app = new SeededAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var pageId = await CreateAndPublishAsync(client, adminToken, BuildSalesOrderConfig());

        // 创建两笔带明细的销售订单（含逗号引号测试 CSV 转义）
        var o1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order", adminToken, new
        {
            order_no = "SO-001",
            customer = "华为,科技有限公司",
            total_amount = 1000.00m,
            cost_amount = 600.00m,
            lines = new[]
            {
                new { sku = "SKU-1", qty = 2, unit_cost = 300.00m }
            }
        }));
        o1Res.StatusCode.Should().Be(HttpStatusCode.OK, await o1Res.Content.ReadAsStringAsync());
        var o1Id = (await o1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var o2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order", adminToken, new
        {
            order_no = "SO-002",
            customer = "普通客户",
            total_amount = 500.00m,
            cost_amount = 300.00m,
            lines = new[]
            {
                new { sku = "SKU-2", qty = 1, unit_cost = 300.00m }
            }
        }));
        o2Res.StatusCode.Should().Be(HttpStatusCode.OK);
        var o2Id = (await o2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 准备两个角色：sales_clerk（仅有 view + print，无 export，且 cost_amount 与 lines.unit_cost 为 Hidden）与 sales_exporter（有 export + view，同样 Hidden）
        long tenantId, clerkRoleId, exporterRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);

                var viewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:sales_order:select" && !m.IsDeleted);
                var exportMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:sales_order:export" && !m.IsDeleted);
                var printMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "lc:sales_order:other" && !m.IsDeleted);

                clerkRoleId = SnowFlakeSingle.Instance.NextId();
                exporterRoleId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new[]
                {
                    new SysRole { Id = clerkRoleId, TenantId = tenantId, Name = "销售文员", Code = "sales_clerk", DataScope = DataScopeType.All, Status = 1 },
                    new SysRole { Id = exporterRoleId, TenantId = tenantId, Name = "销售导出员", Code = "sales_exporter", DataScope = DataScopeType.All, Status = 1 }
                }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = clerkRoleId, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = clerkRoleId, MenuId = printMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = exporterRoleId, MenuId = viewMenu.Id },
                    new SysRoleMenu { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, RoleId = exporterRoleId, MenuId = exportMenu.Id }
                }).ExecuteCommandAsync();

                var clerkUser = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "so_clerk", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "文员", Status = 1 };
                var exporterUser = new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, OrgId = rootOrg.Id, Account = "so_exporter", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"), Name = "导出员", Status = 1 };
                await db.Insertable(new[] { clerkUser, exporterUser }).ExecuteCommandAsync();

                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = clerkUser.Id, RoleId = clerkRoleId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = exporterUser.Id, RoleId = exporterRoleId }
                }).ExecuteCommandAsync();
            }
        }

        // 1. GET /api/v1/lc/pages/{pageId}/field-perms 验证返回租户活跃角色 + 页面字段 + 默认 Editable 矩阵
        var matrixGetRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken));
        matrixGetRes.StatusCode.Should().Be(HttpStatusCode.OK, await matrixGetRes.Content.ReadAsStringAsync());
        var matrixData = (await matrixGetRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        matrixData.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("roleCode").GetString()!)
            .Should().Contain(["sales_clerk", "sales_exporter"]);
        matrixData.GetProperty("matrix").GetProperty(clerkRoleId.ToString(CultureInfo.InvariantCulture))
            .GetProperty("header.cost_amount").GetString().Should().Be("Editable");

        // 2. PUT /api/v1/lc/pages/{pageId}/field-perms 配置两个角色的 Hidden 字段并验证生效与缓存刷新
        var matrixPutRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken, new
        {
            items = new[]
            {
                new { roleId = clerkRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.cost_amount", mode = "Hidden" },
                new { roleId = clerkRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "details.lines.unit_cost", mode = "Hidden" },
                new { roleId = exporterRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "header.cost_amount", mode = "Hidden" },
                new { roleId = exporterRoleId.ToString(CultureInfo.InvariantCulture), fieldPath = "details.lines.unit_cost", mode = "Hidden" }
            }
        }));
        matrixPutRes.StatusCode.Should().Be(HttpStatusCode.OK, await matrixPutRes.Content.ReadAsStringAsync());

        var matrixAfterPut = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/pages/{pageId}/field-perms", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("matrix");
        matrixAfterPut.GetProperty(clerkRoleId.ToString(CultureInfo.InvariantCulture))
            .GetProperty("header.cost_amount").GetString().Should().Be("Hidden");
        matrixAfterPut.GetProperty(clerkRoleId.ToString(CultureInfo.InvariantCulture))
            .GetProperty("details.lines.unit_cost").GetString().Should().Be("Hidden");

        var clerkToken = await LoginAndGetTokenAsync(client, "default", "so_clerk", "Admin@123");
        var exporterToken = await LoginAndGetTokenAsync(client, "default", "so_exporter", "Admin@123");

        // 3. 导出权限检查：无 lc:sales_order:export 返回 403
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/export", clerkToken, new { })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 4. 导出 CSV（含 UTF-8 BOM + 中文列标签 + 剔除 Hidden 字段 cost_amount）
        var exportRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/export", exporterToken, new
        {
            sortBy = "order_no",
            sortDesc = false
        }));
        exportRes.StatusCode.Should().Be(HttpStatusCode.OK, await exportRes.Content.ReadAsStringAsync());
        var bytes = await exportRes.Content.ReadAsByteArrayAsync();
        bytes.Length.Should().BeGreaterThan(3);
        bytes[0].Should().Be(0xEF);
        bytes[1].Should().Be(0xBB);
        bytes[2].Should().Be(0xBF);

        var csvText = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        csvText.Should().Contain("订单编号,客户名称,订单金额");
        csvText.Should().NotContain("内部成本");
        csvText.Should().Contain("\"华为,科技有限公司\"");
        csvText.Should().NotContain("600.00");

        // 5. 打印数据组装：返回 { ...header, lines: [...] } 且剔除 Hidden 主表与明细字段
        var printRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/print-data", clerkToken, new
        {
            ids = new[] { o1Id, o2Id }
        }));
        printRes.StatusCode.Should().Be(HttpStatusCode.OK, await printRes.Content.ReadAsStringAsync());
        var printDocs = (await printRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        printDocs.Should().HaveCount(2);
        printDocs[0].GetProperty("order_no").GetString().Should().Be("SO-001");
        printDocs[0].TryGetProperty("cost_amount", out _).Should().BeFalse();
        var printLines = printDocs[0].GetProperty("lines").EnumerateArray().ToList();
        printLines.Should().ContainSingle();
        printLines[0].GetProperty("sku").GetString().Should().Be("SKU-1");
        printLines[0].TryGetProperty("unit_cost", out _).Should().BeFalse();

        // 无打印权限的导出员调用 print-data 返回 403
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/print-data", exporterToken, new { ids = new[] { o1Id } })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 6. 汇总接口：admin 可见 total_amount(sum=1500) 和 cost_amount(avg=450)；clerk 看不到 Hidden 字段 cost_amount
        var adminSummaryRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/summary", adminToken, new { }));
        adminSummaryRes.StatusCode.Should().Be(HttpStatusCode.OK, await adminSummaryRes.Content.ReadAsStringAsync());
        var adminSummary = (await adminSummaryRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        adminSummary.GetProperty("total_amount").GetDecimal().Should().Be(1500m);
        adminSummary.GetProperty("cost_amount").GetDecimal().Should().Be(450m);

        var clerkSummaryRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/summary", clerkToken, new { }));
        clerkSummaryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var clerkSummary = (await clerkSummaryRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        clerkSummary.GetProperty("total_amount").GetDecimal().Should().Be(1500m);
        clerkSummary.TryGetProperty("cost_amount", out _).Should().BeFalse();

        // 带过滤条件汇总
        var filteredSummaryRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/summary", clerkToken, new
        {
            conditions = new[] { new { field = "customer", op = "eq", value = "普通客户" } }
        }));
        filteredSummaryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await filteredSummaryRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data")
            .GetProperty("total_amount").GetDecimal().Should().Be(500m);

        // 7. POST /api/v1/lc/{code}/page 同步直接返回后端计算的全量 summary（且同样剔除 Hidden 字段）
        var adminPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/page", adminToken, new
        {
            page = 1,
            pageSize = 15
        }));
        adminPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await adminPageRes.Content.ReadAsStringAsync());
        var adminPageSummary = (await adminPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("summary");
        adminPageSummary.GetProperty("total_amount").GetDecimal().Should().Be(1500m);
        adminPageSummary.GetProperty("cost_amount").GetDecimal().Should().Be(450m);

        var clerkPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/page", clerkToken, new
        {
            page = 1,
            pageSize = 15
        }));
        clerkPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var clerkPageSummary = (await clerkPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("summary");
        clerkPageSummary.GetProperty("total_amount").GetDecimal().Should().Be(1500m);
        clerkPageSummary.TryGetProperty("cost_amount", out _).Should().BeFalse();

        // 8. 传入 includeSummary: false 时跳过后端聚合计算，直接返回空 summary
        var skipSummaryPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order/page", adminToken, new
        {
            page = 1,
            pageSize = 15,
            includeSummary = false
        }));
        skipSummaryPageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var skippedSummary = (await skipSummaryPageRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("summary");
        skippedSummary.EnumerateObject().Should().BeEmpty();

        // 9. 页面配置 basic.showTotalSummary = false 时默认不计算 summary，显式传 includeSummary: true 可覆盖计算
        var noTotalSummaryCfg = BuildSalesOrderConfig();
        noTotalSummaryCfg.Basic.Code = "sales_order_nosum";
        noTotalSummaryCfg.Basic.Name = "无默认总计订单";
        noTotalSummaryCfg.Basic.ShowPageSummary = false;
        noTotalSummaryCfg.Basic.ShowTotalSummary = false;
        noTotalSummaryCfg.Header.Fields[0].Unique = false;
        await CreateAndPublishAsync(client, adminToken, noTotalSummaryCfg);

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order_nosum", adminToken, new
        {
            order_no = "NS-001",
            customer = "客户A",
            total_amount = 88.80m,
            lines = new[] { new { sku = "SKU-1", qty = 1, unit_cost = 10m } }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var defaultNoSumRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order_nosum/page", adminToken, new
        {
            page = 1,
            pageSize = 15
        }));
        defaultNoSumRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await defaultNoSumRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("summary").EnumerateObject().Should().BeEmpty();

        var overrideIncludeSumRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/sales_order_nosum/page", adminToken, new
        {
            page = 1,
            pageSize = 15,
            includeSummary = true
        }));
        overrideIncludeSumRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await overrideIncludeSumRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("summary").GetProperty("total_amount").GetDecimal().Should().Be(88.80m);
    }
}
