using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Auth;

public sealed class ServerPermissionProvider(ISqlSugarClient db, IMemoryCache cache) : IPermissionProvider
{
    public async Task<IReadOnlySet<string>> GetPermissionsAsync(
        long userId,
        long tenantId,
        CancellationToken cancellationToken = default)
    {
        var permVerGlobal = PermissionCacheKeys.GetGlobalVersion(cache);
        var permVerTenant = PermissionCacheKeys.GetTenantVersion(cache, tenantId);
        var cacheKey = PermissionCacheKeys.UserPermissionsKey(tenantId, permVerGlobal, permVerTenant, userId);

        var permissions = await cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var user = await db.Queryable<SysUser>()
                    .Where(u => u.Id == userId && !u.IsDeleted)
                    .FirstAsync(cancellationToken);

                if (user is null || user.Status != 1)
                    return (IReadOnlySet<string>)new HashSet<string>(StringComparer.Ordinal);

                if (!user.IsSuperAdmin && user.TenantId != tenantId)
                    return new HashSet<string>(StringComparer.Ordinal);

                var enableMes = await MesFeatureGuard.IsTenantMesEnabledAsync(db, tenantId, cancellationToken);

                HashSet<string> BuildPermSet(IEnumerable<string> rawCodes)
                    => new(
                        rawCodes.Where(c => !string.IsNullOrWhiteSpace(c)
                                            && (enableMes || !MesFeatureGuard.IsMesPermission(c))),
                        StringComparer.Ordinal);

                if (user.IsSuperAdmin)
                {
                    var allCodes = await db.Queryable<SysMenu>()
                        .Where(m => !m.IsDeleted && m.PermissionCode != null && m.PermissionCode != "")
                        .Select(m => m.PermissionCode!)
                        .ToListAsync(cancellationToken);

                    return BuildPermSet(allCodes);
                }

                if (user.IsTenantAdmin)
                {
                    var tenantCodes = await db.Queryable<SysMenu>()
                        .InnerJoin<SysTenantMenu>((m, tm) => m.Id == tm.MenuId)
                        .Where((m, tm) => !m.IsDeleted && !tm.IsDeleted
                                          && tm.TenantId == tenantId
                                          && m.PermissionCode != null && m.PermissionCode != "")
                        .Select((m, tm) => m.PermissionCode!)
                        .ToListAsync(cancellationToken);

                    return BuildPermSet(tenantCodes);
                }

                var activeRoleIds = await db.Queryable<SysUserRole>()
                    .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id)
                    .Where((ur, r) => !ur.IsDeleted && !r.IsDeleted
                                      && ur.UserId == userId && ur.TenantId == tenantId
                                      && r.TenantId == tenantId && r.Status == 1)
                    .Select((ur, r) => r.Id)
                    .ToListAsync(cancellationToken);

                if (activeRoleIds.Count == 0)
                    return new HashSet<string>(StringComparer.Ordinal);

                var roleCodes = await db.Queryable<SysMenu>()
                    .InnerJoin<SysRoleMenu>((m, rm) => m.Id == rm.MenuId)
                    .InnerJoin<SysTenantMenu>((m, rm, tm) => m.Id == tm.MenuId)
                    .Where((m, rm, tm) => !m.IsDeleted && !rm.IsDeleted && !tm.IsDeleted
                                          && rm.TenantId == tenantId && tm.TenantId == tenantId
                                          && activeRoleIds.Contains(rm.RoleId)
                                          && m.PermissionCode != null && m.PermissionCode != "")
                    .Select((m, rm, tm) => m.PermissionCode!)
                    .ToListAsync(cancellationToken);

                return BuildPermSet(roleCodes);
            }
        });

        return permissions ?? new HashSet<string>(StringComparer.Ordinal);
    }
}
