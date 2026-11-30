using Microsoft.Extensions.Caching.Memory;

namespace Admin.Server.Features.System.Auth;

public static class PermissionCacheKeys
{
    private static readonly object VersionLock = new();

    public const string GlobalVersionKey = "perm-ver:global";

    public static string TenantVersionKey(long tenantId) => $"perm-ver:{tenantId}";

    public static string UserPermissionsKey(long tenantId, int globalVer, int tenantVer, long userId)
        => $"perm:{tenantId}:{globalVer}:{tenantVer}:{userId}";

    public static string TokenCutoffKey(long userId, string client)
        => $"token-cutoff:{userId}:{client}";

    public static string TokenIssuedKey(string jti)
        => $"token-issued:{jti}";

    public static int GetGlobalVersion(IMemoryCache cache)
        => cache.GetOrCreate(GlobalVersionKey, _ => 1);

    public static int GetTenantVersion(IMemoryCache cache, long tenantId)
        => cache.GetOrCreate(TenantVersionKey(tenantId), _ => 1);

    public static void BumpGlobalVersion(IMemoryCache cache)
    {
        lock (VersionLock)
        {
            var current = cache.GetOrCreate(GlobalVersionKey, _ => 1);
            cache.Set(GlobalVersionKey, current + 1);
        }
    }

    public static void BumpTenantVersion(IMemoryCache cache, long tenantId)
    {
        lock (VersionLock)
        {
            var key = TenantVersionKey(tenantId);
            var current = cache.GetOrCreate(key, _ => 1);
            cache.Set(key, current + 1);
        }
    }
}
