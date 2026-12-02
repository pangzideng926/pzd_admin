using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Roles;

public sealed class ServerDataScopeProvider(
    ISqlSugarClient db,
    IMemoryCache cache,
    ICurrentTenant currentTenant) : IDataScopeProvider
{
    public async Task<EffectiveDataScope> GetEffectiveScopeAsync(
        long userId,
        long tenantId,
        long? orgId,
        CancellationToken cancellationToken = default)
    {
        var permVerGlobal = CacheVersionHelper.GetGlobalVersion(cache);
        var permVerTenant = CacheVersionHelper.GetTenantVersion(cache, tenantId);
        var cacheKey = $"scope:{tenantId}:{permVerGlobal}:{permVerTenant}:{userId}";

        if (cache.TryGetValue(cacheKey, out EffectiveDataScope? cached) && cached is not null)
        {
            return cached;
        }

        var scope = await ComputeEffectiveScopeAsync(userId, tenantId, orgId, cancellationToken);
        cache.Set(cacheKey, scope, TimeSpan.FromMinutes(30));
        return scope;
    }

    private async Task<EffectiveDataScope> ComputeEffectiveScopeAsync(
        long userId,
        long tenantId,
        long? orgId,
        CancellationToken cancellationToken)
    {
        using var _ = db.WithoutDataScopeFilter();

        SysUser? user;
        using (db.WithoutTenantFilter())
        {
            user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId)
                .FirstAsync(cancellationToken);
        }

        if (user is null)
        {
            return EffectiveDataScope.None();
        }

        if (user.IsSuperAdmin)
        {
            return EffectiveDataScope.All();
        }

        if (user.TenantId != tenantId || user.Status != 1)
        {
            return EffectiveDataScope.None();
        }

        if (user.IsTenantAdmin)
        {
            return EffectiveDataScope.All();
        }

        using var tenantScope = currentTenant.TenantId == tenantId ? null : currentTenant.Change(tenantId);

        var allowedWarehouseIds = db.DbMaintenance.IsAnyTable("sys_user_warehouse", false)
            ? await db.Queryable<SysUserWarehouse>()
                .Where(uw => uw.UserId == userId && uw.TenantId == tenantId)
                .Select(uw => uw.WarehouseId)
                .ToListAsync(cancellationToken)
            : [];

        var roles = await db.Queryable<SysUserRole>()
            .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id)
            .Where((ur, r) => ur.UserId == userId && ur.TenantId == tenantId && r.TenantId == tenantId && r.Status == 1)
            .Select((ur, r) => r)
            .ToListAsync(cancellationToken);

        if (roles.Count == 0)
        {
            return EffectiveDataScope.From(
                isAll: false,
                includeSelf: false,
                allowedOrgIds: [],
                isAllWarehouses: false,
                allowedWarehouseIds: allowedWarehouseIds);
        }

        if (roles.Any(r => r.DataScope == DataScopeType.All))
        {
            return EffectiveDataScope.From(
                isAll: true,
                includeSelf: false,
                allowedOrgIds: [],
                isAllWarehouses: false,
                allowedWarehouseIds: allowedWarehouseIds);
        }

        var includeSelf = roles.Any(r => r.DataScope == DataScopeType.Self);
        var allowedOrgIds = new HashSet<long>();
        var effectiveOrgId = user.OrgId > 0 ? user.OrgId : (orgId ?? 0);

        if (roles.Any(r => r.DataScope == DataScopeType.Org) && effectiveOrgId > 0)
        {
            allowedOrgIds.Add(effectiveOrgId);
        }

        if (roles.Any(r => r.DataScope == DataScopeType.OrgAndChildren) && effectiveOrgId > 0)
        {
            var userOrg = await db.Queryable<SysOrg>()
                .Where(o => o.Id == effectiveOrgId && o.TenantId == tenantId)
                .FirstAsync(cancellationToken);

            if (userOrg is not null && !string.IsNullOrEmpty(userOrg.TreePath))
            {
                var subtreeOrgIds = await db.Queryable<SysOrg>()
                    .Where(o => o.TenantId == tenantId && o.TreePath.StartsWith(userOrg.TreePath))
                    .Select(o => o.Id)
                    .ToListAsync(cancellationToken);

                foreach (var id in subtreeOrgIds)
                {
                    allowedOrgIds.Add(id);
                }
            }
            else
            {
                allowedOrgIds.Add(effectiveOrgId);
            }
        }

        var customRoleIds = roles
            .Where(r => r.DataScope == DataScopeType.Custom)
            .Select(r => r.Id)
            .Distinct()
            .ToList();

        if (customRoleIds.Count > 0)
        {
            var customOrgIds = await db.Queryable<SysRoleOrg>()
                .Where(ro => ro.TenantId == tenantId && customRoleIds.Contains(ro.RoleId))
                .Select(ro => ro.OrgId)
                .ToListAsync(cancellationToken);

            foreach (var id in customOrgIds)
            {
                allowedOrgIds.Add(id);
            }
        }

        return EffectiveDataScope.From(
            isAll: false,
            includeSelf: includeSelf,
            allowedOrgIds: allowedOrgIds,
            isAllWarehouses: false,
            allowedWarehouseIds: allowedWarehouseIds);
    }
}
