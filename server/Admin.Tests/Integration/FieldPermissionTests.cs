using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Runtime;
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

    private static PageConfig BuildPurchaseOrderConfig() => new()
    {
        Basic = new PageBasicConfig
        {
            Code = "purchase_order",
            Name = "采购单",
            Layout = "masterDetail",
            Audit = "none",
            OpenMode = "tab"
        },
        Header = new PageHeaderConfig
        {
            Columns = 2,
            Fields =
            [
                new FieldConfig { Code = "order_no", Label = "采购单号", DataType = "string", Length = 32, Control = "input", Required = true, Unique = true },
                new FieldConfig { Code = "supplier", Label = "供应商", DataType = "string", Length = 80, Control = "input", Required = true },
                new FieldConfig { Code = "secret_cost", Label = "内部成本", DataType = "decimal", Precision = 12, Scale = 2, Control = "decimal", Required = true },
                new FieldConfig { Code = "status", Label = "状态", DataType = "string", Length = 32, Control = "select", Source = new DataSourceRef { Type = "dict", DictCode = "po_status" } },
                new FieldConfig { Code = "remark", Label = "备注", DataType = "string", Length = 200, Control = "textarea" }
            ]
        },
        Details =
        [
            new DetailTableConfig
            {
                Code = "items",
                Title = "采购明细",
                AllowAdd = true,
                AllowDelete = true,
                Fields =
                [
                    new FieldConfig { Code = "item_name", Label = "物品名称", DataType = "string", Length = 100, Control = "input", Required = true },
                    new FieldConfig { Code = "qty", Label = "数量", DataType = "int", Control = "int", Required = true },
                    new FieldConfig { Code = "unit_price", Label = "单价", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal" },
                    new FieldConfig { Code = "cost_price", Label = "底价", DataType = "decimal", Precision = 10, Scale = 2, Control = "decimal", Required = true }
                ]
            }
        ],
        Menu = new PageMenuConfig { ParentId = "0", Sort = 1, Client = "All" }
    };

    private static async Task<long> CreateAndPublishPurchaseOrderAsync(HttpClient client, string token)
    {
        var createRes = await client.SendAsync(Authorized(HttpMethod.Post, "/api/v1/lc/pages", token, new
        {
            config = BuildPurchaseOrderConfig()
        }));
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
    public async Task GetAndPutRoleFieldPermissions_ShouldReturnHeaderAndDetailPathsValidateAndReplaceInTransaction()
    {
        using var app = new FieldPermAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var demoAdminToken = await LoginAndGetTokenAsync(client, "demo", "demo_admin", "Admin@123");

        var pageId = await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        long roleId;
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
                    Name = "无权限角色",
                    Code = "no_role_perm",
                    DataScope = DataScopeType.All,
                    Status = 1
                };
                await db.Insertable(new[] { role, noPermRole }).ExecuteCommandAsync();
                roleId = role.Id;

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
                    RoleId = noPermRole.Id
                }).ExecuteCommandAsync();
            }
        }

        // 1. 权限校验：无 system:role:* 权限返回 403
        var noPermToken = await LoginAndGetTokenAsync(client, "default", "no_role_perm_user", "Admin@123");
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{pageId}", noPermToken)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{pageId}", noPermToken, new
        {
            items = new[] { new { fieldPath = "header.supplier", mode = "ReadOnly" } }
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. 跨租户隔离
        (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{pageId}", demoAdminToken)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 3. 初始 GET 返回 header.{field} 与 details.{detailCode}.{field} 分组，默认 Editable
        var getInitRes = await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{pageId}", adminToken));
        getInitRes.StatusCode.Should().Be(HttpStatusCode.OK, await getInitRes.Content.ReadAsStringAsync());
        var initData = (await getInitRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        initData.GetProperty("pageId").GetString().Should().Be(pageId.ToString(CultureInfo.InvariantCulture));
        initData.GetProperty("pageCode").GetString().Should().Be("purchase_order");
        initData.GetProperty("pageName").GetString().Should().Be("采购单");

        var groups = initData.GetProperty("groups").EnumerateArray().ToList();
        groups.Should().HaveCount(2);

        var headerGroup = groups[0];
        headerGroup.GetProperty("role").GetInt32().Should().Be(1);
        var headerFields = headerGroup.GetProperty("fields").EnumerateArray().ToList();
        headerFields.Should().Contain(f =>
            f.GetProperty("fieldPath").GetString() == "header.order_no"
            && f.GetProperty("code").GetString() == "order_no"
            && f.GetProperty("label").GetString() == "采购单号"
            && f.GetProperty("dataType").GetString() == "string"
            && f.GetProperty("mode").GetString() == "Editable");

        var detailGroup = groups[1];
        detailGroup.GetProperty("role").GetInt32().Should().Be(2);
        detailGroup.GetProperty("tableCode").GetString().Should().Be("items");
        var detailFields = detailGroup.GetProperty("fields").EnumerateArray().ToList();
        detailFields.Should().Contain(f =>
            f.GetProperty("fieldPath").GetString() == "details.items.cost_price"
            && f.GetProperty("code").GetString() == "cost_price"
            && f.GetProperty("mode").GetString() == "Editable");

        // 4. 非法模式返回 400
        var badPutRes = await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{pageId}", adminToken, new
        {
            items = new[] { new { fieldPath = "header.secret_cost", mode = "Forbidden" } }
        }));
        badPutRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 5. PUT 事务覆盖保存 sys_field_perm (page_id)
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{pageId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "header.secret_cost", mode = "Hidden" },
                new { fieldPath = "header.supplier", mode = "ReadOnly" },
                new { fieldPath = "details.items.cost_price", mode = "Hidden" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleId}/field-perms/{pageId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "header.secret_cost", mode = "ReadOnly" },
                new { fieldPath = "details.items.unit_price", mode = "Hidden" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        var updatedGroups = (await (await client.SendAsync(Authorized(HttpMethod.Get, $"/api/v1/roles/{roleId}/field-perms/{pageId}", adminToken)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("groups").EnumerateArray().ToList();

        var updatedHeaderFields = updatedGroups[0].GetProperty("fields").EnumerateArray()
            .ToDictionary(x => x.GetProperty("fieldPath").GetString()!, x => x.GetProperty("mode").GetString()!);
        updatedHeaderFields["header.secret_cost"].Should().Be("ReadOnly");
        updatedHeaderFields["header.supplier"].Should().Be("Editable");

        var updatedDetailFields = updatedGroups[1].GetProperty("fields").EnumerateArray()
            .ToDictionary(x => x.GetProperty("fieldPath").GetString()!, x => x.GetProperty("mode").GetString()!);
        updatedDetailFields["details.items.unit_price"].Should().Be("Hidden");
        updatedDetailFields["details.items.cost_price"].Should().Be("Editable");

        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var activeCount = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM sys_field_perm WHERE role_id = @roleId AND page_id = @pageId AND is_deleted = 0",
                new SugarParameter("@roleId", roleId),
                new SugarParameter("@pageId", pageId)), CultureInfo.InvariantCulture);
            activeCount.Should().Be(2);

            var deletedCount = Convert.ToInt32(await db.Ado.GetScalarAsync(
                "SELECT COUNT(1) FROM sys_field_perm WHERE role_id = @roleId AND page_id = @pageId AND is_deleted = 1",
                new SugarParameter("@roleId", roleId),
                new SugarParameter("@pageId", pageId)), CultureInfo.InvariantCulture);
            deletedCount.Should().Be(3);
        }
    }

    [Fact]
    public async Task ServerFieldPermissionProvider_ShouldResolveMultiRoleUnionIgnoreDisabledAndInvalidateCacheOnPut()
    {
        using var app = new FieldPermAppFactory();
        var client = app.CreateClient();

        var adminToken = await LoginAndGetTokenAsync(client, "default", "admin", "Admin@123");
        var pageId = await CreateAndPublishPurchaseOrderAsync(client, adminToken);

        long tenantId, adminUserId, multiUserId, roleAId, roleBId, disabledRoleId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var defaultTenant = await db.Queryable<SysTenant>().FirstAsync(t => t.Code == "default" && !t.IsDeleted);
                tenantId = defaultTenant.Id;
                var rootOrg = await db.Queryable<SysOrg>().FirstAsync(o => o.TenantId == tenantId && !o.IsDeleted);
                var adminUser = await db.Queryable<SysUser>().FirstAsync(u => u.TenantId == tenantId && u.Account == "admin" && !u.IsDeleted);
                adminUserId = adminUser.Id;

                var roleA = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "角色A", Code = "union_a", DataScope = DataScopeType.All, Status = 1 };
                var roleB = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "角色B", Code = "union_b", DataScope = DataScopeType.All, Status = 1 };
                var disabledRole = new SysRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, Name = "停用角色", Code = "union_disabled", DataScope = DataScopeType.All, Status = 0 };
                await db.Insertable(new[] { roleA, roleB, disabledRole }).ExecuteCommandAsync();
                roleAId = roleA.Id;
                roleBId = roleB.Id;
                disabledRoleId = disabledRole.Id;

                var user = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    OrgId = rootOrg.Id,
                    Account = "multi_role_user",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                    Name = "多角色用户",
                    Status = 1
                };
                multiUserId = user.Id;
                await db.Insertable(user).ExecuteCommandAsync();
                await db.Insertable(new[]
                {
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = multiUserId, RoleId = roleAId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = multiUserId, RoleId = roleBId },
                    new SysUserRole { Id = SnowFlakeSingle.Instance.NextId(), TenantId = tenantId, UserId = multiUserId, RoleId = disabledRoleId }
                }).ExecuteCommandAsync();
            }
        }

        // 停用角色设为 Editable，必须被忽略
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{disabledRoleId}/field-perms/{pageId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "header.secret_cost", mode = "Editable" },
                new { fieldPath = "header.remark", mode = "Editable" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // roleA 全部 Hidden
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleAId}/field-perms/{pageId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "header.secret_cost", mode = "Hidden" },
                new { fieldPath = "header.supplier", mode = "Hidden" },
                new { fieldPath = "header.remark", mode = "Hidden" },
                new { fieldPath = "header.status", mode = "Hidden" },
                new { fieldPath = "details.items.cost_price", mode = "Hidden" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // roleB: secret_cost=ReadOnly, supplier=Editable, remark=Hidden, status未配置(默认Editable), items.cost_price=ReadOnly
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleBId}/field-perms/{pageId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "header.secret_cost", mode = "ReadOnly" },
                new { fieldPath = "header.supplier", mode = "Editable" },
                new { fieldPath = "header.remark", mode = "Hidden" },
                new { fieldPath = "details.items.cost_price", mode = "ReadOnly" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var provider = scope.ServiceProvider.GetRequiredService<IFieldPermissionProvider>();

            var adminFp = await provider.GetFieldPermissionsAsync(pageId, adminUserId, tenantId);
            adminFp.Should().BeEmpty();

            var fp1 = await provider.GetFieldPermissionsAsync(pageId, multiUserId, tenantId);
            fp1.Should().ContainKey("header.secret_cost").WhoseValue.Should().Be(FieldPermissionMode.ReadOnly);
            fp1.Should().ContainKey("header.remark").WhoseValue.Should().Be(FieldPermissionMode.Hidden);
            fp1.Should().ContainKey("details.items.cost_price").WhoseValue.Should().Be(FieldPermissionMode.ReadOnly);
            fp1.Should().NotContainKey("header.supplier");
            fp1.Should().NotContainKey("header.status");
        }

        // 立即更新 roleB 权限，验证缓存即时失效
        (await client.SendAsync(Authorized(HttpMethod.Put, $"/api/v1/roles/{roleBId}/field-perms/{pageId}", adminToken, new
        {
            items = new[]
            {
                new { fieldPath = "header.secret_cost", mode = "Editable" },
                new { fieldPath = "header.supplier", mode = "Editable" },
                new { fieldPath = "header.remark", mode = "ReadOnly" },
                new { fieldPath = "header.status", mode = "Hidden" },
                new { fieldPath = "details.items.cost_price", mode = "ReadOnly" }
            }
        }))).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = app.Factory.Services.CreateScope())
        {
            var provider = scope.ServiceProvider.GetRequiredService<IFieldPermissionProvider>();
            var fp2 = await provider.GetFieldPermissionsAsync(pageId, multiUserId, tenantId);
            fp2.Should().NotContainKey("header.secret_cost");
            fp2.Should().ContainKey("header.remark").WhoseValue.Should().Be(FieldPermissionMode.ReadOnly);
            fp2.Should().ContainKey("header.status").WhoseValue.Should().Be(FieldPermissionMode.Hidden);
        }
    }
}
