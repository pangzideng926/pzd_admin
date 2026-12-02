using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Logs.Entities;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Posts;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

[ApiController]
[Route("api/v1/logs-test-probe")]
public sealed class LogsTestProbeController : ControllerBase
{
    public sealed record SecretBody(string Password, string Note);

    [HttpPost("unhandled")]
    [AllowAnonymous]
    public ApiResult ThrowUnhandled([FromBody] SecretBody body)
        => throw new InvalidOperationException($"SENSITIVE_DB_CONN_STRING_{body.Note}");

    [HttpGet("biz")]
    [AllowAnonymous]
    public ApiResult ThrowBiz() => throw new BizException("预期业务异常");
}

public sealed class LogsTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class SeededLogsAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededLogsAppFactory(Action<IServiceCollection>? configureServices = null)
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
                    services.AddControllers().AddApplicationPart(typeof(LogsTestProbeController).Assembly);
                    configureServices?.Invoke(services);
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

    private sealed class ThrowingLogWriter : IBackgroundLogWriter
    {
        public int CallCount { get; private set; }

        public Task WriteBatchAsync(IReadOnlyList<LogEntryBase> entries, CancellationToken cancellationToken = default)
        {
            CallCount++;
            throw new IOException("Simulated persistent storage outage");
        }
    }

    private static async Task<string> LoginAndGetTokenAsync(
        HttpClient client,
        string tenantCode,
        string account,
        string password,
        string authClient = "web")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = authClient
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
        string? tenantIdHeader = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrEmpty(tenantIdHeader))
            req.Headers.Add("X-Tenant-Id", tenantIdHeader);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: JsonOptions);
        return req;
    }

    [Fact]
    public async Task LoginLogs_ShouldRecordSuccessAndEveryFailureReason()
    {
        using var app = new SeededLogsAppFactory();
        var client = app.CreateClient();

        // 1. Nonexistent tenant
        (await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "no_such_tenant",
            account = "admin",
            password = "Admin@123"
        })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 2. Wrong password 5 times -> lockout -> 6th attempt fails due to lockout
        for (var i = 0; i < 5; i++)
        {
            (await client.PostAsJsonAsync("/api/v1/auth/login", new
            {
                tenantCode = "default",
                account = "admin",
                password = "WrongPassword!"
            })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        (await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "Admin@123"
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 3. Disabled user and disabled/expired tenant
        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenant.Id && !o.IsDeleted);
                await db.Insertable(new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenant.Id,
                    OrgId = rootOrg.Id,
                    Account = "disabled_u",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "禁用用户",
                    Status = 0
                }).ExecuteCommandAsync();

                await db.Insertable(new SysTenant
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    Code = "disabled_t",
                    Name = "禁用租户",
                    Status = 0
                }).ExecuteCommandAsync();

                await db.Insertable(new SysTenant
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    Code = "expired_t",
                    Name = "过期租户",
                    Status = 1,
                    ExpireAt = DateTime.UtcNow.AddDays(-1)
                }).ExecuteCommandAsync();
            }
        }

        (await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode = "default", account = "disabled_u", password = "Admin@123" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode = "disabled_t", account = "admin", password = "Admin@123" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { tenantCode = "expired_t", account = "admin", password = "Admin@123" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await app.DrainLogsAsync();

        // Query login logs for default tenant via API
        var pageRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/login?page=1&pageSize=50", superToken));
        pageRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var pageJson = await pageRes.Content.ReadFromJsonAsync<JsonElement>();
        var items = pageJson.GetProperty("data").GetProperty("items").EnumerateArray().ToList();

        items.Should().Contain(x =>
            x.GetProperty("account").GetString() == "superadmin"
            && x.GetProperty("success").GetBoolean());

        items.Should().Contain(x =>
            x.GetProperty("account").GetString() == "admin"
            && !x.GetProperty("success").GetBoolean()
            && x.GetProperty("failReason").GetString() == "账号或密码错误");

        items.Should().Contain(x =>
            x.GetProperty("account").GetString() == "admin"
            && !x.GetProperty("success").GetBoolean()
            && x.GetProperty("failReason").GetString() == "账号已被锁定");

        items.Should().Contain(x =>
            x.GetProperty("account").GetString() == "disabled_u"
            && !x.GetProperty("success").GetBoolean()
            && x.GetProperty("failReason").GetString() == "账号已被禁用");

        // Detail endpoint
        var firstId = items[0].GetProperty("id").GetString()!;
        var detailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/login/{firstId}", superToken));
        detailRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await detailRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString().Should().Be(firstId);

        // Nonexistent tenant failure was logged with TenantId = 0 in DB
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                var noTenantLog = await db.Queryable<SysLoginLog>()
                    .Where(x => x.TenantCode == "no_such_tenant")
                    .FirstAsync();
                noTenantLog.Should().NotBeNull();
                noTenantLog!.Success.Should().BeFalse();
                noTenantLog.FailReason.Should().Be("租户不存在");

                var disabledTenantLog = await db.Queryable<SysLoginLog>()
                    .Where(x => x.TenantCode == "disabled_t")
                    .FirstAsync();
                disabledTenantLog.Should().NotBeNull();
                disabledTenantLog!.FailReason.Should().Be("租户已被禁用");

                var expiredTenantLog = await db.Queryable<SysLoginLog>()
                    .Where(x => x.TenantCode == "expired_t")
                    .FirstAsync();
                expiredTenantLog.Should().NotBeNull();
                expiredTenantLog!.FailReason.Should().Be("租户已过期");
            }
        }
    }

    [Fact]
    public async Task OpLog_ExLog_And_DiffLog_ShouldCaptureSanitizedPayloadsWithoutStackLeak()
    {
        using var app = new SeededLogsAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 1. Create User -> triggers [OpLog("新增用户", "用户管理")] AND SysDiffLog (Insert sys_user)
        var createUserRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/users", adminToken, new UserSaveRequest
        {
            Account = "op_user_1",
            Password = "SuperSecretUserPwd!999",
            Name = "日志测试用户",
            Status = 1
        }));
        createUserRes.StatusCode.Should().Be(HttpStatusCode.OK, await createUserRes.Content.ReadAsStringAsync());

        // 2. Post CRUD -> triggers [OpLog] and SysDiffLog (Insert -> Update -> SoftDelete)
        var createPostRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/posts", adminToken, new PostSaveRequest
        {
            Name = "测试岗位A",
            Code = "POST_LOG_A",
            Sort = 1,
            Status = 1
        }));
        createPostRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var postId = (await createPostRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        var updatePostRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/posts/{postId}", adminToken, new PostSaveRequest
        {
            Name = "测试岗位B",
            Code = "POST_LOG_A",
            Sort = 2,
            Status = 1
        }));
        updatePostRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var deletePostRes = await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/posts/{postId}", adminToken));
        deletePostRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Unhandled exception -> 500 without leak, logged in sys_log_ex with sanitized body; BizException NOT logged
        var exRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/logs-test-probe/unhandled?token=query-secret-tok",
            adminToken,
            new { password = "BodySecretPassword!1", note = "trace-me" }));
        exRes.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var exBody = await exRes.Content.ReadAsStringAsync();
        exBody.Should().NotContain("SENSITIVE_DB_CONN_STRING");
        exBody.Should().NotContain("InvalidOperationException");

        var bizRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs-test-probe/biz", adminToken));
        bizRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await app.DrainLogsAsync();

        // Verify OpLog
        var opPage = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/op?module=用户管理&page=1&pageSize=20", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var opItems = opPage.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        opItems.Should().ContainSingle(x => x.GetProperty("action").GetString() == "新增用户");
        var userOp = opItems.First(x => x.GetProperty("action").GetString() == "新增用户");
        userOp.GetProperty("operatorAccount").GetString().Should().Be("admin");
        userOp.GetProperty("resultCode").GetInt32().Should().Be(0);
        var reqParams = userOp.GetProperty("requestParams").GetString()!;
        reqParams.Should().Contain("\"password\":\"***\"");
        reqParams.Should().NotContain("SuperSecretUserPwd!999");

        var opId = userOp.GetProperty("id").GetString()!;
        var opDetailRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/op/{opId}", adminToken));
        opDetailRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify ExLog
        var exPage = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/ex?page=1&pageSize=20", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var exItems = exPage.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        exItems.Should().ContainSingle();
        var exItem = exItems[0];
        exItem.GetProperty("exceptionType").GetString().Should().Contain("InvalidOperationException");
        exItem.GetProperty("message").GetString().Should().Contain("SENSITIVE_DB_CONN_STRING_trace-me");
        exItem.GetProperty("stackTrace").GetString().Should().NotBeNullOrWhiteSpace();
        exItem.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        var exReqParams = exItem.GetProperty("requestParams").GetString()!;
        exReqParams.Should().Contain("token=***");
        exReqParams.Should().Contain("\"password\":\"***\"");
        exReqParams.Should().NotContain("query-secret-tok");
        exReqParams.Should().NotContain("BodySecretPassword!1");

        // Verify DiffLog for sys_post (Insert, Update, SoftDelete) and sys_user (masked password_hash)
        var diffPostPage = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/diff?tableName=sys_post&page=1&pageSize=20", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var postDiffs = diffPostPage.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        postDiffs.Should().Contain(x =>
            x.GetProperty("diffType").GetString() == "Insert"
            && x.GetProperty("primaryKey").GetString() == postId
            && x.GetProperty("afterJson").GetString()!.Contains("测试岗位A"));

        postDiffs.Should().Contain(x =>
            x.GetProperty("diffType").GetString() == "Update"
            && x.GetProperty("primaryKey").GetString() == postId
            && x.GetProperty("beforeJson").GetString()!.Contains("测试岗位A")
            && x.GetProperty("afterJson").GetString()!.Contains("测试岗位B"));

        var diffUserPage = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/diff?tableName=sys_user&page=1&pageSize=20", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var userDiffs = diffUserPage.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        userDiffs.Should().NotBeEmpty();
        userDiffs[0].GetProperty("afterJson").GetString().Should().Contain("\"password_hash\":\"***\"");

        // Verify sys_refresh_token and sys_log_* are NEVER diff logged
        var refreshDiffs = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/diff?tableName=sys_refresh_token&page=1&pageSize=20", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        refreshDiffs.GetProperty("data").GetProperty("total").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task FailingBackgroundLogWriter_ShouldNeverBreakLoginCrudOrErrorHandling()
    {
        var throwingWriter = new ThrowingLogWriter();
        using var app = new SeededLogsAppFactory(services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IBackgroundLogWriter>(_ => throwingWriter));
        });

        var client = app.CreateClient();

        // Login succeeds despite throwing writer
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // Post CRUD succeeds despite throwing writer
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/posts", adminToken, new PostSaveRequest
        {
            Name = "容错测试岗",
            Code = "FAULT_TOLERANT_POST",
            Sort = 1,
            Status = 1
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Unhandled exception still returns clean 500 without stack leak
        var errRes = await client.SendAsync(Authorized(
            HttpMethod.Post,
            "/api/v1/logs-test-probe/unhandled",
            adminToken,
            new { password = "secret", note = "fault-isolation" }));
        errRes.StatusCode.Should().Be(HttpStatusCode.InternalServerError);

        await app.DrainLogsAsync();
        throwingWriter.CallCount.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task MultiTenantIsolation_CsvExport_Permissions_And_SuperAdminClean_ShouldWork()
    {
        using var app = new SeededLogsAppFactory();
        var client = app.CreateClient();

        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");
        var defaultAdminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        // Generate a distinct post & op log in demo tenant
        var demoPostRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/posts", demoAdminToken, new PostSaveRequest
        {
            Name = "演示租户专用岗位",
            Code = "DEMO_ONLY_POST",
            Sort = 1,
            Status = 1
        }));
        demoPostRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Create a normal user in default tenant with only system:log:view (not export)
        long defaultTenantId;
        string staffViewOnlyToken;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                defaultTenantId = defaultTenant.Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == defaultTenantId && !o.IsDeleted);
                var logViewMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "system:log:select" && !m.IsDeleted);
                var logCleanMenu = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "system:log:other" && !m.IsDeleted);

                // Verify demo tenant has view & export, NOT clean
                var demoMenuIds = (await db.Queryable<SysTenantMenu>()
                        .Where(tm => tm.TenantId != defaultTenantId && !tm.IsDeleted)
                        .Select(tm => tm.MenuId)
                        .ToListAsync())
                    .ToHashSet();
                demoMenuIds.Should().Contain(logViewMenu.Id);
                demoMenuIds.Should().NotContain(logCleanMenu.Id);

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenantId,
                    Name = "日志只读",
                    Code = "log_viewer",
                    Status = 1
                };
                await db.Insertable(role).ExecuteCommandAsync();

                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenantId,
                    RoleId = role.Id,
                    MenuId = logViewMenu.Id
                }).ExecuteCommandAsync();

                var staff = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenantId,
                    OrgId = rootOrg.Id,
                    Account = "log_viewer_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Staff@123"),
                    Name = "日志观察员",
                    Status = 1
                };
                await db.Insertable(staff).ExecuteCommandAsync();

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = defaultTenantId,
                    UserId = staff.Id,
                    RoleId = role.Id
                }).ExecuteCommandAsync();
            }
        }

        staffViewOnlyToken = await LoginAndGetTokenAsync(client, "default", "log_viewer_user", "Staff@123");

        await app.DrainLogsAsync();

        // Multi-tenant isolation: default admin cannot see demo's login or op logs; demo admin cannot see default's
        var defaultLoginJson = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/login?page=1&pageSize=50", defaultAdminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var defaultLoginAccounts = defaultLoginJson.GetProperty("data").GetProperty("items")
            .EnumerateArray().Select(x => x.GetProperty("account").GetString()).ToList();
        defaultLoginAccounts.Should().Contain("admin");
        defaultLoginAccounts.Should().NotContain("demo_admin");

        var demoOpJson = await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/op?page=1&pageSize=50", demoAdminToken)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var demoOpItems = demoOpJson.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        demoOpItems.Should().Contain(x => x.GetProperty("requestParams").GetString()!.Contains("DEMO_ONLY_POST"));
        var demoOpId = demoOpItems[0].GetProperty("id").GetString()!;

        // Cross-tenant detail lookup -> 404
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/op/{demoOpId}", defaultAdminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Export permission check: view-only user gets 403, tenant admin gets UTF-8 BOM CSV
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/logs/login/export", staffViewOnlyToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        foreach (var exportType in new[] { "login", "op", "ex", "diff" })
        {
            var exportRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/logs/{exportType}/export", defaultAdminToken));
            exportRes.StatusCode.Should().Be(HttpStatusCode.OK);
            exportRes.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");

            var bytes = await exportRes.Content.ReadAsByteArrayAsync();
            bytes.Length.Should().BeGreaterThan(3);
            bytes[0].Should().Be(0xEF);
            bytes[1].Should().Be(0xBB);
            bytes[2].Should().Be(0xBF);
            var csvText = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            csvText.Should().Contain("Id,TenantId");
            if (exportType == "login")
            {
                csvText.Should().Contain(" +08:00");
            }
        }

        // Non-superadmin clean -> 403
        var nonSuperCleanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/logs/clean", defaultAdminToken, new
        {
            logType = "login",
            retainDays = 7
        }));
        nonSuperCleanRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Seed an old login log (15 days old) and verify superadmin clean with retainDays=7 deletes only the old one
        long oldLogId = SnowFlakeSingle.Instance.NextId();
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Insertable(new SysLoginLog
                {
                    Id = oldLogId,
                    TenantId = defaultTenantId,
                    TenantCode = "default",
                    Account = "ancient_user",
                    Client = "web",
                    Success = true,
                    CreatedAt = DateTime.UtcNow.AddDays(-15),
                    UpdatedAt = DateTime.UtcNow.AddDays(-15)
                }).ExecuteCommandAsync();
            }
        }

        var cleanRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/logs/clean", superToken, new
        {
            logType = "login",
            retainDays = 7
        }));
        cleanRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var deletedCount = (await cleanRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("deletedCount").GetInt32();
        deletedCount.Should().Be(1);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                (await db.Queryable<SysLoginLog>().AnyAsync(x => x.Id == oldLogId)).Should().BeFalse();
                (await db.Queryable<SysLoginLog>().AnyAsync(x => x.Account == "superadmin")).Should().BeTrue();
            }
        }
    }
}
