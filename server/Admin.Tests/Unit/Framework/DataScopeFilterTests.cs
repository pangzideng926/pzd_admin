using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.System.Users.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.Framework;

public sealed class DataScopeFilterTests
{
    private sealed class TestUser : ICurrentUser
    {
        public long? UserId { get; set; } = 500;
        public long? TenantId { get; set; } = 1;
        public long? OrgId { get; set; } = 10;
        public string? Account => "tester";
        public string? Client => AuthClients.Web;
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => false;
        public bool IsTenantAdmin => false;
        public string? Jti => "jti";
    }

    private static async Task SeedUsersAsync(ISqlSugarClient db, ICurrentTenant tenantCtx)
    {
        using (tenantCtx.Change(1))
        using (db.WithoutDataScopeFilter())
        {
            await db.Insertable(new List<SysUser>
            {
                new() { Id = 1, Account = "u_org10_self", Name = "U1", OrgId = 10, CreatedBy = 500, PasswordHash = "x" },
                new() { Id = 2, Account = "u_org10_other", Name = "U2", OrgId = 10, CreatedBy = 999, PasswordHash = "x" },
                new() { Id = 3, Account = "u_org11_child", Name = "U3", OrgId = 11, CreatedBy = 999, PasswordHash = "x" },
                new() { Id = 4, Account = "u_org20_other", Name = "U4", OrgId = 20, CreatedBy = 999, PasswordHash = "x" },
                new() { Id = 5, Account = "u_org20_self", Name = "U5", OrgId = 20, CreatedBy = 500, PasswordHash = "x" }
            }).ExecuteCommandAsync();
        }
    }

    [Fact]
    public async Task AllFiveDataScopesAndUnions_ShouldFilterCorrectly()
    {
        using var factory = new TestWebAppFactory();
        using var scopedFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(services => services.AddScoped<ICurrentUser>(_ => new TestUser())));

        using var scope = scopedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var dataScopeCtx = scope.ServiceProvider.GetRequiredService<IDataScopeContext>();

        await SeedUsersAsync(db, tenantCtx);

