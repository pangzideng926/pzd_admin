using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Auth.Entities;
using Admin.Server.Features.System.Dicts;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Posts;
using Admin.Server.Features.System.Roles;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users;
using Admin.Server.Features.System.Users.Entities;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Integration;

public sealed class OrgIamTests
{
    private static readonly JsonSerializerOptions JsonOptions = AdminJsonOptions.Default;

    private sealed class OrgIamWebAppFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly SqliteConnection _keepAliveConnection;

        public OrgIamWebAppFactory()
        {
            var dbName = $"org_iam_test_{Guid.NewGuid():N}";
            _connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
            _keepAliveConnection = new SqliteConnection(_connectionString);
            _keepAliveConnection.Open();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Database:DbType"] = "Sqlite",
                    ["Database:ConnectionString"] = _connectionString,
                    ["Database:EnableSqlLog"] = "false",
                    ["Database:SeedOnStartup"] = "false"
                });
            });

            builder.ConfigureServices(services =>
            {
                services.AddOrgIamServices();

                // If Program.cs has not yet registered concrete ServerPermissionProvider / ServerTokenValidator
                // (e.g., prior to merging AuthTenant branch), wire compatible test implementations.
                if (services.Any(s => s.ServiceType == typeof(IPermissionProvider)
                    && s.ImplementationType == typeof(EmptyPermissionProvider)))
                {
                    services.Replace(ServiceDescriptor.Scoped<IPermissionProvider, TestPermissionProvider>());
                }

                if (services.Any(s => s.ServiceType == typeof(ITokenValidator)
                    && s.ImplementationType == typeof(DefaultTokenValidator)))
                {
                    services.Replace(ServiceDescriptor.Scoped<ITokenValidator, TestTokenValidator>());
                }
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _keepAliveConnection.Dispose();
            }
        }
    }

    private sealed class TestPermissionProvider(
        ISqlSugarClient db,
        IMemoryCache cache,
        ICurrentTenant currentTenant) : IPermissionProvider
    {
        public async Task<IReadOnlySet<string>> GetPermissionsAsync(
            long userId,
            long tenantId,
            CancellationToken ct = default)
        {
            var permVerGlobal = cache.GetOrCreate("perm-ver:global", _ => 1);
            var permVerTenant = cache.GetOrCreate($"perm-ver:{tenantId}", _ => 1);
            var key = $"perm:{tenantId}:{permVerGlobal}:{permVerTenant}:{userId}";

            if (cache.TryGetValue(key, out HashSet<string>? cached) && cached is not null)
            {
                return cached;
            }

            using var _ = currentTenant.TenantId == tenantId ? null : currentTenant.Change(tenantId);
            using var __ = db.WithoutDataScopeFilter();

            var codes = await db.Queryable<SysUserRole>()
                .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id)
                .InnerJoin<SysRoleMenu>((ur, r, rm) => r.Id == rm.RoleId)
                .InnerJoin<SysTenantMenu>((ur, r, rm, tm) => rm.MenuId == tm.MenuId && tm.TenantId == tenantId)
                .InnerJoin<SysMenu>((ur, r, rm, tm, m) => rm.MenuId == m.Id)
                .Where((ur, r, rm, tm, m) =>
                    ur.UserId == userId
                    && ur.TenantId == tenantId
                    && r.TenantId == tenantId
                    && r.Status == 1
                    && m.PermissionCode != null
                    && m.PermissionCode != "")
                .Select((ur, r, rm, tm, m) => m.PermissionCode!)
                .Distinct()
                .ToListAsync(ct);

            var result = new HashSet<string>(codes, StringComparer.Ordinal);
            cache.Set(key, result, TimeSpan.FromMinutes(30));
            return result;
        }
    }

    private sealed class TestTokenValidator(
        ISqlSugarClient db,
        IMemoryCache cache) : ITokenValidator
    {
        public async Task<TokenValidationResult> ValidateAsync(ClaimsPrincipal principal, CancellationToken ct = default)
        {
            var sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!long.TryParse(sub, out var userId))
            {
                return TokenValidationResult.Invalid("Invalid sub");
            }

            var iatRaw = principal.FindFirstValue(JwtRegisteredClaimNames.Iat);
            if (!long.TryParse(iatRaw, out var iatSeconds))
            {
                return TokenValidationResult.Invalid("Invalid iat");
            }

            var issuedAt = DateTimeOffset.FromUnixTimeSeconds(iatSeconds).UtcDateTime;
            var client = principal.FindFirstValue("client") ?? AuthClients.Web;

            if (cache.TryGetValue($"token-cutoff:{userId}:{client}", out DateTime cutoff) && issuedAt < cutoff)
            {
                return TokenValidationResult.Invalid("Client session terminated");
            }

            using var _ = db.WithoutTenantFilter();
            using var __ = db.WithoutDataScopeFilter();

            var user = await db.Queryable<SysUser>().Where(u => u.Id == userId).FirstAsync(ct);
            if (user is null || user.Status != 1)
            {
                return TokenValidationResult.Invalid("User inactive");
            }

            if (user.TokenInvalidBefore.HasValue && issuedAt < user.TokenInvalidBefore.Value)
            {
                return TokenValidationResult.Invalid("Token invalidated");
            }

            var tenant = await db.Queryable<SysTenant>().Where(t => t.Id == user.TenantId).FirstAsync(ct);
            if (tenant is null || tenant.Status != 1 || (tenant.ExpireAt.HasValue && tenant.ExpireAt.Value <= DateTime.UtcNow))
            {
                return TokenValidationResult.Invalid("Tenant inactive or expired");
            }

            return TokenValidationResult.Valid();
        }
    }

    private sealed record SeedTenantResult(
        long TenantId,
        long RootOrgId,
        long AdminUserId,
        string AdminToken);

    private static async Task<SeedTenantResult> SeedTenantWithAdminAsync(
        IServiceProvider services,
        string code,
        long tenantId,
        long adminUserId,
        long rootOrgId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var jwtService = scope.ServiceProvider.GetRequiredService<JwtTokenService>();

        await db.Insertable(new SysTenant
        {
            Id = tenantId,
            Name = $"Tenant-{code}",
            Code = code,
            Status = 1,
            AdminUserId = adminUserId
        }).ExecuteCommandAsync();

        using (tenantCtx.Change(tenantId))
        using (db.WithoutDataScopeFilter())
        {
            await db.Insertable(new SysOrg
            {
                Id = rootOrgId,
                ParentId = 0,
                Name = $"{code}-总公司",
                Code = $"{code}_ROOT",
                Type = 1,
                Sort = 1,
                TreePath = $"/{rootOrgId}/",
                Status = 1
            }).ExecuteCommandAsync();

            await db.Insertable(new SysUser
            {
                Id = adminUserId,
                OrgId = rootOrgId,
                Account = $"{code}_admin",
                PasswordHash = BCrypt.Net.BCrypt.HashPassword("Admin@123"),
                Name = $"{code}管理员",
                Status = 1,
                IsTenantAdmin = true
            }).ExecuteCommandAsync();
        }

        var token = jwtService.CreateAccessToken(new JwtUserClaims(
            UserId: adminUserId,
            TenantId: tenantId,
            OrgId: rootOrgId,
            Account: $"{code}_admin",
            Client: AuthClients.Web,
            IsSuperAdmin: false,
            IsTenantAdmin: true)).Token;

        return new SeedTenantResult(tenantId, rootOrgId, adminUserId, token);
    }

    private static HttpClient CreateAuthedClient(WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<T> ReadOkDataAsync<T>(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<ApiResult<T>>(JsonOptions);
        result.Should().NotBeNull();
        result!.Code.Should().Be(0);
        return result.Data!;
    }

    [Fact]
    public async Task OrgTreeCrud_MoveAndDeleteGuards_ShouldEnforceTreePathIntegrity()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenant = await SeedTenantWithAdminAsync(factory.Services, "orgtest", 1001, 2001, 3001);
        var client = CreateAuthedClient(factory, tenant.AdminToken);

        // Create Root A, Child B under A, Grandchild C under B, Sibling Root D
        var orgA = await ReadOkDataAsync<OrgTreeNode>(await client.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = 0,
            Name = "集团A",
            Code = "ORG_A",
            Type = 1,
            Sort = 1,
            Status = 1
        }, JsonOptions));
        orgA.TreePath.Should().Be($"/{orgA.Id}/");

        var orgB = await ReadOkDataAsync<OrgTreeNode>(await client.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = orgA.Id,
            Name = "分公司B",
            Code = "ORG_B",
            Type = 1,
            Sort = 1,
            Status = 1
        }, JsonOptions));
        orgB.TreePath.Should().Be($"/{orgA.Id}/{orgB.Id}/");

        var orgC = await ReadOkDataAsync<OrgTreeNode>(await client.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = orgB.Id,
            Name = "研发部C",
            Code = "ORG_C",
            Type = 2,
            Sort = 1,
            Status = 1
        }, JsonOptions));
        orgC.TreePath.Should().Be($"/{orgA.Id}/{orgB.Id}/{orgC.Id}/");

        var orgD = await ReadOkDataAsync<OrgTreeNode>(await client.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = 0,
            Name = "集团D",
            Code = "ORG_D",
            Type = 1,
            Sort = 2,
            Status = 1
        }, JsonOptions));
        orgD.TreePath.Should().Be($"/{orgD.Id}/");

        // GET tree + keyword filter preserving ancestors
        var tree = await ReadOkDataAsync<List<OrgTreeNode>>(await client.GetAsync("/api/v1/orgs/tree?keyword=研发部C"));
        tree.Should().ContainSingle(n => n.Id == orgA.Id);
        tree[0].Children.Should().ContainSingle(n => n.Id == orgB.Id);
        tree[0].Children![0].Children.Should().ContainSingle(n => n.Id == orgC.Id);

        // Prevent moving A to itself
        var selfMoveRes = await client.PutAsJsonAsync($"/api/v1/orgs/{orgA.Id}", new OrgSaveRequest
        {
            ParentId = orgA.Id,
            Name = orgA.Name,
            Code = orgA.Code,
            Type = orgA.Type,
            Sort = orgA.Sort,
            Status = orgA.Status
        }, JsonOptions);
        selfMoveRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Prevent moving A under its descendant C
        var cycleMoveRes = await client.PutAsJsonAsync($"/api/v1/orgs/{orgA.Id}", new OrgSaveRequest
        {
            ParentId = orgC.Id,
            Name = orgA.Name,
            Code = orgA.Code,
            Type = orgA.Type,
            Sort = orgA.Sort,
            Status = orgA.Status
        }, JsonOptions);
        cycleMoveRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Move B under D -> must update B AND descendant C TreePaths
        var movedB = await ReadOkDataAsync<OrgTreeNode>(await client.PutAsJsonAsync($"/api/v1/orgs/{orgB.Id}", new OrgSaveRequest
        {
            ParentId = orgD.Id,
            Name = orgB.Name,
            Code = orgB.Code,
            Type = orgB.Type,
            Sort = orgB.Sort,
            Status = orgB.Status
        }, JsonOptions));
        movedB.TreePath.Should().Be($"/{orgD.Id}/{orgB.Id}/");

        var fetchedC = await ReadOkDataAsync<OrgTreeNode>(await client.GetAsync($"/api/v1/orgs/{orgC.Id}"));
        fetchedC.TreePath.Should().Be($"/{orgD.Id}/{orgB.Id}/{orgC.Id}/");

        // Cannot delete D while it has child B
        var deleteParentRes = await client.DeleteAsync($"/api/v1/orgs/{orgD.Id}");
        deleteParentRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Create a user in C -> cannot delete C while it has users
        var createdUser = await ReadOkDataAsync<UserDto>(await client.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgC.Id,
            Account = "emp_c",
            Password = "Password@123",
            Name = "员工C",
            Status = 1
        }, JsonOptions));

        var deleteOrgWithUserRes = await client.DeleteAsync($"/api/v1/orgs/{orgC.Id}");
        deleteOrgWithUserRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Delete user, then delete C -> B -> D succeeds
        (await client.DeleteAsync($"/api/v1/users/{createdUser.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"/api/v1/orgs/{orgC.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"/api/v1/orgs/{orgB.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"/api/v1/orgs/{orgD.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UsersQuery_ShouldEnforceAllFiveDataScopesAndMultiRoleUnions_OverHttp()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenant = await SeedTenantWithAdminAsync(factory.Services, "dstest", 1002, 2002, 3002);
        var adminClient = CreateAuthedClient(factory, tenant.AdminToken);

        // Orgs: orgBranch (under root) -> orgTeam (under branch), and orgSibling (under root)
        var orgBranch = await ReadOkDataAsync<OrgTreeNode>(await adminClient.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = tenant.RootOrgId,
            Name = "华东区",
            Code = "BRANCH_EAST",
            Type = 1,
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var orgTeam = await ReadOkDataAsync<OrgTreeNode>(await adminClient.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = orgBranch.Id,
            Name = "华东研发组",
            Code = "TEAM_EAST_DEV",
            Type = 2,
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var orgSibling = await ReadOkDataAsync<OrgTreeNode>(await adminClient.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = tenant.RootOrgId,
            Name = "华南区",
            Code = "BRANCH_SOUTH",
            Type = 1,
            Sort = 2,
            Status = 1
        }, JsonOptions));

        // Seed menus for user:view and user:add in sys_menu & sys_tenant_menu
        const long menuUserViewId = 9001;
        const long menuUserAddId = 9002;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            await db.Insertable(new List<SysMenu>
            {
                new() { Id = menuUserViewId, ParentId = 0, Type = MenuType.Button, Title = "查看用户", PermissionCode = "system:user:select" },
                new() { Id = menuUserAddId, ParentId = 0, Type = MenuType.Button, Title = "新增用户", PermissionCode = "system:user:create" }
            }).ExecuteCommandAsync();

            using (tenantCtx.Change(tenant.TenantId))
            {
                await db.Insertable(new List<SysTenantMenu>
                {
                    new() { MenuId = menuUserViewId },
                    new() { MenuId = menuUserAddId }
                }).ExecuteCommandAsync();
            }
        }

        // Create roles for each DataScope mode
        var roleAll = await ReadOkDataAsync<RoleDto>(await adminClient.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "全部范围",
            Code = "R_ALL",
            DataScope = DataScopeType.All,
            Status = 1,
            MenuIds = [menuUserViewId]
        }, JsonOptions));

        var roleOrgAndChildren = await ReadOkDataAsync<RoleDto>(await adminClient.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "本部门及下级",
            Code = "R_ORG_CHILDREN",
            DataScope = DataScopeType.OrgAndChildren,
            Status = 1,
            MenuIds = [menuUserViewId]
        }, JsonOptions));

        var roleOrg = await ReadOkDataAsync<RoleDto>(await adminClient.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "本部门",
            Code = "R_ORG",
            DataScope = DataScopeType.Org,
            Status = 1,
            MenuIds = [menuUserViewId]
        }, JsonOptions));

        var roleSelf = await ReadOkDataAsync<RoleDto>(await adminClient.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "本人",
            Code = "R_SELF",
            DataScope = DataScopeType.Self,
            Status = 1,
            MenuIds = [menuUserViewId]
        }, JsonOptions));

        var roleCustom = await ReadOkDataAsync<RoleDto>(await adminClient.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "自定义华南",
            Code = "R_CUSTOM",
            DataScope = DataScopeType.Custom,
            Status = 1,
            MenuIds = [menuUserViewId],
            OrgIds = [orgSibling.Id]
        }, JsonOptions));

        // Create actor in orgBranch
        var actor = await ReadOkDataAsync<UserDto>(await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgBranch.Id,
            Account = "actor_east",
            Password = "Password@123",
            Name = "测试人",
            Status = 1,
            RoleIds = [roleSelf.Id]
        }, JsonOptions));

        // Seed 3 users created by admin across orgBranch, orgTeam, orgSibling
        var uBranchByAdmin = await ReadOkDataAsync<UserDto>(await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgBranch.Id,
            Account = "u_branch_admin",
            Password = "Password@123",
            Name = "华东员工",
            Status = 1
        }, JsonOptions));

        var uTeamByAdmin = await ReadOkDataAsync<UserDto>(await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgTeam.Id,
            Account = "u_team_admin",
            Password = "Password@123",
            Name = "华东组员",
            Status = 1
        }, JsonOptions));

        var uSiblingByAdmin = await ReadOkDataAsync<UserDto>(await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgSibling.Id,
            Account = "u_sibling_admin",
            Password = "Password@123",
            Name = "华南员工",
            Status = 1
        }, JsonOptions));

        // Seed 1 user in orgSibling created by actor (so Self sees it!)
        long uSiblingByActorId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(tenant.TenantId))
            using (db.WithoutDataScopeFilter())
            {
                var u = new SysUser
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    OrgId = orgSibling.Id,
                    Account = "u_sibling_actor",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("Password@123"),
                    Name = "华南自建",
                    Status = 1,
                    CreatedBy = actor.Id
                };
                await db.Insertable(u).ExecuteCommandAsync();
                uSiblingByActorId = u.Id;
            }
        }

        string actorToken;
        using (var scope = factory.Services.CreateScope())
        {
            var jwtService = scope.ServiceProvider.GetRequiredService<JwtTokenService>();
            actorToken = jwtService.CreateAccessToken(new JwtUserClaims(
                actor.Id,
                tenant.TenantId,
                orgBranch.Id,
                actor.Account,
                AuthClients.Web,
                IsSuperAdmin: false,
                IsTenantAdmin: false)).Token;
        }

        var actorClient = CreateAuthedClient(factory, actorToken);

        async Task<List<string>> QueryAccountsAsync(string query = "")
        {
            var page = await ReadOkDataAsync<PagedResult<UserDto>>(
                await actorClient.GetAsync($"/api/v1/users?page=1&pageSize=50{query}"));
            return page.Items.Select(x => x.Account).ToList();
        }

        async Task SetActorRolesAsync(params long[] roleIds)
        {
            await ReadOkDataAsync<UserDto>(await adminClient.PutAsJsonAsync($"/api/v1/users/{actor.Id}", new UserSaveRequest
            {
                OrgId = orgBranch.Id,
                Account = actor.Account,
                Name = actor.Name,
                Status = 1,
                RoleIds = roleIds.ToList()
            }, JsonOptions));
        }

        // 1. Self
        var selfAccounts = await QueryAccountsAsync();
        selfAccounts.Should().BeEquivalentTo(["u_sibling_actor"]);

        // 2. Org (orgBranch only) -> cache invalidated automatically by PUT /api/v1/users/{id}!
        await SetActorRolesAsync(roleOrg.Id);
        var orgAccounts = await QueryAccountsAsync();
        orgAccounts.Should().BeEquivalentTo(["actor_east", "u_branch_admin"]);

        // 3. OrgAndChildren (orgBranch + orgTeam)
        await SetActorRolesAsync(roleOrgAndChildren.Id);
        var orgChildrenAccounts = await QueryAccountsAsync();
        orgChildrenAccounts.Should().BeEquivalentTo(["actor_east", "u_branch_admin", "u_team_admin"]);

        // 3b. Query with orgId subtree filter
        var filteredSubtree = await QueryAccountsAsync($"&orgId={orgTeam.Id}");
        filteredSubtree.Should().BeEquivalentTo(["u_team_admin"]);

        // 4. Custom (orgSibling)
        await SetActorRolesAsync(roleCustom.Id);
        var customAccounts = await QueryAccountsAsync();
        customAccounts.Should().BeEquivalentTo(["u_sibling_admin", "u_sibling_actor"]);

        // 5. All
        await SetActorRolesAsync(roleAll.Id);
        var allAccounts = await QueryAccountsAsync();
        allAccounts.Should().BeEquivalentTo([
            "dstest_admin", "actor_east", "u_branch_admin", "u_team_admin", "u_sibling_admin", "u_sibling_actor"
        ]);

        // 6. Union: Org + Self
        await SetActorRolesAsync(roleOrg.Id, roleSelf.Id);
        var orgPlusSelf = await QueryAccountsAsync();
        orgPlusSelf.Should().BeEquivalentTo(["actor_east", "u_branch_admin", "u_sibling_actor"]);

        // 7. Union: Custom + Org
        await SetActorRolesAsync(roleCustom.Id, roleOrg.Id);
        var customPlusOrg = await QueryAccountsAsync();
        customPlusOrg.Should().BeEquivalentTo(["actor_east", "u_branch_admin", "u_sibling_admin", "u_sibling_actor"]);

        // 8. Union: All + Self => All
        await SetActorRolesAsync(roleAll.Id, roleSelf.Id);
        var allPlusSelf = await QueryAccountsAsync();
        allPlusSelf.Should().HaveCount(6);

        // 9. Mutating role DataScope directly via PUT /api/v1/roles/{id} invalidates cache immediately
        await SetActorRolesAsync(roleOrg.Id);
        (await QueryAccountsAsync()).Should().BeEquivalentTo(["actor_east", "u_branch_admin"]);

        await ReadOkDataAsync<RoleDto>(await adminClient.PutAsJsonAsync($"/api/v1/roles/{roleOrg.Id}", new RoleSaveRequest
        {
            Name = roleOrg.Name,
            Code = roleOrg.Code,
            DataScope = DataScopeType.OrgAndChildren,
            Status = 1,
            MenuIds = [menuUserViewId]
        }, JsonOptions));
        (await QueryAccountsAsync()).Should().BeEquivalentTo(["actor_east", "u_branch_admin", "u_team_admin"]);

        _ = uBranchByAdmin;
        _ = uTeamByAdmin;
        _ = uSiblingByAdmin;
        _ = uSiblingByActorId;
    }

    [Fact]
    public async Task PostsAndDictsCrud_ShouldEnforceUniquenessAndPermissions()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenant = await SeedTenantWithAdminAsync(factory.Services, "pdcrud", 1007, 2007, 3007);
        var adminClient = CreateAuthedClient(factory, tenant.AdminToken);

        // Posts CRUD + duplicate code rejection
        var post = await ReadOkDataAsync<PostDto>(await adminClient.PostAsJsonAsync("/api/v1/posts", new PostSaveRequest
        {
            Name = "高级工程师",
            Code = "DEV_SR",
            Sort = 1,
            Status = 1,
            Remark = "技术岗"
        }, JsonOptions));
        post.Code.Should().Be("DEV_SR");

        var dupPostRes = await adminClient.PostAsJsonAsync("/api/v1/posts", new PostSaveRequest
        {
            Name = "重复编码",
            Code = "DEV_SR",
            Sort = 2,
            Status = 1
        }, JsonOptions);
        dupPostRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var updatedPost = await ReadOkDataAsync<PostDto>(await adminClient.PutAsJsonAsync($"/api/v1/posts/{post.Id}", new PostSaveRequest
        {
            Name = "资深工程师",
            Code = "DEV_SR",
            Sort = 1,
            Status = 1
        }, JsonOptions));
        updatedPost.Name.Should().Be("资深工程师");

        var postPage = await ReadOkDataAsync<PagedResult<PostDto>>(await adminClient.GetAsync("/api/v1/posts?keyword=资深"));
        postPage.Total.Should().Be(1);

        // Dicts full CRUD
        var dictType = await ReadOkDataAsync<DictTypeDto>(await adminClient.PostAsJsonAsync("/api/v1/dicts/types", new DictTypeSaveRequest
        {
            Name = "订单状态",
            Code = "order_status",
            Status = 1
        }, JsonOptions));

        var dictItem = await ReadOkDataAsync<DictDataDto>(await adminClient.PostAsJsonAsync("/api/v1/dicts/items", new DictDataSaveRequest
        {
            DictTypeId = dictType.Id,
            Label = "待支付",
            Value = "pending",
            Color = "warning",
            Sort = 1,
            Status = 1
        }, JsonOptions));
        dictItem.DictCode.Should().Be("order_status");
        dictItem.Color.Should().Be("warning");

        var itemsPage = await ReadOkDataAsync<PagedResult<DictDataDto>>(
            await adminClient.GetAsync($"/api/v1/dicts/types/{dictType.Id}/items?page=1&pageSize=10"));
        itemsPage.Total.Should().Be(1);

        var updatedItem = await ReadOkDataAsync<DictDataDto>(await adminClient.PutAsJsonAsync($"/api/v1/dicts/items/{dictItem.Id}", new DictDataSaveRequest
        {
            DictTypeId = dictType.Id,
            Label = "已支付",
            Value = "paid",
            Color = "success",
            Sort = 2,
            Status = 1
        }, JsonOptions));
        updatedItem.Label.Should().Be("已支付");

        (await adminClient.DeleteAsync($"/api/v1/dicts/types/{dictType.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var afterDeleteItems = await ReadOkDataAsync<List<DictDataDto>>(
            await adminClient.GetAsync("/api/v1/dicts/items/order_status"));
        afterDeleteItems.Should().BeEmpty();
    }

    [Fact]
    public async Task RoleMenuAssignment_CannotExceedTenantAllowedMenus()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenant = await SeedTenantWithAdminAsync(factory.Services, "rolemenu", 1003, 2003, 3003);
        var client = CreateAuthedClient(factory, tenant.AdminToken);

        const long allowedMenu1 = 8001;
        const long allowedMenu2 = 8002;
        const long forbiddenMenu = 8003;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            await db.Insertable(new List<SysMenu>
            {
                new() { Id = allowedMenu1, ParentId = 0, Type = MenuType.Menu, Title = "允许菜单1" },
                new() { Id = allowedMenu2, ParentId = 0, Type = MenuType.Menu, Title = "允许菜单2" },
                new() { Id = forbiddenMenu, ParentId = 0, Type = MenuType.Menu, Title = "未授权菜单" }
            }).ExecuteCommandAsync();

            using (tenantCtx.Change(tenant.TenantId))
            {
                await db.Insertable(new List<SysTenantMenu>
                {
                    new() { MenuId = allowedMenu1 },
                    new() { MenuId = allowedMenu2 }
                }).ExecuteCommandAsync();
            }
        }

        // Valid assignment within sys_tenant_menu
        var created = await ReadOkDataAsync<RoleDto>(await client.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "业务角色",
            Code = "BIZ_ROLE",
            DataScope = DataScopeType.Org,
            Status = 1,
            MenuIds = [allowedMenu1, allowedMenu2]
        }, JsonOptions));

        var detail = await ReadOkDataAsync<RoleDto>(await client.GetAsync($"/api/v1/roles/{created.Id}"));
        detail.MenuIds.Should().BeEquivalentTo([allowedMenu1, allowedMenu2]);

        // Create exceeding sys_tenant_menu -> 400
        var createExceedRes = await client.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "越权角色",
            Code = "EXCEED_ROLE",
            DataScope = DataScopeType.Self,
            Status = 1,
            MenuIds = [allowedMenu1, forbiddenMenu]
        }, JsonOptions);
        createExceedRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Update exceeding sys_tenant_menu -> 400
        var updateExceedRes = await client.PutAsJsonAsync($"/api/v1/roles/{created.Id}", new RoleSaveRequest
        {
            Name = "业务角色",
            Code = "BIZ_ROLE",
            DataScope = DataScopeType.Org,
            Status = 1,
            MenuIds = [forbiddenMenu]
        }, JsonOptions);
        updateExceedRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CrossTenantIsolation_ShouldIsolateOrgsPostsRolesUsersAndDicts()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenantA = await SeedTenantWithAdminAsync(factory.Services, "ta", 1004, 2004, 3004);
        var tenantB = await SeedTenantWithAdminAsync(factory.Services, "tb", 1005, 2005, 3005);

        var clientA = CreateAuthedClient(factory, tenantA.AdminToken);
        var clientB = CreateAuthedClient(factory, tenantB.AdminToken);

        // Tenant A creates Org, Post, Role, User, DictType, DictData
        var orgA = await ReadOkDataAsync<OrgTreeNode>(await clientA.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = tenantA.RootOrgId,
            Name = "A部门",
            Code = "SHARED_CODE",
            Type = 2,
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var postA = await ReadOkDataAsync<PostDto>(await clientA.PostAsJsonAsync("/api/v1/posts", new PostSaveRequest
        {
            Name = "A岗位",
            Code = "POST_SHARED",
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var roleA = await ReadOkDataAsync<RoleDto>(await clientA.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "A角色",
            Code = "ROLE_SHARED",
            DataScope = DataScopeType.Org,
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var userA = await ReadOkDataAsync<UserDto>(await clientA.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgA.Id,
            Account = "shared_acc",
            Password = "Password@123",
            Name = "A用户",
            Status = 1,
            RoleIds = [roleA.Id],
            PostIds = [postA.Id]
        }, JsonOptions));

        var dictTypeA = await ReadOkDataAsync<DictTypeDto>(await clientA.PostAsJsonAsync("/api/v1/dicts/types", new DictTypeSaveRequest
        {
            Name = "A状态字典",
            Code = "DICT_SHARED",
            Status = 1
        }, JsonOptions));

        var dictItemA = await ReadOkDataAsync<DictDataDto>(await clientA.PostAsJsonAsync("/api/v1/dicts/items", new DictDataSaveRequest
        {
            DictTypeId = dictTypeA.Id,
            Label = "A正常",
            Value = "1",
            Color = "green",
            Sort = 1,
            Status = 1
        }, JsonOptions));

        // Tenant B creates its own entities with the SAME codes/accounts (per-tenant uniqueness)
        var orgB = await ReadOkDataAsync<OrgTreeNode>(await clientB.PostAsJsonAsync("/api/v1/orgs", new OrgSaveRequest
        {
            ParentId = tenantB.RootOrgId,
            Name = "B部门",
            Code = "SHARED_CODE",
            Type = 2,
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var postB = await ReadOkDataAsync<PostDto>(await clientB.PostAsJsonAsync("/api/v1/posts", new PostSaveRequest
        {
            Name = "B岗位",
            Code = "POST_SHARED",
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var roleB = await ReadOkDataAsync<RoleDto>(await clientB.PostAsJsonAsync("/api/v1/roles", new RoleSaveRequest
        {
            Name = "B角色",
            Code = "ROLE_SHARED",
            DataScope = DataScopeType.Org,
            Sort = 1,
            Status = 1
        }, JsonOptions));

        var userB = await ReadOkDataAsync<UserDto>(await clientB.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = orgB.Id,
            Account = "shared_acc",
            Password = "Password@123",
            Name = "B用户",
            Status = 1,
            RoleIds = [roleB.Id],
            PostIds = [postB.Id]
        }, JsonOptions));

        var dictTypeB = await ReadOkDataAsync<DictTypeDto>(await clientB.PostAsJsonAsync("/api/v1/dicts/types", new DictTypeSaveRequest
        {
            Name = "B状态字典",
            Code = "DICT_SHARED",
            Status = 1
        }, JsonOptions));

        await ReadOkDataAsync<DictDataDto>(await clientB.PostAsJsonAsync("/api/v1/dicts/items", new DictDataSaveRequest
        {
            DictTypeId = dictTypeB.Id,
            Label = "B启用",
            Value = "1",
            Color = "blue",
            Sort = 1,
            Status = 1
        }, JsonOptions));

        // Tenant B lists never see Tenant A's data
        var postsB = await ReadOkDataAsync<List<PostDto>>(await clientB.GetAsync("/api/v1/posts/all"));
        postsB.Should().ContainSingle(p => p.Id == postB.Id && p.Name == "B岗位");

        var rolesB = await ReadOkDataAsync<List<RoleDto>>(await clientB.GetAsync("/api/v1/roles/all"));
        rolesB.Should().ContainSingle(r => r.Id == roleB.Id && r.Name == "B角色");

        var usersB = await ReadOkDataAsync<PagedResult<UserDto>>(await clientB.GetAsync("/api/v1/users?page=1&pageSize=50"));
        usersB.Items.Select(u => u.Id).Should().NotContain(userA.Id);
        usersB.Items.Select(u => u.Id).Should().Contain(userB.Id);

        var dictItemsB = await ReadOkDataAsync<List<DictDataDto>>(await clientB.GetAsync("/api/v1/dicts/items/DICT_SHARED"));
        dictItemsB.Should().ContainSingle(d => d.Label == "B启用" && d.Color == "blue");

        // Tenant B direct access / mutation of Tenant A IDs fails with 404
        (await clientB.GetAsync($"/api/v1/orgs/{orgA.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/posts/{postA.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/roles/{roleA.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/users/{userA.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.DeleteAsync($"/api/v1/dicts/items/{dictItemA.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.DeleteAsync($"/api/v1/dicts/types/{dictTypeA.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Tenant B attempting X-Tenant-Id header to Tenant A gets 403
        using var spoofReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/posts/all");
        spoofReq.Headers.Add("X-Tenant-Id", tenantA.TenantId.ToString());
        (await clientB.SendAsync(spoofReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task UserLifecycle_DisableResetPasswordAndForceLogout_ShouldRevokeTokensCleanly()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenant = await SeedTenantWithAdminAsync(factory.Services, "lifecycle", 1006, 2006, 3006);
        var adminClient = CreateAuthedClient(factory, tenant.AdminToken);

        // Create target user + dict for auth-only dict read test
        var targetUser = await ReadOkDataAsync<UserDto>(await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = tenant.RootOrgId,
            Account = "target_user",
            Password = "Initial@123",
            Name = "目标用户",
            Status = 1
        }, JsonOptions));

        var dictType = await ReadOkDataAsync<DictTypeDto>(await adminClient.PostAsJsonAsync("/api/v1/dicts/types", new DictTypeSaveRequest
        {
            Name = "通用状态",
            Code = "sys_common_status",
            Status = 1
        }, JsonOptions));

        await ReadOkDataAsync<DictDataDto>(await adminClient.PostAsJsonAsync("/api/v1/dicts/items", new DictDataSaveRequest
        {
            DictTypeId = dictType.Id,
            Label = "启用",
            Value = "1",
            Color = "success",
            Sort = 1,
            Status = 1
        }, JsonOptions));

        // Seed refresh tokens for both "web" and "app"
        string webToken;
        string appToken;
        long webRefreshId;
        long appRefreshId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var jwtService = scope.ServiceProvider.GetRequiredService<JwtTokenService>();

            using (tenantCtx.Change(tenant.TenantId))
            {
                webRefreshId = SnowFlakeSingle.Instance.NextId();
                appRefreshId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new List<SysRefreshToken>
                {
                    new()
                    {
                        Id = webRefreshId,
                        UserId = targetUser.Id,
                        Client = AuthClients.Web,
                        TokenHash = JwtTokenService.HashRefreshToken("web_raw_1"),
                        ExpireAt = DateTime.UtcNow.AddDays(7),
                        FamilyId = "fam-web"
                    },
                    new()
                    {
                        Id = appRefreshId,
                        UserId = targetUser.Id,
                        Client = AuthClients.App,
                        TokenHash = JwtTokenService.HashRefreshToken("app_raw_1"),
                        ExpireAt = DateTime.UtcNow.AddDays(7),
                        FamilyId = "fam-app"
                    }
                }).ExecuteCommandAsync();
            }

            webToken = jwtService.CreateAccessToken(new JwtUserClaims(
                targetUser.Id, tenant.TenantId, tenant.RootOrgId, targetUser.Account, AuthClients.Web, false, false)).Token;
            appToken = jwtService.CreateAccessToken(new JwtUserClaims(
                targetUser.Id, tenant.TenantId, tenant.RootOrgId, targetUser.Account, AuthClients.App, false, false)).Token;
        }

        var webClient = CreateAuthedClient(factory, webToken);
        var appClient = CreateAuthedClient(factory, appToken);

        // Normal user can read dict items by code without dict perm, but gets 403 on dict types management
        var dictItems = await ReadOkDataAsync<List<DictDataDto>>(await webClient.GetAsync("/api/v1/dicts/items/sys_common_status"));
        dictItems.Should().ContainSingle(x => x.DictCode == "sys_common_status" && x.Color == "success");
        (await webClient.GetAsync("/api/v1/dicts/types")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 1. Force logout "web" only -> web token rejected (401), app token still valid (200)
        var forceWebRes = await adminClient.PostAsJsonAsync(
            $"/api/v1/users/{targetUser.Id}/force-logout",
            new ForceLogoutRequest { Client = "web" },
            JsonOptions);
        forceWebRes.StatusCode.Should().Be(HttpStatusCode.OK);

        (await webClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await appClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(tenant.TenantId))
            {
                var webRow = await db.Queryable<SysRefreshToken>().Where(t => t.Id == webRefreshId).FirstAsync();
                var appRow = await db.Queryable<SysRefreshToken>().Where(t => t.Id == appRefreshId).FirstAsync();
                webRow.RevokedAt.Should().NotBeNull();
                appRow.RevokedAt.Should().BeNull();
            }
        }

        // 2. Force logout all -> app token also rejected & app refresh revoked
        var forceAllRes = await adminClient.PostAsJsonAsync(
            $"/api/v1/users/{targetUser.Id}/force-logout",
            new ForceLogoutRequest(),
            JsonOptions);
        forceAllRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await appClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Wait until next Unix second so a freshly issued token has iat >= subsequent TokenInvalidBefore
        await Task.Delay(1100);

        // Issue fresh token & fresh refresh token for reset-password test
        string tokenBeforeReset;
        long refreshBeforeResetId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var jwtService = scope.ServiceProvider.GetRequiredService<JwtTokenService>();

            using (tenantCtx.Change(tenant.TenantId))
            {
                refreshBeforeResetId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new SysRefreshToken
                {
                    Id = refreshBeforeResetId,
                    UserId = targetUser.Id,
                    Client = AuthClients.Web,
                    TokenHash = JwtTokenService.HashRefreshToken("web_raw_2"),
                    ExpireAt = DateTime.UtcNow.AddDays(7),
                    FamilyId = "fam-web-2"
                }).ExecuteCommandAsync();
            }

            tokenBeforeReset = jwtService.CreateAccessToken(new JwtUserClaims(
                targetUser.Id, tenant.TenantId, tenant.RootOrgId, targetUser.Account, AuthClients.Web, false, false)).Token;
        }

        var resetClient = CreateAuthedClient(factory, tokenBeforeReset);
        (await resetClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.OK);

        // 3. Reset password -> updates BCrypt hash, sets TokenInvalidBefore, revokes refresh token
        var resetRes = await adminClient.PostAsJsonAsync(
            $"/api/v1/users/{targetUser.Id}/reset-password",
            new ResetPasswordRequest { Password = "NewPassword@456" },
            JsonOptions);
        resetRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await resetClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(tenant.TenantId))
            using (db.WithoutDataScopeFilter())
            {
                var dbUser = await db.Queryable<SysUser>().Where(u => u.Id == targetUser.Id).FirstAsync();
                BCrypt.Net.BCrypt.Verify("NewPassword@456", dbUser.PasswordHash).Should().BeTrue();
                dbUser.TokenInvalidBefore.Should().NotBeNull();

                var refreshRow = await db.Queryable<SysRefreshToken>().Where(t => t.Id == refreshBeforeResetId).FirstAsync();
                refreshRow.RevokedAt.Should().NotBeNull();
            }
        }

        // 4. Disable user (Status = 0) -> sets TokenInvalidBefore and revokes refresh tokens
        await Task.Delay(1100);
        string tokenBeforeDisable;
        long refreshBeforeDisableId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            var jwtService = scope.ServiceProvider.GetRequiredService<JwtTokenService>();

            using (tenantCtx.Change(tenant.TenantId))
            {
                refreshBeforeDisableId = SnowFlakeSingle.Instance.NextId();
                await db.Insertable(new SysRefreshToken
                {
                    Id = refreshBeforeDisableId,
                    UserId = targetUser.Id,
                    Client = AuthClients.Web,
                    TokenHash = JwtTokenService.HashRefreshToken("web_raw_3"),
                    ExpireAt = DateTime.UtcNow.AddDays(7),
                    FamilyId = "fam-web-3"
                }).ExecuteCommandAsync();
            }

            tokenBeforeDisable = jwtService.CreateAccessToken(new JwtUserClaims(
                targetUser.Id, tenant.TenantId, tenant.RootOrgId, targetUser.Account, AuthClients.Web, false, false)).Token;
        }

        var disableClient = CreateAuthedClient(factory, tokenBeforeDisable);
        (await disableClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.OK);

        await ReadOkDataAsync<UserDto>(await adminClient.PutAsJsonAsync($"/api/v1/users/{targetUser.Id}", new UserSaveRequest
        {
            OrgId = tenant.RootOrgId,
            Account = targetUser.Account,
            Name = targetUser.Name,
            Status = 0
        }, JsonOptions));

        (await disableClient.GetAsync("/api/v1/dicts/items/sys_common_status")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
            using (tenantCtx.Change(tenant.TenantId))
            {
                var refreshRow = await db.Queryable<SysRefreshToken>().Where(t => t.Id == refreshBeforeDisableId).FirstAsync();
                refreshRow.RevokedAt.Should().NotBeNull();
            }
        }
    }

    [Fact]
    public async Task UserPasswordPolicy_CreateAndReset_ShouldRejectWeakOrBlankPasswords()
    {
        using var factory = new OrgIamWebAppFactory();
        var tenant = await SeedTenantWithAdminAsync(factory.Services, "pwdpol", 1008, 2008, 3008);
        var adminClient = CreateAuthedClient(factory, tenant.AdminToken);

        foreach (var badPwd in new[] { "1", "12345", "      " })
        {
            var createBad = await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
            {
                OrgId = tenant.RootOrgId,
                Account = $"weak_{Guid.NewGuid():N}"[..16],
                Password = badPwd,
                Name = "弱密码测试",
                Status = 1
            }, JsonOptions);
            createBad.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"新建用户应拒绝弱密码 '{badPwd}'");
        }

        var created = await ReadOkDataAsync<UserDto>(await adminClient.PostAsJsonAsync("/api/v1/users", new UserSaveRequest
        {
            OrgId = tenant.RootOrgId,
            Account = "strong_user_60",
            Password = "Strong@123",
            Name = "强密码用户",
            Status = 1
        }, JsonOptions));

        foreach (var badPwd in new[] { "1", "12345", "      " })
        {
            var resetBad = await adminClient.PostAsJsonAsync(
                $"/api/v1/users/{created.Id}/reset-password",
                new ResetPasswordRequest { Password = badPwd },
                JsonOptions);
            resetBad.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"重置密码应拒绝弱密码 '{badPwd}'");
        }

        var resetOk = await adminClient.PostAsJsonAsync(
            $"/api/v1/users/{created.Id}/reset-password",
            new ResetPasswordRequest { Password = "NewStrong@456" },
            JsonOptions);
        resetOk.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
