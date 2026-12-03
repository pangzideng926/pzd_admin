using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Server.Features.System.Config;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Persistence;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class AuthAndTenantTests
{
    private sealed class SeededTestAppFactory : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public SeededTestAppFactory()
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

    private static async Task<(string AccessToken, string RefreshToken)> LoginAsync(
        HttpClient client,
        string tenantCode,
        string account,
        string password,
        string? authClient = "web")
    {
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode,
            account,
            password,
            client = authClient
        });
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("code").GetInt32().Should().Be(0);
        var data = json.GetProperty("data");
        return (
            data.GetProperty("accessToken").GetString()!,
            data.GetProperty("refreshToken").GetString()!);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null, string? tenantIdHeader = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (!string.IsNullOrEmpty(tenantIdHeader))
            req.Headers.Add("X-Tenant-Id", tenantIdHeader);
        if (body is not null)
            req.Content = JsonContent.Create(body);
        return req;
    }

    private static IEnumerable<JsonElement> FlattenMenus(JsonElement menus)
    {
        foreach (var item in menus.EnumerateArray())
        {
            yield return item;
            if (item.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in FlattenMenus(children))
                    yield return child;
            }
        }
    }

    [Fact]
    public async Task SeededLogin_Me_And_IdempotentSeeder_ShouldWork()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (access, _) = await LoginAsync(client, "default", "superadmin", "Admin@123");

        using var meReq = Authorized(HttpMethod.Get, "/api/v1/auth/me", access);
        var meRes = await client.SendAsync(meReq);
        meRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var meJson = await meRes.Content.ReadFromJsonAsync<JsonElement>();
        var data = meJson.GetProperty("data");
        data.GetProperty("user").GetProperty("account").GetString().Should().Be("superadmin");
        data.GetProperty("user").GetProperty("isSuperAdmin").GetBoolean().Should().BeTrue();

        var permissions = data.GetProperty("permissions").EnumerateArray().Select(x => x.GetString()!).ToList();
        permissions.Should().Contain(["system:tenant:select", "system:user:create", "system:menu:select"]);

        var flatMenus = FlattenMenus(data.GetProperty("menus")).ToList();
        flatMenus.Should().NotBeEmpty();
        flatMenus.Should().NotContain(m => m.GetProperty("type").GetInt32() == 3);
        flatMenus.Should().Contain(m => m.GetProperty("path").GetString() == "/system/tenants");

        // Re-running DatabaseSeeder should be idempotent
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenantCountBefore = await db.Queryable<SysTenant>().Where(t => !t.IsDeleted).CountAsync();
            var menuCountBefore = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
            var userCountBefore = await db.Queryable<SysUser>().Where(u => !u.IsDeleted).CountAsync();

            await DatabaseSeeder.SeedAsync(db);

            (await db.Queryable<SysTenant>().Where(t => !t.IsDeleted).CountAsync()).Should().Be(tenantCountBefore);
            (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCountBefore);
            (await db.Queryable<SysUser>().Where(u => !u.IsDeleted).CountAsync()).Should().Be(userCountBefore);
        }
    }

    [Fact]
    public async Task FailedLogins_FiveTimes_ShouldLockoutFor15Minutes()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        for (var i = 0; i < 4; i++)
        {
            var failRes = await client.PostAsJsonAsync("/api/v1/auth/login", new
            {
                tenantCode = "default",
                account = "admin",
                password = "WrongPassword!"
            });
            failRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // 5th failure triggers 15m lockout
        var fifthFail = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "WrongPassword!"
        });
        fifthFail.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Correct password while locked out must still fail
        var lockedRes = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "default",
            account = "admin",
            password = "Admin@123"
        });
        lockedRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Expire lockout in DB and verify login succeeds and resets count
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Updateable<SysUser>()
                    .SetColumns(u => new SysUser { LockoutEnd = DateTime.UtcNow.AddMinutes(-1) })
                    .Where(u => u.Account == "admin")
                    .ExecuteCommandAsync();
            }
        }

        var (access, _) = await LoginAsync(client, "default", "admin", "Admin@123");
        access.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task RefreshTokenRotation_And_ReuseDetection_ShouldRevokeAllUserTokens()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (webAccess1, webRefresh1) = await LoginAsync(client, "default", "admin", "Admin@123", "web");
        var (appAccess1, appRefresh1) = await LoginAsync(client, "default", "admin", "Admin@123", "app");

        // Rotate web refresh1 -> webRefresh2
        var rotateRes = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = webRefresh1 });
        rotateRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var rotateData = (await rotateRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var webAccess2 = rotateData.GetProperty("accessToken").GetString()!;
        var webRefresh2 = rotateData.GetProperty("refreshToken").GetString()!;

        // New tokens work
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webAccess2))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", appAccess1))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Reuse old webRefresh1 => 401 and revokes ALL tokens of that user
        var reuseRes = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = webRefresh1 });
        reuseRes.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Both new and old refresh tokens and access tokens are now invalid
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = webRefresh2 })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = appRefresh1 })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webAccess1))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webAccess2))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", appAccess1))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ClientScopedLogout_And_SingleSession_ShouldIsolateWebAndApp()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        // Enable singleSession for web only
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var cfg = scope.ServiceProvider.GetRequiredService<ISysConfigService>();
            using (db.WithoutTenantFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                await cfg.SetValueAsync(defaultTenant.Id, "auth.singleSession.web", "true", "Web单终端登录");
            }
        }

        var (webAccess1, webRefresh1) = await LoginAsync(client, "default", "admin", "Admin@123", "web");
        var (appAccess1, appRefresh1) = await LoginAsync(client, "default", "admin", "Admin@123", "app");

        // Second web login invalidates first web session, leaves app session intact
        var (webAccess2, webRefresh2) = await LoginAsync(client, "default", "admin", "Admin@123", "web");

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webAccess1))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = webRefresh1 })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webAccess2))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", appAccess1))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Logout web2 => invalidates web2 only, app1 still works
        var logoutRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/auth/logout", webAccess2, new { refreshToken = webRefresh2 }));
        logoutRes.StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", webAccess2))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = webRefresh2 })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", appAccess1))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = appRefresh1 })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChangePassword_ShouldInvalidateExistingTokensAndAllowNewPassword()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (access1, refresh1) = await LoginAsync(client, "demo", "demo_admin", "Admin@123");

        var changeRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/auth/change-password", access1, new
        {
            oldPassword = "Admin@123",
            newPassword = "NewPassword@456"
        }));
        changeRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Old tokens are immediately invalidated
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", access1))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = refresh1 })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Old password fails, new password succeeds
        var oldPwdLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "demo",
            account = "demo_admin",
            password = "Admin@123"
        });
        oldPwdLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (access2, _) = await LoginAsync(client, "demo", "demo_admin", "NewPassword@456");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", access2))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TenantDisableAndExpiry_ShouldInvalidateLoginAndExistingTokens()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (superToken, _) = await LoginAsync(client, "default", "superadmin", "Admin@123");
        var (demoToken, demoRefresh) = await LoginAsync(client, "demo", "demo_admin", "Admin@123");
        var demoMeRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoToken));
        var demoTenantId = (await demoMeRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("user").GetProperty("tenantId").GetString()!;

        // Disable demo tenant
        var disableRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}", superToken, new
        {
            name = "演示租户",
            code = "demo",
            status = 0,
            expireAt = (DateTime?)null
        }));
        disableRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Existing tokens invalidated + login blocked
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoToken))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = demoRefresh })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var disabledLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "demo",
            account = "demo_admin",
            password = "Admin@123"
        });
        disabledLogin.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Re-enable demo tenant with expired date
        var expireRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}", superToken, new
        {
            name = "演示租户",
            code = "demo",
            status = 1,
            expireAt = DateTime.UtcNow.AddMinutes(-5)
        }));
        expireRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var expiredLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new
        {
            tenantCode = "demo",
            account = "demo_admin",
            password = "Admin@123"
        });
        expiredLogin.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Set future expiry, login, then expire in DB -> existing token invalidated
        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}", superToken, new
        {
            name = "演示租户",
            code = "demo",
            status = 1,
            expireAt = DateTime.UtcNow.AddDays(7)
        }));

        var (demoToken2, _) = await LoginAsync(client, "demo", "demo_admin", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoToken2))).StatusCode.Should().Be(HttpStatusCode.OK);

        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}", superToken, new
        {
            name = "演示租户",
            code = "demo",
            status = 1,
            expireAt = DateTime.UtcNow.AddSeconds(-1)
        }));

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoToken2))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AuthMe_ShouldFilterMenusByClient_WhileKeepingAllPermissions()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (superToken, _) = await LoginAsync(client, "default", "superadmin", "Admin@123");

        async Task<string> CreateMenu(string title, string path, string perm, string menuClient)
        {
            var res = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/menus", superToken, new
            {
                parentId = (string?)null,
                type = 2,
                title,
                path,
                component = "system/orgs",
                permissionCode = perm,
                sort = 50,
                visible = true,
                client = menuClient
            }));
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;
        }

        var webMenuId = await CreateMenu("Web专属菜单", "/web-only", "client:web:view", "web");
        var mobileMenuId = await CreateMenu("Mobile专属菜单", "/mobile-only", "client:mobile:view", "mobile");
        var allMenuId = await CreateMenu("全端通用菜单", "/all-clients", "client:all:view", "all");

        // Grant to demo tenant
        var (demoLoginWeb, _) = await LoginAsync(client, "demo", "demo_admin", "Admin@123", "web");
        var demoWebMeRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoLoginWeb));
        var demoTenantId = (await demoWebMeRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("user").GetProperty("tenantId").GetString()!;

        var existingMenuIds = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/tenants/{demoTenantId}/menus", superToken)))
            .Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").EnumerateArray().Select(x => x.GetString()!).ToList();

        existingMenuIds.AddRange([webMenuId, mobileMenuId, allMenuId]);
        var setRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}/menus", superToken, new
        {
            menuIds = existingMenuIds
        }));
        setRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Web client /auth/me
        var webMe = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoLoginWeb)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var webPaths = FlattenMenus(webMe.GetProperty("menus")).Select(m => m.GetProperty("path").GetString()).ToList();
        var webPerms = webMe.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();

        webPaths.Should().Contain(["/web-only", "/all-clients"]);
        webPaths.Should().NotContain("/mobile-only");
        webPerms.Should().Contain(["client:web:view", "client:mobile:view", "client:all:view"]);

        // App client /auth/me
        var (demoLoginApp, _) = await LoginAsync(client, "demo", "demo_admin", "Admin@123", "app");
        var appMe = (await (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", demoLoginApp)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var appPaths = FlattenMenus(appMe.GetProperty("menus")).Select(m => m.GetProperty("path").GetString()).ToList();
        var appPerms = appMe.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();

        appPaths.Should().Contain(["/mobile-only", "/all-clients"]);
        appPaths.Should().NotContain("/web-only");
        appPerms.Should().Contain(["client:web:view", "client:mobile:view", "client:all:view"]);
    }

    [Fact]
    public async Task SuperAdmin_TenantCreateAndSwitch_Vs_NonSuperAdmin403()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (superToken, _) = await LoginAsync(client, "default", "superadmin", "Admin@123");
        var (tenantAdminToken, _) = await LoginAsync(client, "default", "admin", "Admin@123");

        // Tenant admin cannot access /api/v1/tenants
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/tenants", tenantAdminToken))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Super admin creates new tenant acme
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tenants", superToken, new
        {
            name = "Acme Corp",
            code = "acme",
            status = 1,
            adminAccount = "acme_admin",
            adminPassword = "Acme@123",
            adminName = "Acme管理员"
        }));
        createRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var acmeId = (await createRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        // Newly created tenant admin can log in
        var (acmeToken, _) = await LoginAsync(client, "acme", "acme_admin", "Acme@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", acmeToken))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Non-super-admin cannot switch X-Tenant-Id
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", tenantAdminToken, tenantIdHeader: acmeId)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Restrict acme's menus to a single custom menu, verify super admin X-Tenant-Id switch reflects acme's menu scope
        var customMenuRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/menus", superToken, new
        {
            parentId = (string?)null,
            type = 2,
            title = "Acme专属菜单",
            path = "/acme-only",
            component = "system/orgs",
            permissionCode = "acme:only:view",
            sort = 1,
            visible = true,
            client = "web"
        }));
        var customMenuId = (await customMenuRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("id").GetString()!;

        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{acmeId}/menus", superToken, new
        {
            menuIds = new[] { customMenuId }
        }));

        var switchedMenusRes = await client.SendAsync(Authorized(
            HttpMethod.Get,
            "/api/v1/menus/tree?tenantAvailable=true",
            superToken,
            tenantIdHeader: acmeId));
        switchedMenusRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var switchedMenus = (await switchedMenusRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        FlattenMenus(switchedMenus).Select(m => m.GetProperty("path").GetString()).Should().BeEquivalentTo(["/acme-only"]);
    }

    [Fact]
    public async Task Menus_Validation_JsonContract_And_PermissionFilter_ShouldEnforceContracts()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        // Unauthenticated => 401
        (await client.GetAsync("/api/v1/menus/tree")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (superToken, _) = await LoginAsync(client, "default", "superadmin", "Admin@123");

        // Button without permissionCode => 400
        var buttonNoPerm = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/menus", superToken, new
        {
            parentId = (string?)null,
            type = 3,
            title = "非法按钮",
            permissionCode = "",
            sort = 1,
            visible = false,
            client = "web"
        }));
        buttonNoPerm.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Duplicate permissionCode => 400
        var dupPerm = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/menus", superToken, new
        {
            parentId = (string?)null,
            type = 3,
            title = "重复按钮",
            permissionCode = "system:user:create",
            sort = 1,
            visible = false,
            client = "web"
        }));
        dupPerm.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Parent with child cannot be deleted
        var parentRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/menus", superToken, new
        {
            parentId = (string?)null,
            type = 1,
            title = "临时目录",
            path = "/temp-dir",
            sort = 99,
            visible = true,
            client = "all"
        }));
        parentRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var parentNode = (await parentRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        parentNode.GetProperty("client").GetString().Should().Be("all");
        parentNode.GetProperty("type").GetInt32().Should().Be(1);
        var parentId = parentNode.GetProperty("id").GetString()!;

        var childRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/menus", superToken, new
        {
            parentId,
            type = 2,
            title = "临时子菜单",
            path = "/temp-dir/item",
            component = "system/orgs",
            permissionCode = "temp:item:view",
            sort = 1,
            visible = true,
            client = "web"
        }));
        childRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var childId = (await childRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/menus/{parentId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Delete child first, then parent succeeds
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/menus/{childId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/menus/{parentId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Normal user permission filter 403 -> 200 -> cache invalidation 403
        long demoTenantId;
        long menuViewId;
        long roleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var demo = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "demo" && !t.IsDeleted);
                demoTenantId = demo.Id;
                var org = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == demo.Id && !o.IsDeleted);
                var menuView = await db.Queryable<SysMenu>().FirstAsync(m => m.PermissionCode == "system:menu:select" && !m.IsDeleted);
                menuViewId = menuView.Id;

                var normalUser = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = demo.Id,
                    OrgId = org.Id,
                    Account = "staff",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Staff@123"),
                    Name = "普通员工",
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = false
                };
                await db.Insertable(normalUser).ExecuteCommandAsync();

                var role = new SysRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = demo.Id,
                    Name = "只读角色",
                    Code = "viewer",
                    Status = 1
                };
                roleId = role.Id;
                await db.Insertable(role).ExecuteCommandAsync();

                await db.Insertable(new SysUserRole
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = demo.Id,
                    UserId = normalUser.Id,
                    RoleId = role.Id
                }).ExecuteCommandAsync();
            }
        }

        var (staffToken, _) = await LoginAsync(client, "demo", "staff", "Staff@123");

        // Without system:menu:view => 403
        var noPermRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/menus/tree", staffToken));
        noPermRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Grant system:menu:view to role and verify cache invalidation by bumping tenant menu
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            {
                await db.Insertable(new SysRoleMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = demoTenantId,
                    RoleId = roleId,
                    MenuId = menuViewId
                }).ExecuteCommandAsync();
            }
        }

        // Re-save demo tenant menus (keeps menuViewId, bumps perm-ver:{demoTenantId})
        var demoMenuIds = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/tenants/{demoTenantId}/menus", superToken)))
            .Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").EnumerateArray().Select(x => x.GetString()!).ToList();
        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}/menus", superToken, new { menuIds = demoMenuIds }));

        // Now staff has permission => 200
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/menus/tree", staffToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Remove menuViewId from demo tenant menus => cache invalidates => 403 again
        demoMenuIds.RemoveAll(id => id == menuViewId.ToString());
        await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/tenants/{demoTenantId}/menus", superToken, new { menuIds = demoMenuIds }));

        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/menus/tree", staffToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task NewlyCreatedTenant_ShouldImmediatelyAccessLowCodePagesDictsSerialRulesAndMesWithoutRestart()
    {
        using var app = new SeededTestAppFactory();
        var client = app.CreateClient();

        var (superToken, _) = await LoginAsync(client, "default", "superadmin", "Admin@123");

        // 1. 创建纯 WMS 新租户（enableMes: false），不重启宿主
        var createWmsRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tenants", superToken, new
        {
            name = "QA WMS租户",
            code = "qa_wms",
            status = 1,
            enableMes = false,
            adminAccount = "wms_admin",
            adminPassword = "Wms@123",
            adminName = "WMS管理员"
        }));
        createWmsRes.StatusCode.Should().Be(HttpStatusCode.OK, await createWmsRes.Content.ReadAsStringAsync());

        var (wmsToken, _) = await LoginAsync(client, "qa_wms", "wms_admin", "Wms@123");

        // 立即访问低代码页面（md_material / oth_in）、字典与编号规则均可用
        var wmsMaterialRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_material/page", wmsToken, new { page = 1, pageSize = 10 }));
        wmsMaterialRes.StatusCode.Should().Be(HttpStatusCode.OK, await wmsMaterialRes.Content.ReadAsStringAsync());

        var wmsOthInRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in/page", wmsToken, new { page = 1, pageSize = 10 }));
        wmsOthInRes.StatusCode.Should().Be(HttpStatusCode.OK, await wmsOthInRes.Content.ReadAsStringAsync());

        var wmsSerialRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/serial-rules?page=1&pageSize=20", wmsToken));
        wmsSerialRes.StatusCode.Should().Be(HttpStatusCode.OK, await wmsSerialRes.Content.ReadAsStringAsync());
        (await wmsSerialRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("total").GetInt32().Should().BeGreaterThan(0);

        var wmsDictRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/dicts/types?page=1&pageSize=20", wmsToken));
        wmsDictRes.StatusCode.Should().Be(HttpStatusCode.OK, await wmsDictRes.Content.ReadAsStringAsync());
        (await wmsDictRes.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("data").GetProperty("total").GetInt32().Should().BeGreaterThan(0);

        // 未启用 MES 的租户访问 MES 页面/接口仍返回 403
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom/page", wmsToken, new { page = 1, pageSize = 10 })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-orders?page=1&pageSize=10", wmsToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. 创建启用 MES 的新租户（enableMes: true），不重启宿主
        var createMesRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/tenants", superToken, new
        {
            name = "QA MES租户",
            code = "qa_mes",
            status = 1,
            enableMes = true,
            adminAccount = "mes_admin",
            adminPassword = "Mes@123",
            adminName = "MES管理员"
        }));
        createMesRes.StatusCode.Should().Be(HttpStatusCode.OK, await createMesRes.Content.ReadAsStringAsync());

        var (mesToken, _) = await LoginAsync(client, "qa_mes", "mes_admin", "Mes@123");

        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_material/page", mesToken, new { page = 1, pageSize = 10 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/oth_in/page", mesToken, new { page = 1, pageSize = 10 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/md_bom/page", mesToken, new { page = 1, pageSize = 10 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/mes/work-orders?page=1&pageSize=10", mesToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
