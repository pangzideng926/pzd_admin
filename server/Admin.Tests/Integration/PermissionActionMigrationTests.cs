using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Persistence;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class PermissionActionMigrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class AppHost : IDisposable
    {
        private readonly TestWebAppFactory _baseFactory = new();
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory { get; }

        public AppHost(bool seedOnStartup)
        {
            Factory = _baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, configBuilder) =>
                {
                    configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:SeedOnStartup"] = seedOnStartup ? "true" : "false"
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

    private static async Task<List<string>> GetMePermissionsAsync(HttpClient client, string token)
    {
        var res = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/auth/me", token));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("data").GetProperty("permissions")
            .EnumerateArray()
            .Select(x => x.GetString()!)
            .ToList();
    }

    [Fact]
    public async Task LegacyMigration_ShouldBeIdempotent_And_PreserveEquivalentEffectivePermissions()
    {
        using var app = new AppHost(seedOnStartup: false);
        var client = app.CreateClient();

        long tenantId;
        long pageId;
        var now = DateTime.UtcNow;

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                tenantId = SnowFlakeSingle.Instance.NextId();
                var orgId = SnowFlakeSingle.Instance.NextId();

                await db.Insertable(new SysTenant
                {
                    Id = tenantId,
                    Name = "迁移测试租户",
                    Code = "default",
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new SysOrg
                {
                    Id = orgId,
                    TenantId = tenantId,
                    ParentId = 0,
                    Name = "默认集团",
                    Code = "root",
                    Type = 1,
                    TreePath = $"/{orgId}/",
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                // 构造含旧权码的系统菜单 + 低代码页面菜单
                var sysDirId = SnowFlakeSingle.Instance.NextId();
                var userMenuId = SnowFlakeSingle.Instance.NextId();
                var userAddId = SnowFlakeSingle.Instance.NextId();
                var userEditId = SnowFlakeSingle.Instance.NextId();
                var userDelId = SnowFlakeSingle.Instance.NextId();
                var userResetId = SnowFlakeSingle.Instance.NextId();

                var tenantMenuId = SnowFlakeSingle.Instance.NextId();
                var tenantMenuAuthId = SnowFlakeSingle.Instance.NextId();

                var logMenuId = SnowFlakeSingle.Instance.NextId();
                var logExportId = SnowFlakeSingle.Instance.NextId();
                var logCleanId = SnowFlakeSingle.Instance.NextId();

                var lcPageMenuId = SnowFlakeSingle.Instance.NextId();
                var lcPageAddId = SnowFlakeSingle.Instance.NextId();
                var lcPageEditId = SnowFlakeSingle.Instance.NextId();
                var lcPageDelId = SnowFlakeSingle.Instance.NextId();
                var lcPagePubId = SnowFlakeSingle.Instance.NextId();

                pageId = SnowFlakeSingle.Instance.NextId();
                var migOrderMenuId = SnowFlakeSingle.Instance.NextId();
                var migOrderAddId = SnowFlakeSingle.Instance.NextId();
                var migOrderEditId = SnowFlakeSingle.Instance.NextId();
                var migOrderDelId = SnowFlakeSingle.Instance.NextId();
                var migOrderPrintId = SnowFlakeSingle.Instance.NextId();
                var migOrderConfirmId = SnowFlakeSingle.Instance.NextId();
                var migOrderAuditId = SnowFlakeSingle.Instance.NextId();
                var migOrderCloseId = SnowFlakeSingle.Instance.NextId();

                var legacyMenus = new List<SysMenu>
                {
                    new() { Id = sysDirId, ParentId = 0, Type = MenuType.Directory, Title = "系统管理", Path = "/system", Sort = 10, Visible = true, Client = MenuClient.Web },
                    new() { Id = userMenuId, ParentId = sysDirId, Type = MenuType.Menu, Title = "用户管理", Path = "/system/users", Component = "system/users", PermissionCode = "system:user:view", Sort = 1, Visible = true, Client = MenuClient.Web },
                    new() { Id = userAddId, ParentId = userMenuId, Type = MenuType.Button, Title = "新增用户", PermissionCode = "system:user:add", Sort = 1, Visible = false, Client = MenuClient.Web },
                    new() { Id = userEditId, ParentId = userMenuId, Type = MenuType.Button, Title = "编辑用户", PermissionCode = "system:user:edit", Sort = 2, Visible = false, Client = MenuClient.Web },
                    new() { Id = userDelId, ParentId = userMenuId, Type = MenuType.Button, Title = "删除用户", PermissionCode = "system:user:delete", Sort = 3, Visible = false, Client = MenuClient.Web },
                    new() { Id = userResetId, ParentId = userMenuId, Type = MenuType.Button, Title = "重置密码", PermissionCode = "system:user:resetPwd", Sort = 4, Visible = false, Client = MenuClient.Web },

                    new() { Id = tenantMenuId, ParentId = sysDirId, Type = MenuType.Menu, Title = "租户管理", Path = "/system/tenants", Component = "system/tenants", PermissionCode = "system:tenant:view", Sort = 2, Visible = true, Client = MenuClient.Web },
                    new() { Id = tenantMenuAuthId, ParentId = tenantMenuId, Type = MenuType.Button, Title = "授权菜单", PermissionCode = "system:tenant:menu", Sort = 1, Visible = false, Client = MenuClient.Web },

                    new() { Id = logMenuId, ParentId = sysDirId, Type = MenuType.Menu, Title = "日志管理", Path = "/system/logs", Component = "system/logs", PermissionCode = "system:log:view", Sort = 3, Visible = true, Client = MenuClient.Web },
                    new() { Id = logExportId, ParentId = logMenuId, Type = MenuType.Button, Title = "导出日志", PermissionCode = "system:log:export", Sort = 1, Visible = false, Client = MenuClient.Web },
                    new() { Id = logCleanId, ParentId = logMenuId, Type = MenuType.Button, Title = "清理日志", PermissionCode = "system:log:clean", Sort = 2, Visible = false, Client = MenuClient.Web },

                    new() { Id = lcPageMenuId, ParentId = sysDirId, Type = MenuType.Menu, Title = "页面配置", Path = "/lc/pages", Component = "lowcode/config", PermissionCode = "lowcode:page:view", Sort = 4, Visible = true, Client = MenuClient.Web },
                    new() { Id = lcPageAddId, ParentId = lcPageMenuId, Type = MenuType.Button, Title = "新增页面", PermissionCode = "lowcode:page:add", Sort = 1, Visible = false, Client = MenuClient.Web },
                    new() { Id = lcPageEditId, ParentId = lcPageMenuId, Type = MenuType.Button, Title = "编辑页面", PermissionCode = "lowcode:page:edit", Sort = 2, Visible = false, Client = MenuClient.Web },
                    new() { Id = lcPageDelId, ParentId = lcPageMenuId, Type = MenuType.Button, Title = "删除页面", PermissionCode = "lowcode:page:delete", Sort = 3, Visible = false, Client = MenuClient.Web },
                    new() { Id = lcPagePubId, ParentId = lcPageMenuId, Type = MenuType.Button, Title = "发布页面", PermissionCode = "lowcode:page:publish", Sort = 4, Visible = false, Client = MenuClient.Web },

                    new() { Id = migOrderMenuId, ParentId = sysDirId, Type = MenuType.Menu, Title = "迁移订单", Path = "/lc/mig_order", Component = "lowcode/runtime", PermissionCode = "lc:mig_order:view", LowCodeFormId = pageId, Sort = 5, Visible = true, Client = MenuClient.All },
                    new() { Id = migOrderAddId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "新增", PermissionCode = "lc:mig_order:add", LowCodeFormId = pageId, Sort = 1, Visible = false, Client = MenuClient.All },
                    new() { Id = migOrderEditId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "编辑", PermissionCode = "lc:mig_order:edit", LowCodeFormId = pageId, Sort = 2, Visible = false, Client = MenuClient.All },
                    new() { Id = migOrderDelId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "删除", PermissionCode = "lc:mig_order:delete", LowCodeFormId = pageId, Sort = 3, Visible = false, Client = MenuClient.All },
                    new() { Id = migOrderPrintId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "打印", PermissionCode = "lc:mig_order:print", LowCodeFormId = pageId, Sort = 4, Visible = false, Client = MenuClient.All },
                    new() { Id = migOrderConfirmId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "确认", PermissionCode = "lc:mig_order:confirm", LowCodeFormId = pageId, Sort = 5, Visible = false, Client = MenuClient.All },
                    new() { Id = migOrderAuditId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "审核", PermissionCode = "lc:mig_order:audit", LowCodeFormId = pageId, Sort = 6, Visible = false, Client = MenuClient.All },
                    new() { Id = migOrderCloseId, ParentId = migOrderMenuId, Type = MenuType.Button, Title = "关闭订单", PermissionCode = "lc:mig_order:action:close_order", LowCodeFormId = pageId, Sort = 7, Visible = false, Client = MenuClient.All }
                };
                await db.Insertable(legacyMenus).ExecuteCommandAsync();

                // 租户授权（排除平台菜单 system:tenant:* 与 system:log:clean）
                var tenantMenuIds = new[]
                {
                    sysDirId,
                    userMenuId, userAddId, userEditId, userDelId, userResetId,
                    logMenuId, logExportId,
                    lcPageMenuId, lcPageAddId, lcPageEditId, lcPageDelId, lcPagePubId,
                    migOrderMenuId, migOrderAddId, migOrderEditId, migOrderDelId, migOrderPrintId, migOrderConfirmId, migOrderAuditId, migOrderCloseId
                };
                await db.Insertable(tenantMenuIds.Select(mId => new SysTenantMenu
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    MenuId = mId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ToList()).ExecuteCommandAsync();

                // 旧版 lc_page / lc_page_version（不含 standalone 字段）
                var legacyPageJson = JsonSerializer.Serialize(new
                {
                    basic = new { code = "mig_order", name = "迁移订单", layout = "single", audit = "confirmAudit", openMode = "drawer" },
                    header = new { columns = 2, fields = new[] { new { code = "order_no", label = "单号", dataType = "string", control = "input" } } },
                    details = Array.Empty<object>(),
                    actions = new
                    {
                        builtin = new { add = true, edit = true, delete = true, import = false, export = false, print = true, confirm = true, audit = true },
                        custom = new[]
                        {
                            new { code = "close_order", label = "关闭订单", handler = "mark_urgent", multiple = true },
                            new { code = "soft_note", label = "普通备注", handler = "recalculate", multiple = false }
                        }
                    }
                }, JsonOptions);

                await db.Insertable(new LcPage
                {
                    Id = pageId,
                    TenantId = tenantId,
                    Code = "mig_order",
                    Name = "迁移订单",
                    Status = LcPageStatus.Published,
                    DraftJson = legacyPageJson,
                    PublishedVersion = 1,
                    PublishedAt = now,
                    MenuId = migOrderMenuId,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                await db.Insertable(new LcPageVersion
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    PageId = pageId,
                    Version = 1,
                    ConfigJson = legacyPageJson,
                    DdlJson = "[]",
                    PublishedBy = 1,
                    PublishedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                // 多类用户与角色：普通查阅员、操作员、仅确认员、仅审核员、独立动作用户
                var pwdHash = BCrypt.Net.BCrypt.HashPassword("Admin@123");
                await db.Insertable(new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = orgId,
                    Account = "admin",
                    PasswordHash = pwdHash,
                    Name = "租户管理员",
                    Status = 1,
                    IsTenantAdmin = true,
                    CreatedAt = now,
                    UpdatedAt = now
                }).ExecuteCommandAsync();

                async Task CreateUserWithMenusAsync(string account, string roleCode, params long[] menuIds)
                {
                    var rId = SnowFlakeSingle.Instance.NextId();
                    var uId = SnowFlakeSingle.Instance.NextId();
                    await db.Insertable(new SysRole
                    {
                        Id = rId,
                        TenantId = tenantId,
                        Name = roleCode,
                        Code = roleCode,
                        DataScope = DataScopeType.All,
                        Status = 1,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync();
                    await db.Insertable(new SysUser
                    {
                        Id = uId,
                        TenantId = tenantId,
                        OrgId = orgId,
                        Account = account,
                        PasswordHash = pwdHash,
                        Name = account,
                        Status = 1,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync();
                    await db.Insertable(new SysUserRole
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        UserId = uId,
                        RoleId = rId,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ExecuteCommandAsync();
                    await db.Insertable(menuIds.Select(mId => new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = rId,
                        MenuId = mId,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ToList()).ExecuteCommandAsync();
                }

                await CreateUserWithMenusAsync("mig_viewer", "r_viewer", userMenuId, logMenuId, lcPageMenuId, migOrderMenuId);
                await CreateUserWithMenusAsync("mig_operator", "r_operator", userMenuId, userAddId, userEditId, userResetId, migOrderMenuId, migOrderAddId, migOrderEditId, migOrderDelId, migOrderPrintId);
                await CreateUserWithMenusAsync("mig_confirmer", "r_confirmer", migOrderMenuId, migOrderConfirmId);
                await CreateUserWithMenusAsync("mig_auditor", "r_auditor", migOrderMenuId, migOrderAuditId);
                await CreateUserWithMenusAsync("mig_actor", "r_actor", migOrderMenuId, migOrderCloseId);
            }
        }

        // 1. 迁移前验证各用户旧权限码
        var viewerToken = await LoginAndGetTokenAsync(client, "default", "mig_viewer", "Admin@123");
        var operatorToken = await LoginAndGetTokenAsync(client, "default", "mig_operator", "Admin@123");
        var confirmerToken = await LoginAndGetTokenAsync(client, "default", "mig_confirmer", "Admin@123");
        var auditorToken = await LoginAndGetTokenAsync(client, "default", "mig_auditor", "Admin@123");
        var actorToken = await LoginAndGetTokenAsync(client, "default", "mig_actor", "Admin@123");
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        (await GetMePermissionsAsync(client, viewerToken)).Should().BeEquivalentTo(
            ["system:user:view", "system:log:view", "lowcode:page:view", "lc:mig_order:view"]);
        (await GetMePermissionsAsync(client, operatorToken)).Should().BeEquivalentTo(
            ["system:user:view", "system:user:add", "system:user:edit", "system:user:resetPwd", "lc:mig_order:view", "lc:mig_order:add", "lc:mig_order:edit", "lc:mig_order:delete", "lc:mig_order:print"]);
        (await GetMePermissionsAsync(client, confirmerToken)).Should().BeEquivalentTo(
            ["lc:mig_order:view", "lc:mig_order:confirm"]);
        (await GetMePermissionsAsync(client, auditorToken)).Should().BeEquivalentTo(
            ["lc:mig_order:view", "lc:mig_order:audit"]);
        (await GetMePermissionsAsync(client, actorToken)).Should().BeEquivalentTo(
            ["lc:mig_order:view", "lc:mig_order:action:close_order"]);

        // 2. 执行第一次迁移，随后再次执行（验证 100% 幂等）
        int menuCountAfter1;
        int tenantMenuCountAfter1;
        int roleMenuCountAfter1;

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();

            await PermissionActionMigrator.MigrateAsync(db);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                menuCountAfter1 = await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync();
                tenantMenuCountAfter1 = await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync();
                roleMenuCountAfter1 = await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync();
            }

            // 二次调用：完全幂等
            await PermissionActionMigrator.MigrateAsync(db);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                (await db.Queryable<SysMenu>().Where(m => !m.IsDeleted).CountAsync()).Should().Be(menuCountAfter1);
                (await db.Queryable<SysTenantMenu>().Where(tm => !tm.IsDeleted).CountAsync()).Should().Be(tenantMenuCountAfter1);
                (await db.Queryable<SysRoleMenu>().Where(rm => !rm.IsDeleted).CountAsync()).Should().Be(roleMenuCountAfter1);

                var allCodes = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null)
                    .Select(m => m.PermissionCode!)
                    .ToListAsync();

                allCodes.Should().NotContain(c =>
                    c.EndsWith(":view", StringComparison.Ordinal) ||
                    c.EndsWith(":list", StringComparison.Ordinal) ||
                    c.EndsWith(":add", StringComparison.Ordinal) ||
                    c.EndsWith(":edit", StringComparison.Ordinal) ||
                    c.EndsWith(":print", StringComparison.Ordinal) ||
                    c.EndsWith(":confirm", StringComparison.Ordinal) ||
                    c.EndsWith(":resetPwd", StringComparison.Ordinal) ||
                    c.EndsWith(":menu", StringComparison.Ordinal) ||
                    c.EndsWith(":clean", StringComparison.Ordinal) ||
                    c.EndsWith(":publish", StringComparison.Ordinal));

                // 验证 lc_page & lc_page_version 中 close_order 被标为 standalone: true，而 soft_note 保持非 standalone
                var pageRow = await db.Queryable<LcPage>().Where(p => p.Id == pageId).FirstAsync();
                var versionRow = await db.Queryable<LcPageVersion>().Where(v => v.PageId == pageId).FirstAsync();
                foreach (var rawJson in new[] { pageRow.DraftJson, versionRow.ConfigJson })
                {
                    var cfg = JsonSerializer.Deserialize<PageConfig>(rawJson, new JsonSerializerOptions(JsonOptions) { PropertyNameCaseInsensitive = true })!;
                    cfg.Actions!.Custom!.Single(a => a.Code == "close_order").Standalone.Should().BeTrue();
                    cfg.Actions!.Custom!.Single(a => a.Code == "soft_note").Standalone.Should().BeFalse();
                }
            }

            PermissionCacheKeys.BumpGlobalVersion(cache);
            PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        }

        // 3. 验证迁移后同一用户的有效权限逐项等价
        (await GetMePermissionsAsync(client, viewerToken)).Should().BeEquivalentTo(
            ["system:user:select", "system:log:select", "lowcode:page:select", "lc:mig_order:select"]);

        (await GetMePermissionsAsync(client, operatorToken)).Should().BeEquivalentTo(
            ["system:user:select", "system:user:create", "system:user:update", "system:user:other", "lc:mig_order:select", "lc:mig_order:create", "lc:mig_order:update", "lc:mig_order:delete", "lc:mig_order:other"]);

        (await GetMePermissionsAsync(client, confirmerToken)).Should().BeEquivalentTo(
            ["lc:mig_order:select", "lc:mig_order:audit", "lc:mig_order:unaudit"]);

        (await GetMePermissionsAsync(client, auditorToken)).Should().BeEquivalentTo(
            ["lc:mig_order:select", "lc:mig_order:audit", "lc:mig_order:unaudit"]);

        (await GetMePermissionsAsync(client, actorToken)).Should().BeEquivalentTo(
            ["lc:mig_order:select", "lc:mig_order:other", "lc:mig_order:action:close_order"]);

        // 租户管理员不得越权获得 system:log:other 或 system:tenant:*
        var adminPerms = await GetMePermissionsAsync(client, adminToken);
        adminPerms.Should().NotContain("system:log:other");
        adminPerms.Should().NotContain(p => p.StartsWith("system:tenant:", StringComparison.Ordinal));
        adminPerms.Should().Contain(["system:user:other", "lowcode:page:other", "lc:mig_order:audit", "lc:mig_order:unaudit", "lc:mig_order:other", "lc:mig_order:action:close_order"]);
    }

    [Fact]
    public async Task ActionsDictionary_StandaloneDualCheck_AuditUnauditSeparation_And_PagePublish_ShouldEnforceContracts()
    {
        using var app = new AppHost(seedOnStartup: true);
        var client = app.CreateClient();

        var superToken = await LoginAndGetTokenAsync(client, "default", "superadmin", "Admin@123");
        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");

        // 1. GET /api/v1/actions 需登录，返回按 sort 排序的 9 个内置动作
        (await client.GetAsync("/api/v1/actions")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var actionsRes = await client.SendAsync(Authorized(HttpMethod.Get, "/api/v1/actions", adminToken));
        actionsRes.StatusCode.Should().Be(HttpStatusCode.OK, await actionsRes.Content.ReadAsStringAsync());
        var actionsData = (await actionsRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data")
            .EnumerateArray().ToList();

        actionsData.Select(x => x.GetProperty("code").GetString()!).Should().Equal(
            "select", "create", "update", "delete", "import", "export", "audit", "unaudit", "other");
        actionsData.Should().AllSatisfy(x => x.GetProperty("isBuiltin").GetBoolean().Should().BeTrue());

        // 非超管 POST /api/v1/actions => 403；超管可增改删自定义动作，且不可删除内置动作
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/actions", adminToken, new
        {
            code = "approve_l2",
            name = "二级审批",
            sort = 10,
            description = "扩展动作"
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var createActRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/actions", superToken, new
        {
            code = "approve_l2",
            name = "二级审批",
            sort = 10,
            description = "扩展动作"
        }));
        createActRes.StatusCode.Should().Be(HttpStatusCode.OK, await createActRes.Content.ReadAsStringAsync());
        var customActId = (await createActRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var builtinSelectId = actionsData.First(x => x.GetProperty("code").GetString() == "select").GetProperty("id").GetString()!;
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/actions/{builtinSelectId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.SendAsync(Authorized(HttpMethod.Delete, $"/api/v1/actions/{customActId}", superToken)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. 发布低代码页面：验证 PagePublishService 仅生成 9 动作及 standalone == true 的 action:{code}
        var pageConfig = new PageConfig
        {
            Basic = new PageBasicConfig
            {
                Code = "perm_order",
                Name = "权限测试单",
                Layout = "single",
                Audit = "confirmAudit",
                OpenMode = "drawer"
            },
            Header = new PageHeaderConfig
            {
                Columns = 2,
                Fields =
                [
                    new FieldConfig { Code = "order_no", Label = "单号", DataType = "string", Length = 50, Control = "input", Required = true },
                    new FieldConfig { Code = "is_urgent", Label = "是否加急", DataType = "bool", Control = "switch" },
                    new FieldConfig { Code = "amount", Label = "金额", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal" }
                ]
            },
            Details = [],
            Actions = new PageActionsConfig
            {
                Builtin = new BuiltinActionsConfig
                {
                    Add = true,
                    Edit = true,
                    Delete = true,
                    Import = true,
                    Export = true,
                    Print = true,
                    Confirm = true,
                    Audit = true
                },
                Custom =
                [
                    new CustomActionConfig
                    {
                        Code = "normal_act",
                        Label = "普通操作",
                        Handler = "mark_urgent",
                        Multiple = true,
                        Standalone = false
                    },
                    new CustomActionConfig
                    {
                        Code = "strict_act",
                        Label = "独立受控操作",
                        Handler = "recalculate",
                        Multiple = true,
                        Standalone = true
                    }
                ]
            }
        };

        var createPageRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", adminToken, new { config = pageConfig }));
        createPageRes.StatusCode.Should().Be(HttpStatusCode.OK, await createPageRes.Content.ReadAsStringAsync());
        var pageId = (await createPageRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        var publishRes = await client.SendAsync(Authorized(HttpMethod.Post, $"/api/v1/lc/pages/{pageId}/publish", adminToken, new { confirmDestructive = false }));
        publishRes.StatusCode.Should().Be(HttpStatusCode.OK, await publishRes.Content.ReadAsStringAsync());

        // 创建测试单据
        var recRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order", adminToken, new
        {
            order_no = "PO-PERM-1",
            is_urgent = false,
            amount = 100m
        }));
        recRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var recordId = (await recRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetString()!;

        // 校验生成的菜单按钮以及构造 4 个测试角色用户
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var tenantId = (await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted)).Id;
                var orgId = (await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && o.ParentId == 0 && !o.IsDeleted)).Id;

                var pageMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted && m.PermissionCode != null && m.PermissionCode.StartsWith("lc:perm_order:"))
                    .ToListAsync();

                var codes = pageMenus.Select(m => m.PermissionCode!).ToList();
                codes.Should().BeEquivalentTo(
                [
                    "lc:perm_order:select",
                    "lc:perm_order:create",
                    "lc:perm_order:update",
                    "lc:perm_order:delete",
                    "lc:perm_order:import",
                    "lc:perm_order:export",
                    "lc:perm_order:audit",
                    "lc:perm_order:unaudit",
                    "lc:perm_order:other",
                    "lc:perm_order:action:strict_act"
                ]);
                codes.Should().NotContain("lc:perm_order:action:normal_act");
                codes.Should().NotContain(c => c.EndsWith(":view") || c.EndsWith(":add") || c.EndsWith(":edit") || c.EndsWith(":print") || c.EndsWith(":confirm"));

                var byCode = pageMenus.ToDictionary(m => m.PermissionCode!, m => m.Id, StringComparer.Ordinal);
                var pwdHash = BCrypt.Net.BCrypt.HashPassword("Admin@123");

                async Task SeedRoleUserAsync(string account, params string[] permCodes)
                {
                    var rId = SnowFlakeSingle.Instance.NextId();
                    var uId = SnowFlakeSingle.Instance.NextId();
                    await db.Insertable(new SysRole { Id = rId, TenantId = tenantId, Name = account, Code = account, DataScope = DataScopeType.All, Status = 1 }).ExecuteCommandAsync();
                    await db.Insertable(new SysUser { Id = uId, TenantId = tenantId, OrgId = orgId, Account = account, PasswordHash = pwdHash, Name = account, Status = 1 }).ExecuteCommandAsync();
                    await db.Insertable(new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = uId, RoleId = rId }).ExecuteCommandAsync();
                    await db.Insertable(permCodes.Select(pc => new SysRoleMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        RoleId = rId,
                        MenuId = byCode[pc]
                    }).ToList()).ExecuteCommandAsync();
                }

                await SeedRoleUserAsync("only_other_user", "lc:perm_order:select", "lc:perm_order:other");
                await SeedRoleUserAsync("only_action_user", "lc:perm_order:select", "lc:perm_order:action:strict_act");
                await SeedRoleUserAsync("both_action_user", "lc:perm_order:select", "lc:perm_order:other", "lc:perm_order:action:strict_act");
                await SeedRoleUserAsync("only_audit_user", "lc:perm_order:select", "lc:perm_order:audit");
                await SeedRoleUserAsync("only_unaudit_user", "lc:perm_order:select", "lc:perm_order:unaudit");
            }
        }

        var onlyOtherToken = await LoginAndGetTokenAsync(client, "default", "only_other_user", "Admin@123");
        var onlyActionToken = await LoginAndGetTokenAsync(client, "default", "only_action_user", "Admin@123");
        var bothActionToken = await LoginAndGetTokenAsync(client, "default", "both_action_user", "Admin@123");
        var onlyAuditToken = await LoginAndGetTokenAsync(client, "default", "only_audit_user", "Admin@123");
        var onlyUnauditToken = await LoginAndGetTokenAsync(client, "default", "only_unaudit_user", "Admin@123");

        // 3. standalone = false：仅有 other 即可执行；无 other（仅有 strict action）返回 403
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/actions/normal_act", onlyOtherToken, new { ids = new[] { recordId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/actions/normal_act", onlyActionToken, new { ids = new[] { recordId } })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 4. standalone = true：仅有 other 返回 403；仅有 action:{code} 返回 403；同时持有两者返回 200
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/actions/strict_act", onlyOtherToken, new { ids = new[] { recordId } })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/actions/strict_act", onlyActionToken, new { ids = new[] { recordId } })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/actions/strict_act", bothActionToken, new { ids = new[] { recordId } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 5. 状态流转 audit / unaudit 严格分离：
        // only_unaudit_user 尝试正向确认 0->1 返回 403
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/status", onlyUnauditToken, new { ids = new[] { recordId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // only_audit_user 正向确认 0->1 与审核 1->2 返回 200
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/status", onlyAuditToken, new { ids = new[] { recordId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/status", onlyAuditToken, new { ids = new[] { recordId }, to = 2 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // only_audit_user 无 unaudit 权限做反审核 2->1 返回 403！
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/status", onlyAuditToken, new { ids = new[] { recordId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // only_unaudit_user 反审核 2->1 与取消确认 1->0 返回 200
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/status", onlyUnauditToken, new { ids = new[] { recordId }, to = 1 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/perm_order/status", onlyUnauditToken, new { ids = new[] { recordId }, to = 0 })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
