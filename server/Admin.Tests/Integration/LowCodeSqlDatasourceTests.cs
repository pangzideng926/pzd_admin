using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Datasources;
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

/// <summary>
/// 低代码 SQL 数据源安全校验、超时控制、异常日志及 /api/v1/lc/options 集成测试。
/// </summary>
public sealed class LowCodeSqlDatasourceTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededSqlAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededSqlAppFactory(int? sqlTimeoutSeconds = null)
        {
            Factory = _baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    var dict = new Dictionary<string, string?>
                    {
                        ["Database:SeedOnStartup"] = "true"
                    };
                    if (sqlTimeoutSeconds.HasValue)
                    {
                        dict["Database:SqlDatasourceTimeoutSeconds"] = sqlTimeoutSeconds.Value.ToString();
                    }
                    configBuilder.AddInMemoryCollection(dict);
                });
            });
        }

        public HttpClient CreateClient() => Factory.CreateClient();

        public async Task DrainLogsAsync()
        {
            var queue = Factory.Services.GetRequiredService<IBackgroundLogQueue>();
            var drained = await queue.WaitForDrainAsync(TimeSpan.FromSeconds(5));
            drained.Should().BeTrue("后台日志队列应在超时内完成刷新");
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

    [Fact]
    public async Task DatasourceCrudAndPermissions_ShouldEnforceSuperAdminWriteAndConfigEditorRead()
    {
        using var app = new SeededSqlAppFactory();
        var client = app.CreateClient();

        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");
        var tenantAdminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 创建无 lowcode:page:view 的普通用户
        long tenantId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted);

                var plainRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Name = "普通员工",
                    Code = "plain_staff_ds",
                    Status = 1
                };
                var editorRole = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Name = "页面设计员",
                    Code = "page_designer_ds",
                    Status = 1
                };
                await db.Insertable(new[] { plainRole, editorRole }).ExecuteCommandAsync();

                var pageViewMenu = await db.Queryable<SysMenu>()
                    .FirstAsync(m => m.PermissionCode == "lowcode:page:select" && !m.IsDeleted);
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    RoleId = editorRole.Id,
                    MenuId = pageViewMenu.Id
                }).ExecuteCommandAsync();

                var plainUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "plain_ds_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "无权员工",
                    Status = 1
                };
                var editorUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "editor_ds_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "设计员",
                    Status = 1
                };
                await db.Insertable(new[] { plainUser, editorUser }).ExecuteCommandAsync();
                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = plainUser.Id, RoleId = plainRole.Id },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = editorUser.Id, RoleId = editorRole.Id }
                }).ExecuteCommandAsync();
            }
        }

        var plainToken = await LoginAndGetTokenAsync(client, "default", "plain_ds_user", "Admin@123");
        var editorToken = await LoginAndGetTokenAsync(client, "default", "editor_ds_user", "Admin@123");

        var createBody = new SaveSqlDatasourceRequest
        {
            Code = "active_users",
            Name = "活跃用户查询",
            SqlText = "SELECT id, name, account FROM sys_user WHERE tenant_id = @tenant_id AND is_deleted = 0 AND status = @status",
            Params = ["status"],
            ValueField = "id",
            LabelField = "name",
            MaxRows = 50,
            Description = "查询当前租户启用用户"
        };

        // 非超级管理员（含租户管理员）不可新增/编辑/删除/测试 SQL 数据源
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources", tenantAdminToken, createBody)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources/test", tenantAdminToken, new TestSqlDatasourceRequest
        {
            SqlText = createBody.SqlText,
            Params = createBody.Params,
            ValueField = "id",
            LabelField = "name"
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 超级管理员创建成功
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources", superToken, createBody));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());
        var createdData = (await createRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var dsId = createdData.GetProperty("id").GetString()!;
        createdData.GetProperty("code").GetString().Should().Be("active_users");
        createdData.GetProperty("maxRows").GetInt32().Should().Be(50);

        // 拥有 lowcode:page:view 的配置编辑员可以读取列表与详情；无权用户返回 403
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/datasources/all", plainToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var editorAllRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/lc/datasources/all", editorToken));
        editorAllRes.StatusCode.Should().Be(HttpStatusCode.OK, await editorAllRes.Content.ReadAsStringAsync());
        var allList = (await editorAllRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray().ToList();
        allList.Should().Contain(x => x.GetProperty("code").GetString() == "active_users");

        // 超级管理员测试未保存与已保存数据源
        var testSavedRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/datasources/{dsId}/test", superToken, new TestSavedSqlDatasourceRequest
        {
            Page = 1,
            PageSize = 10,
            Params = new Dictionary<string, JsonElement>
            {
                ["status"] = JsonDocument.Parse("1").RootElement
            }
        }));
        testSavedRes.StatusCode.Should().Be(HttpStatusCode.OK, await testSavedRes.Content.ReadAsStringAsync());
        var testItems = (await testSavedRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        testItems.Should().NotBeEmpty();

        // 租户管理员不可更新或删除
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/datasources/{dsId}", tenantAdminToken, createBody)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/datasources/{dsId}", tenantAdminToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 超级管理员更新与删除
        createBody.Name = "活跃用户列表V2";
        var updateRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/lc/datasources/{dsId}", superToken, createBody));
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await updateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("name").GetString().Should().Be("活跃用户列表V2");

        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/lc/datasources/{dsId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/lc/datasources/{dsId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("SELECT 1; DROP TABLE sys_user", new string[0])]
    [InlineData("SELECT id, name FROM sys_user WHERE tenant_id = @tenant_id -- 注释", new string[0])]
    [InlineData("SELECT id, name FROM sys_user WHERE tenant_id = @tenant_id /* 块注释 */", new string[0])]
    [InlineData("DELETE FROM sys_user WHERE tenant_id = @tenant_id", new string[0])]
    [InlineData("UPDATE sys_user SET name = 'x' WHERE tenant_id = @tenant_id", new string[0])]
    [InlineData("INSERT INTO sys_user(id) VALUES (1)", new string[0])]
    [InlineData("PRAGMA table_info('sys_user')", new string[0])]
    [InlineData("ATTACH DATABASE 'x.db' AS x", new string[0])]
    [InlineData("SELECT id, name FROM sys_user WHERE is_deleted = 0", new string[0])] // 缺少 @tenant_id
    [InlineData("SELECT id, name FROM sys_user WHERE tenant_id = @tenant_id AND status = @undeclared_p", new string[0])] // 未声明参数
    public async Task SqlValidator_ShouldRejectUnsafeSqlAndAcceptKeywordInsideStringLiteral(string sqlText, string[] declaredParams)
    {
        using var app = new SeededSqlAppFactory();
        var client = app.CreateClient();
        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");

        var badRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources", superToken, new SaveSqlDatasourceRequest
        {
            Code = $"bad_{Guid.NewGuid():N}"[..16],
            Name = "非法SQL测试",
            SqlText = sqlText,
            Params = [.. declaredParams],
            ValueField = "id",
            LabelField = "name"
        }));
        badRes.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"SQL 应被拦截: {sqlText}");
    }

    [Fact]
    public async Task SqlValidator_ShouldAllowForbiddenWordsInsideSingleQuotedStringLiteralsAndWithCte()
    {
        using var app = new SeededSqlAppFactory();
        var client = app.CreateClient();
        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");

        var okRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources", superToken, new SaveSqlDatasourceRequest
        {
            Code = "cte_literal_ds",
            Name = "CTE与字面量测试",
            SqlText = "WITH u AS (SELECT id, name, account FROM sys_user WHERE tenant_id = @tenant_id AND is_deleted = 0 AND account <> 'DROP DELETE UPDATE') SELECT id, name FROM u WHERE (@keyword = '' OR name LIKE '%' || @keyword || '%')",
            Params = [],
            ValueField = "id",
            LabelField = "name",
            MaxRows = 100
        }));
        okRes.StatusCode.Should().Be(HttpStatusCode.OK, await okRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RuntimeOptionsSql_ShouldInjectSystemParamsRejectInvalidParamsEnforceTenantAndMaxRows()
    {
        using var app = new SeededSqlAppFactory();
        var client = app.CreateClient();

        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");
        var defaultAdminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // 创建带自定义参数 @status 与系统参数 @tenant_id, @user_id, @org_id, @keyword 的 SQL 数据源，并设 MaxRows = 2
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources", superToken, new SaveSqlDatasourceRequest
        {
            Code = "ds_roles_max2",
            Name = "租户用户限流查询",
            SqlText = "SELECT id, name, account, tenant_id, org_id FROM sys_user WHERE tenant_id = @tenant_id AND is_deleted = 0 AND (@status IS NULL OR status = @status) AND (@user_id > 0) AND (@org_id >= 0) AND (@keyword = '' OR name LIKE '%' || @keyword || '%' OR account LIKE '%' || @keyword || '%') ORDER BY id ASC",
            Params = ["status"],
            ValueField = "id",
            LabelField = "name",
            MaxRows = 2
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());

        // 1. 尝试通过 request.params 覆盖系统参数 @tenant_id 必须被拒绝
        var hijackRes1 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", defaultAdminToken, new
        {
            source = new { type = "sql", datasourceCode = "ds_roles_max2" },
            @params = new Dictionary<string, object> { ["tenant_id"] = 999999 }
        }));
        hijackRes1.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. 尝试通过 source.params 覆盖系统参数或传未声明参数必须被拒绝
        var hijackRes2 = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", defaultAdminToken, new
        {
            source = new
            {
                type = "sql",
                datasourceCode = "ds_roles_max2",
                @params = new Dictionary<string, object> { ["undeclared"] = "abc" }
            }
        }));
        hijackRes2.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. 合法请求：验证租户隔离（demoAdmin 只看到演示租户管理员，看不到 default 租户用户）
        var demoOptRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", demoAdminToken, new
        {
            source = new { type = "sql", datasourceCode = "ds_roles_max2" },
            @params = new Dictionary<string, object> { ["status"] = 1 },
            page = 1,
            pageSize = 50
        }));
        demoOptRes.StatusCode.Should().Be(HttpStatusCode.OK, await demoOptRes.Content.ReadAsStringAsync());
        var demoData = (await demoOptRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var demoItems = demoData.GetProperty("items").EnumerateArray().ToList();
        demoItems.Should().ContainSingle();
        demoItems[0].GetProperty("label").GetString().Should().Be("演示租户管理员");

        // 4. 在 default 租户插入额外用户，验证 MaxRows = 2 强制截断单页返回量
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var defOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defTenant.Id && !o.IsDeleted);
                await db.Insertable(new[]
                {
                    new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defTenant.Id, OrgId = defOrg.Id, Account = "extra_u1", PasswordHash = "x", Name = "额外一", Status = 1 },
                    new SysUser { Id = SnowFlakeSingle.Instance.NextId(), TenantId = defTenant.Id, OrgId = defOrg.Id, Account = "extra_u2", PasswordHash = "x", Name = "额外二", Status = 1 }
                }).ExecuteCommandAsync();
            }
        }

        var defaultOptRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", defaultAdminToken, new
        {
            source = new { type = "sql", datasourceCode = "ds_roles_max2" },
            page = 1,
            pageSize = 200
        }));
        defaultOptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var defaultData = (await defaultOptRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        defaultData.GetProperty("items").GetArrayLength().Should().Be(2);
        defaultData.GetProperty("total").GetInt32().Should().BeGreaterThanOrEqualTo(4);
    }

    [Fact]
    public async Task SqlExecutor_ShouldEnforceTimeoutAndWriteExLog()
    {
        using var app = new SeededSqlAppFactory(sqlTimeoutSeconds: 1);
        var client = app.CreateClient();
        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");

        // 使用重型递归 CTE 触发真实 SQLite 超时取消
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/datasources", superToken, new SaveSqlDatasourceRequest
        {
            Code = "slow_cte_ds",
            Name = "超时测试数据源",
            SqlText = "WITH RECURSIVE cnt(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM cnt WHERE x < 100000000) SELECT x AS id, CAST(x AS TEXT) AS name FROM cnt WHERE @tenant_id > 0 AND (@keyword = '' OR CAST(x AS TEXT) = @keyword)",
            Params = [],
            ValueField = "id",
            LabelField = "name",
            MaxRows = 10
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK, await createRes.Content.ReadAsStringAsync());

        var execRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", superToken, new
        {
            source = new { type = "sql", datasourceCode = "slow_cte_ds" },
            page = 1,
            pageSize = 5
        }));
        execRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await app.DrainLogsAsync();
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        {
            var exLogs = await db.Queryable<SysExLog>()
                .Where(e => e.Method == "SQL_DATASOURCE")
                .ToListAsync();
            exLogs.Should().NotBeEmpty("SQL 数据源超时或异常应写入 sys_log_ex");
        }
    }

    [Fact]
    public async Task PageOptionsFilterAndResolveParams_ShouldSupportConstTemplateAndDimensionContext()
    {
        using var app = new SeededSqlAppFactory();
        var client = app.CreateClient();
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 创建两座仓库及各自库位，验证 md_location 按 warehouse_id 过滤 + 未解析模板忽略 + const:supplier 过滤
        var wh1Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_warehouse", adminToken, new
        {
            code = "WH-C1",
            name = "级联一仓",
            type = "normal",
            location_required = true,
            status = 1
        }));
        wh1Res.StatusCode.Should().Be(HttpStatusCode.OK, await wh1Res.Content.ReadAsStringAsync());
        var wh1Id = (await wh1Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var wh2Res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_warehouse", adminToken, new
        {
            code = "WH-C2",
            name = "级联二仓",
            type = "normal",
            location_required = true,
            status = 1
        }));
        wh2Res.StatusCode.Should().Be(HttpStatusCode.OK, await wh2Res.Content.ReadAsStringAsync());
        var wh2Id = (await wh2Res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_location", adminToken, new
        {
            warehouse_id = wh1Id,
            code = "LC-101",
            name = "一仓101位",
            status = 1
        }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_location", adminToken, new
        {
            warehouse_id = wh2Id,
            code = "LC-201",
            name = "二仓201位",
            status = 1
        }));

        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_partner", adminToken, new
        {
            code = "SUP-C1",
            name = "测试级联供应商",
            is_supplier = true,
            is_customer = false,
            status = 1
        }));
        await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_partner", adminToken, new
        {
            code = "CUS-C1",
            name = "测试级联客户",
            is_supplier = false,
            is_customer = true,
            status = 1
        }));

        // 1. warehouse_id = wh1Id 仅命中一仓库位
        var locFilteredRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", adminToken, new
        {
            source = new { type = "page", pageCode = "md_location", valueField = "id", labelField = "name" },
            @params = new Dictionary<string, object?> { ["warehouse_id"] = wh1Id },
            page = 1,
            pageSize = 50
        }));
        locFilteredRes.StatusCode.Should().Be(HttpStatusCode.OK, await locFilteredRes.Content.ReadAsStringAsync());
        var locFilteredItems = (await locFilteredRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        locFilteredItems.EnumerateArray().Select(x => x.GetProperty("label").GetString()).Should().Contain("一仓101位").And.NotContain("二仓201位");

        // 2. source.params 残留 {{warehouse_id}} 模板时应自动忽略而不报错或查空
        var locUnresolvedRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", adminToken, new
        {
            source = new
            {
                type = "page",
                pageCode = "md_location",
                valueField = "id",
                labelField = "name",
                @params = new Dictionary<string, object?> { ["warehouse_id"] = "{{warehouse_id}}" }
            },
            page = 1,
            pageSize = 50
        }));
        locUnresolvedRes.StatusCode.Should().Be(HttpStatusCode.OK, await locUnresolvedRes.Content.ReadAsStringAsync());
        var locAllItems = (await locUnresolvedRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items");
        locAllItems.EnumerateArray().Select(x => x.GetProperty("label").GetString()).Should().Contain(["一仓101位", "二仓201位"]);

        // 3. partner_type = const:supplier 仅命中供应商
        var supRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/options", adminToken, new
        {
            source = new
            {
                type = "page",
                pageCode = "md_partner",
                valueField = "id",
                labelField = "name",
                @params = new Dictionary<string, object?> { ["partner_type"] = "const:supplier" }
            },
            page = 1,
            pageSize = 50
        }));
        supRes.StatusCode.Should().Be(HttpStatusCode.OK, await supRes.Content.ReadAsStringAsync());
        var supLabels = (await supRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("items")
            .EnumerateArray().Select(x => x.GetProperty("label").GetString()).ToList();
        supLabels.Should().Contain("测试级联供应商").And.NotContain("测试级联客户");

        // 4. 发布带 param.inv.over_receipt_percent 引用的测试页，验证 POST /resolve-params 白名单与物料维度解析
        var uomRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_uom", adminToken, new
        {
            code = "PCS-PRM",
            name = "个",
            precision = 0,
            status = 1
        }));
        var uomId = (await uomRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var matRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_material", adminToken, new
        {
            code = "MAT-PRM",
            name = "参数维度测试料",
            source = "purchase",
            control_type = "lot",
            stock_uom_id = long.Parse(uomId),
            inspect_mode = "exempt",
            status = 1
        }));
        matRes.StatusCode.Should().Be(HttpStatusCode.OK, await matRes.Content.ReadAsStringAsync());
        var matId = (await matRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var overrideParamRes = await client.SendAsync(Authorized(HttpMethod.Put, "/api/v1/params/inv.over_receipt_percent/values", adminToken, new
        {
            scopeType = "material",
            scopeId = matId,
            value = "15"
        }));
        overrideParamRes.StatusCode.Should().Be(HttpStatusCode.OK, await overrideParamRes.Content.ReadAsStringAsync());

        var cfgPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new
        {
            config = new
            {
                basic = new { code = "t_prm_eval", name = "参数测试页", category = "business", storage = "auto", layout = "single", audit = "none", openMode = "drawer" },
                header = new
                {
                    columns = 2,
                    fields = new object[]
                    {
                        new { code = "qty", label = "数量", dataType = "decimal", precision = 18, scale = 2, control = "decimal", required = false, list = new { show = true } }
                    }
                },
                details = Array.Empty<object>(),
                actions = Array.Empty<object>(),
                rules = new object[]
                {
                    new
                    {
                        id = "r_over",
                        type = "validate",
                        scope = "header",
                        level = "error",
                        message = "超限",
                        logic = new Dictionary<string, object>
                        {
                            ["<="] = new object[]
                            {
                                new Dictionary<string, object> { ["var"] = "head.qty" },
                                new Dictionary<string, object> { ["var"] = "param.inv.over_receipt_percent" }
                            }
                        }
                    }
                }
            }
        }));
        cfgPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await cfgPageRes.Content.ReadAsStringAsync());
        var prmPageId = (await cfgPageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;
        var pubPrmRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{prmPageId}/publish", adminToken, new { confirmDestructive = false }));
        pubPrmRes.StatusCode.Should().Be(HttpStatusCode.OK, await pubPrmRes.Content.ReadAsStringAsync());

        var resolveRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/t_prm_eval/resolve-params", adminToken, new
        {
            materialId = long.Parse(matId),
            keys = new[] { "inv.over_receipt_percent", "sys.file.max_size_mb" }
        }));
        resolveRes.StatusCode.Should().Be(HttpStatusCode.OK, await resolveRes.Content.ReadAsStringAsync());
        var resolvedData = (await resolveRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        resolvedData.GetProperty("inv.over_receipt_percent").GetInt64().Should().Be(15);
        resolvedData.TryGetProperty("sys.file.max_size_mb", out _).Should().BeFalse("未在页面规则引用的参数不应被 resolve-params 泄露");
    }
}