        using (tenantCtx.Change(1))
        {
            // 1. All
            using (dataScopeCtx.Change(EffectiveDataScope.All()))
            {
                var rows = await db.Queryable<SysUser>().ToListAsync();
                rows.Should().HaveCount(5);
            }

            // 2. OrgAndChildren (10, 11)
            using (dataScopeCtx.Change(EffectiveDataScope.From(false, false, [10L, 11L])))
            {
                var rows = await db.Queryable<SysUser>().Select(x => x.Account).ToListAsync();
                rows.Should().BeEquivalentTo(["u_org10_self", "u_org10_other", "u_org11_child"]);
            }

            // 3. Org (10)
            using (dataScopeCtx.Change(EffectiveDataScope.From(false, false, [10L])))
            {
                var rows = await db.Queryable<SysUser>().Select(x => x.Account).ToListAsync();
                rows.Should().BeEquivalentTo(["u_org10_self", "u_org10_other"]);
            }

            // 4. Self (CreatedBy == 500)
            using (dataScopeCtx.Change(EffectiveDataScope.Self()))
            {
                var rows = await db.Queryable<SysUser>().Select(x => x.Account).ToListAsync();
                rows.Should().BeEquivalentTo(["u_org10_self", "u_org20_self"]);
            }

            // 5. Custom (20)
            using (dataScopeCtx.Change(EffectiveDataScope.From(false, false, [20L])))
            {
                var rows = await db.Queryable<SysUser>().Select(x => x.Account).ToListAsync();
                rows.Should().BeEquivalentTo(["u_org20_other", "u_org20_self"]);
            }

            // Union: Org (10) + Self (500)
            using (dataScopeCtx.Change(EffectiveDataScope.From(false, true, [10L])))
            {
                var rows = await db.Queryable<SysUser>().Select(x => x.Account).ToListAsync();
                rows.Should().BeEquivalentTo(["u_org10_self", "u_org10_other", "u_org20_self"]);
            }

            // Union: Custom (20) + Org (10)
            using (dataScopeCtx.Change(EffectiveDataScope.From(false, false, [10L, 20L])))
            {
                var rows = await db.Queryable<SysUser>().Select(x => x.Account).ToListAsync();
                rows.Should().BeEquivalentTo(["u_org10_self", "u_org10_other", "u_org20_other", "u_org20_self"]);
            }

            // Union: All + Self => All
            using (dataScopeCtx.Change(EffectiveDataScope.From(true, true, [])))
            {
                var rows = await db.Queryable<SysUser>().ToListAsync();
                rows.Should().HaveCount(5);
            }

            // Neither orgs nor IncludeSelf => empty
            using (dataScopeCtx.Change(EffectiveDataScope.None()))
            {
                var rows = await db.Queryable<SysUser>().ToListAsync();
                rows.Should().BeEmpty();

                // Bypass
                using (db.WithoutDataScopeFilter())
                {
                    var all = await db.Queryable<SysUser>().ToListAsync();
                    all.Should().HaveCount(5);
                }
            }
        }
    }

    [Fact]
    public async Task DataScopeMiddleware_ShouldSetAllForAdminsAndCallProviderForNormalUsers()
    {
        var middleware = new DataScopeMiddleware(_ => Task.CompletedTask);
        var tenantCtx = new TenantContext();
        var scopeCtx = new DataScopeContext();
        var provider = new StubDataScopeProvider(EffectiveDataScope.From(false, true, [42L]));

        // SuperAdmin => IsAll without calling provider
        var superUser = new RoleTestUser(1, 1, 10, isSuperAdmin: true, isTenantAdmin: false);
        var http1 = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        EffectiveDataScope? observed1 = null;
        await new DataScopeMiddleware(_ =>
        {
            observed1 = scopeCtx.Current;
            return Task.CompletedTask;
        }).InvokeAsync(http1, superUser, tenantCtx, scopeCtx, provider);
        observed1!.IsAll.Should().BeTrue();
        provider.CallCount.Should().Be(0);

        // TenantAdmin => IsAll without calling provider
        var tenantAdmin = new RoleTestUser(2, 1, 10, isSuperAdmin: false, isTenantAdmin: true);
        EffectiveDataScope? observed2 = null;
        await new DataScopeMiddleware(_ =>
        {
            observed2 = scopeCtx.Current;
            return Task.CompletedTask;
        }).InvokeAsync(new Microsoft.AspNetCore.Http.DefaultHttpContext(), tenantAdmin, tenantCtx, scopeCtx, provider);
        observed2!.IsAll.Should().BeTrue();
        provider.CallCount.Should().Be(0);

        // Normal user => calls provider
        var normalUser = new RoleTestUser(3, 1, 10, isSuperAdmin: false, isTenantAdmin: false);
        EffectiveDataScope? observed3 = null;
        using (tenantCtx.Change(1))
        {
            await new DataScopeMiddleware(_ =>
            {
                observed3 = scopeCtx.Current;
                return Task.CompletedTask;
            }).InvokeAsync(new Microsoft.AspNetCore.Http.DefaultHttpContext(), normalUser, tenantCtx, scopeCtx, provider);
        }
        provider.CallCount.Should().Be(1);
        observed3!.IsAll.Should().BeFalse();
        observed3.IncludeSelf.Should().BeTrue();
        observed3.AllowedOrgIds.Should().ContainSingle().Which.Should().Be(42L);
        _ = middleware;
    }

    private sealed class StubDataScopeProvider(EffectiveDataScope scope) : IDataScopeProvider
    {
        public int CallCount { get; private set; }

        public Task<EffectiveDataScope> GetEffectiveScopeAsync(long userId, long tenantId, long? orgId, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(scope);
        }
    }

    private sealed class RoleTestUser(long userId, long tenantId, long orgId, bool isSuperAdmin, bool isTenantAdmin) : ICurrentUser
    {
        public long? UserId => userId;
        public long? TenantId => tenantId;
        public long? OrgId => orgId;
        public string? Account => "user";
        public string? Client => AuthClients.Web;
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => isSuperAdmin;
        public bool IsTenantAdmin => isTenantAdmin;
        public string? Jti => "jti";
    }
}
