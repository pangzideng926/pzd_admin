using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using Xunit;

namespace Admin.Tests.Unit.Framework;

public sealed class EntityAuditAndTenantFilterTests
{
    private sealed class MutableTestUser : ICurrentUser
    {
        public long? UserId { get; set; }
        public long? TenantId { get; set; }
        public long? OrgId { get; set; }
        public string? Account { get; set; }
        public string? Client { get; set; }
        public bool IsAuthenticated { get; set; }
        public bool IsSuperAdmin { get; set; }
        public bool IsTenantAdmin { get; set; }
        public string? Jti { get; set; }
    }

    [Fact]
    public async Task InsertAndUpdate_ShouldPopulateAuditFieldsAndSnowflakeId()
    {
        using var factory = new TestWebAppFactory();
        var user = new MutableTestUser { IsAuthenticated = true, UserId = 1001, TenantId = 10 };

        using var scopedFactory = factory.WithWebHostBuilder(b =>
            b.ConfigureServices(services => services.AddScoped<ICurrentUser>(_ => user)));

        using var scope = scopedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        using (tenantCtx.Change(10))
        {
            var org = new SysOrg { Name = "HQ", Code = "hq", TreePath = "/1/" };
            await db.Insertable(org).ExecuteCommandAsync();

            org.Id.Should().BeGreaterThan(0);
            org.TenantId.Should().Be(10);
            org.CreatedBy.Should().Be(1001);
            org.UpdatedBy.Should().Be(1001);
            org.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(10));
            org.UpdatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(10));
            org.IsDeleted.Should().BeFalse();

            user.UserId = 2002;
            org.Name = "HQ Updated";
            await db.Updateable(org).ExecuteCommandAsync();

            var loaded = await db.Queryable<SysOrg>().FirstAsync(x => x.Id == org.Id);
            loaded.Should().NotBeNull();
            loaded!.Name.Should().Be("HQ Updated");
            loaded.CreatedBy.Should().Be(1001);
            loaded.UpdatedBy.Should().Be(2002);
        }
    }

    [Fact]
    public async Task SoftDelete_ShouldMarkDeletedAndExcludeFromQueries()
    {
        using var factory = new TestWebAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        using (tenantCtx.Change(1))
        {
            var org = new SysOrg { Name = "Temp", Code = "temp", TreePath = "/1/" };
            await db.Insertable(org).ExecuteCommandAsync();

            await db.SoftDeleteByIdAsync<SysOrg>(org.Id, updatedBy: 99);

            var visible = await db.Queryable<SysOrg>().Where(x => x.Id == org.Id).ToListAsync();
            visible.Should().BeEmpty();

            db.QueryFilter.Clear<ISoftDelete>();
            var raw = await db.Queryable<SysOrg>().FirstAsync(x => x.Id == org.Id);
            raw.Should().NotBeNull();
            raw!.IsDeleted.Should().BeTrue();
            raw.UpdatedBy.Should().Be(99);
        }
    }

    [Fact]
    public async Task TenantFilter_ShouldIsolateTenantsAndSupportChangeAndWithoutTenantFilter()
    {
        using var factory = new TestWebAppFactory();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tenantCtx = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        using (tenantCtx.Change(100))
        {
            await db.Insertable(new SysOrg { Name = "T100 Org", Code = "t100", TreePath = "/1/" }).ExecuteCommandAsync();
        }

        using (tenantCtx.Change(200))
        {
            await db.Insertable(new SysOrg { Name = "T200 Org", Code = "t200", TreePath = "/2/" }).ExecuteCommandAsync();
        }

        // Platform table should not be tenant-filtered
        await db.Insertable(new SysTenant { Name = "Tenant 100", Code = "t100" }).ExecuteCommandAsync();
        await db.Insertable(new SysTenant { Name = "Tenant 200", Code = "t200" }).ExecuteCommandAsync();

        using (tenantCtx.Change(100))
        {
            var t100Orgs = await db.Queryable<SysOrg>().ToListAsync();
            t100Orgs.Should().ContainSingle(x => x.Code == "t100");
            t100Orgs.Should().NotContain(x => x.Code == "t200");

            var tenants = await db.Queryable<SysTenant>().ToListAsync();
            tenants.Should().HaveCount(2);

            // Switch tenant dynamically inside same ISqlSugarClient scope
            using (tenantCtx.Change(200))
            {
                var t200Orgs = await db.Queryable<SysOrg>().ToListAsync();
                t200Orgs.Should().ContainSingle(x => x.Code == "t200");
            }

            // Restored to 100
            var restoredOrgs = await db.Queryable<SysOrg>().ToListAsync();
            restoredOrgs.Should().ContainSingle(x => x.Code == "t100");

            // Bypass via WithoutTenantFilter
            using (db.WithoutTenantFilter())
            {
                var allOrgs = await db.Queryable<SysOrg>().ToListAsync();
                allOrgs.Should().HaveCount(2);
            }

            // Restored again
            (await db.Queryable<SysOrg>().ToListAsync()).Should().ContainSingle(x => x.Code == "t100");
        }
    }
}
