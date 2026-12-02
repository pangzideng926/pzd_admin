using System.Runtime.ExceptionServices;
using Admin.Framework.DataScope;
using Admin.Server.Features.System.Actions;
using Admin.Server.Features.System.Dicts;
using Admin.Server.Features.System.Orgs;
using Admin.Server.Features.System.Posts;
using Admin.Server.Features.System.Roles;
using Admin.Server.Features.System.Users;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;

namespace Admin.Server.Features.System;

public static class OrgIamServiceExtensions
{
    public static IServiceCollection AddOrgIamServices(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.Replace(ServiceDescriptor.Scoped<IDataScopeProvider, ServerDataScopeProvider>());

        services.AddScoped<IOrgService, OrgService>();
        services.AddScoped<IPostService, PostService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IRoleService, RoleService>();
        services.AddScoped<IDictService, DictService>();
        services.AddScoped<IActionService, ActionService>();

        return services;
    }
}

internal static class CacheVersionHelper
{
    private static readonly object VersionLock = new();

    public static string GlobalVersionKey => "perm-ver:global";

    public static string TenantVersionKey(long tenantId) => $"perm-ver:{tenantId}";

    public static string TokenCutoffKey(long userId, string client) => $"token-cutoff:{userId}:{client}";

    public static int GetGlobalVersion(IMemoryCache cache)
        => GetOrInitVersion(cache, GlobalVersionKey);

    public static int GetTenantVersion(IMemoryCache cache, long tenantId)
        => GetOrInitVersion(cache, TenantVersionKey(tenantId));

    public static void IncrementTenantVersion(IMemoryCache cache, long tenantId)
    {
        var key = TenantVersionKey(tenantId);
        lock (VersionLock)
        {
            var current = GetOrInitVersion(cache, key);
            cache.Set(key, current + 1);
        }
    }

    private static int GetOrInitVersion(IMemoryCache cache, string key)
    {
        if (cache.TryGetValue(key, out var existing))
        {
            if (existing is int intVal) return intVal;
            if (existing is long longVal) return (int)longVal;
        }

        return cache.GetOrCreate(key, _ => 1);
    }
}

internal static class DbTransactionHelper
{
    public static async Task ExecuteAsync(ISqlSugarClient db, Func<Task> action)
    {
        if (db.Ado.Transaction is not null)
        {
            await action();
            return;
        }

        var result = await db.Ado.UseTranAsync(action);
        if (!result.IsSuccess)
        {
            if (result.ErrorException is not null)
            {
                ExceptionDispatchInfo.Capture(result.ErrorException).Throw();
            }

            throw new InvalidOperationException(result.ErrorMessage ?? "数据库事务执行失败");
        }
    }
}
