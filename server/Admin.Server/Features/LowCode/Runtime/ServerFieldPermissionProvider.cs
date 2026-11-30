using Admin.Framework.Persistence;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

public sealed class ServerFieldPermissionProvider(
    ISqlSugarClient db,
    IMemoryCache cache) : IFieldPermissionProvider
{
    private static readonly IReadOnlyDictionary<string, string> Empty =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public async Task<IReadOnlyDictionary<string, string>> GetFieldPermissionsAsync(
        long formId,
        long userId,
        long tenantId,
        CancellationToken ct = default)
    {
        if (formId <= 0 || userId <= 0 || tenantId <= 0)
            return Empty;

        var permVerGlobal = PermissionCacheKeys.GetGlobalVersion(cache);
        var permVerTenant = PermissionCacheKeys.GetTenantVersion(cache, tenantId);
        var cacheKey = $"field-perm:{tenantId}:{permVerGlobal}:{permVerTenant}:{formId}:{userId}";

        var resolved = await cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);

            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                var user = await db.Queryable<SysUser>()
                    .Where(u => u.Id == userId && !u.IsDeleted)
                    .FirstAsync(ct);

                if (user is null || user.Status != 1)
                    return Empty;

                if (user.IsSuperAdmin)
                    return Empty;

                if (user.TenantId != tenantId || user.IsTenantAdmin)
                    return Empty;

                var activeRoleIds = await db.Queryable<SysUserRole>()
                    .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id)
                    .Where((ur, r) => !ur.IsDeleted && !r.IsDeleted
                                      && ur.UserId == userId && ur.TenantId == tenantId
                                      && r.TenantId == tenantId && r.Status == 1)
                    .Select((ur, r) => r.Id)
                    .Distinct()
                    .ToListAsync(ct);

                if (activeRoleIds.Count == 0)
                    return Empty;

                var rows = await db.Queryable<SysFieldPerm>()
                    .Where(fp => !fp.IsDeleted
                                 && fp.TenantId == tenantId
                                 && fp.FormId == formId
                                 && activeRoleIds.Contains(fp.RoleId))
                    .ToListAsync(ct);

                if (rows.Count == 0)
                    return Empty;

                var explicitModes = new Dictionary<(long RoleId, string FieldPath), int>();
                var fieldPaths = new HashSet<string>(StringComparer.Ordinal);

                foreach (var row in rows)
                {
                    if (string.IsNullOrWhiteSpace(row.FieldPath))
                        continue;

                    var rank = ModeToRank(row.Mode);
                    var key = (row.RoleId, row.FieldPath);
                    if (!explicitModes.TryGetValue(key, out var existingRank) || rank > existingRank)
                    {
                        explicitModes[key] = rank;
                    }
                    fieldPaths.Add(row.FieldPath);
                }

                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var fieldPath in fieldPaths)
                {
                    var bestRank = 0;
                    foreach (var roleId in activeRoleIds)
                    {
                        // If an active role has no explicit row for a field path, its effective mode is Editable (3).
                        var roleRank = explicitModes.TryGetValue((roleId, fieldPath), out var rank)
                            ? rank
                            : 3;

                        if (roleRank > bestRank)
                        {
                            bestRank = roleRank;
                            if (bestRank == 3)
                                break;
                        }
                    }

                    if (bestRank == 1)
                    {
                        result[fieldPath] = FieldPermissionMode.Hidden;
                    }
                    else if (bestRank == 2)
                    {
                        result[fieldPath] = FieldPermissionMode.ReadOnly;
                    }
                }

                return (IReadOnlyDictionary<string, string>)result;
            }
        });

        return resolved ?? Empty;
    }

    private static int ModeToRank(string? mode) => mode switch
    {
        FieldPermissionMode.Hidden => 1,
        FieldPermissionMode.ReadOnly => 2,
        _ => 3
    };
}
