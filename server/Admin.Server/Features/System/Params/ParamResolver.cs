using System.Globalization;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Params.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Params;

/// <summary>参数定义同步服务接口。</summary>
public interface IParamDefinitionSynchronizer
{
    Task SyncAsync(CancellationToken ct = default);
}

/// <summary>
/// 将代码侧 <see cref="IParamDefinitionProvider"/> 注册的参数定义幂等同步到 <c>sys_param_def</c>。
/// </summary>
public sealed class ParamDefinitionSynchronizer(
    ISqlSugarClient db,
    IEnumerable<IParamDefinitionProvider> providers,
    IMemoryCache cache) : IParamDefinitionSynchronizer
{
    public async Task SyncAsync(CancellationToken ct = default)
    {
        await SyncAsync(db, providers, ct);
        cache.Remove(ParamCacheKeys.DefsKey);
    }

    public static async Task SyncAsync(
        ISqlSugarClient db,
        IEnumerable<IParamDefinitionProvider> providers,
        CancellationToken ct = default)
    {
        var definitions = providers
            .SelectMany(p => p.GetDefinitions())
            .GroupBy(d => d.Key.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .ToList();

        if (definitions.Count == 0)
        {
            return;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existingList = await db.Queryable<SysParamDef>()
                .Where(d => !d.IsDeleted)
                .ToListAsync(ct);

            var existingByKey = existingList.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
            var now = DateTime.UtcNow;
            var toInsert = new List<SysParamDef>();
            var toUpdate = new List<SysParamDef>();

            foreach (var def in definitions)
            {
                var key = def.Key.Trim();
                var scopesJson = JsonSerializer.Serialize(
                    def.Scopes.Select(s => s.Trim().ToLowerInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    AdminJsonOptions.Default);
                var enumJson = def.EnumOptions is { Count: > 0 }
                    ? JsonSerializer.Serialize(def.EnumOptions, AdminJsonOptions.Default)
                    : null;

                if (existingByKey.TryGetValue(key, out var existing))
                {
                    var changed = existing.Name != def.Name.Trim()
                        || existing.Module != def.Module.Trim()
                        || existing.ValueType != def.ValueType.Trim().ToLowerInvariant()
                        || existing.DefaultValue != def.DefaultValue
                        || existing.ScopesJson != scopesJson
                        || existing.EnumOptionsJson != enumJson
                        || existing.Description != def.Description;

                    if (changed)
                    {
                        existing.Name = def.Name.Trim();
                        existing.Module = def.Module.Trim();
                        existing.ValueType = def.ValueType.Trim().ToLowerInvariant();
                        existing.DefaultValue = def.DefaultValue;
                        existing.ScopesJson = scopesJson;
                        existing.EnumOptionsJson = enumJson;
                        existing.Description = def.Description;
                        existing.UpdatedAt = now;
                        toUpdate.Add(existing);
                    }
                }
                else
                {
                    toInsert.Add(new SysParamDef
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        Key = key,
                        Name = def.Name.Trim(),
                        Module = def.Module.Trim(),
                        ValueType = def.ValueType.Trim().ToLowerInvariant(),
                        DefaultValue = def.DefaultValue,
                        ScopesJson = scopesJson,
                        EnumOptionsJson = enumJson,
                        Description = def.Description,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
            }

            if (toInsert.Count > 0)
            {
                await db.Insertable(toInsert).ExecuteCommandAsync(ct);
            }

            if (toUpdate.Count > 0)
            {
                await db.Updateable(toUpdate).ExecuteCommandAsync(ct);
            }
        }
    }
}

internal static class ParamCacheKeys
{
    private static readonly object VersionLock = new();

    public const string DefsKey = "param:defs";

    public static string TenantVersionKey(long tenantId) => $"param:ver:{tenantId}";

    public static string TenantValuesKey(long tenantId, int version) => $"param:vals:{tenantId}:{version}";

    public static string KeyValuesKey(long tenantId, int version, string key) => $"param:key:{tenantId}:{version}:{key}";

    public static int GetTenantVersion(IMemoryCache cache, long tenantId)
        => cache.GetOrCreate(TenantVersionKey(tenantId), _ => 1);

    public static void BumpTenantVersion(IMemoryCache cache, long tenantId)
    {
        lock (VersionLock)
        {
            var verKey = TenantVersionKey(tenantId);
            var current = cache.GetOrCreate(verKey, _ => 1);
            cache.Set(verKey, current + 1);
        }
    }
}

internal sealed record CachedParamDef(
    string Key,
    string ValueType,
    string DefaultValue,
    IReadOnlyList<string> Scopes);

internal sealed record CachedParamValue(
    string ScopeType,
    long ScopeId,
    string Value);

/// <summary>
/// 参数解析器实现：租户级缓存覆盖值 + 多维度优先回退 + 命令级不可变快照。
/// </summary>
public sealed class ParamResolver(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    IMemoryCache cache) : IParamResolver
{
    public T Get<T>(string key, ParamResolveContext? context = null)
        => ParamResolutionEngine.ConvertValue<T>(GetRaw(key, context));

    public string GetRaw(string key, ParamResolveContext? context = null)
    {
        var def = GetDefinition(key);
        var values = GetKeyValues(def.Key);
        return ParamResolutionEngine.ResolveRaw(def, values, context);
    }

    public async Task<T> GetAsync<T>(string key, ParamResolveContext? context = null, CancellationToken ct = default)
        => ParamResolutionEngine.ConvertValue<T>(await GetRawAsync(key, context, ct));

    public async Task<string> GetRawAsync(string key, ParamResolveContext? context = null, CancellationToken ct = default)
    {
        var def = await GetDefinitionAsync(key, ct);
        var values = await GetKeyValuesAsync(def.Key, ct);
        return ParamResolutionEngine.ResolveRaw(def, values, context);
    }

    public IParamSnapshot CreateSnapshot()
    {
        var defs = GetAllDefinitions();
        var tenantId = currentTenant.TenantId ?? 0;
        var allValues = GetAllTenantValues(tenantId);
        return new FrozenParamSnapshot(defs, allValues);
    }

    public async Task<IParamSnapshot> CreateSnapshotAsync(CancellationToken ct = default)
    {
        var defs = await GetAllDefinitionsAsync(ct);
        var tenantId = currentTenant.TenantId ?? 0;
        var allValues = await GetAllTenantValuesAsync(tenantId, ct);
        return new FrozenParamSnapshot(defs, allValues);
    }

    public void InvalidateCache(long tenantId, string? key = null)
    {
        ParamCacheKeys.BumpTenantVersion(cache, tenantId);
        if (string.IsNullOrWhiteSpace(key))
        {
            cache.Remove(ParamCacheKeys.DefsKey);
        }
    }

    private CachedParamDef GetDefinition(string key)
    {
        var defs = GetAllDefinitions();
        if (!defs.TryGetValue(key.Trim(), out var def))
        {
            throw new BizException($"参数 '{key}' 未定义", 404, 404);
        }

        return def;
    }

    private async Task<CachedParamDef> GetDefinitionAsync(string key, CancellationToken ct)
    {
        var defs = await GetAllDefinitionsAsync(ct);
        if (!defs.TryGetValue(key.Trim(), out var def))
        {
            throw new BizException($"参数 '{key}' 未定义", 404, 404);
        }

        return def;
    }

    private IReadOnlyDictionary<string, CachedParamDef> GetAllDefinitions()
    {
        if (cache.TryGetValue(ParamCacheKeys.DefsKey, out IReadOnlyDictionary<string, CachedParamDef>? cached)
            && cached is not null)
        {
            return cached;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var rows = db.Queryable<SysParamDef>().Where(d => !d.IsDeleted).ToList();
            return CacheDefinitions(rows);
        }
    }

    private async Task<IReadOnlyDictionary<string, CachedParamDef>> GetAllDefinitionsAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(ParamCacheKeys.DefsKey, out IReadOnlyDictionary<string, CachedParamDef>? cached)
            && cached is not null)
        {
            return cached;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var rows = await db.Queryable<SysParamDef>().Where(d => !d.IsDeleted).ToListAsync(ct);
            return CacheDefinitions(rows);
        }
    }

    private IReadOnlyDictionary<string, CachedParamDef> CacheDefinitions(List<SysParamDef> rows)
    {
        var dict = rows.ToDictionary(
            r => r.Key,
            r => new CachedParamDef(r.Key, r.ValueType, r.DefaultValue, ParseScopes(r.ScopesJson)),
            StringComparer.OrdinalIgnoreCase);

        cache.Set(ParamCacheKeys.DefsKey, (IReadOnlyDictionary<string, CachedParamDef>)dict, TimeSpan.FromMinutes(30));
        return dict;
    }

    private IReadOnlyList<CachedParamValue> GetKeyValues(string key)
    {
        var tenantId = currentTenant.TenantId ?? 0;
        var ver = ParamCacheKeys.GetTenantVersion(cache, tenantId);
        var cacheKey = ParamCacheKeys.KeyValuesKey(tenantId, ver, key);

        if (cache.TryGetValue(cacheKey, out IReadOnlyList<CachedParamValue>? cached) && cached is not null)
        {
            return cached;
        }

        var rows = db.Queryable<SysParamValue>()
            .Where(v => v.Key == key)
            .ToList();

        return CacheKeyValues(cacheKey, rows);
    }

    private async Task<IReadOnlyList<CachedParamValue>> GetKeyValuesAsync(string key, CancellationToken ct)
    {
        var tenantId = currentTenant.TenantId ?? 0;
        var ver = ParamCacheKeys.GetTenantVersion(cache, tenantId);
        var cacheKey = ParamCacheKeys.KeyValuesKey(tenantId, ver, key);

        if (cache.TryGetValue(cacheKey, out IReadOnlyList<CachedParamValue>? cached) && cached is not null)
        {
            return cached;
        }

        var rows = await db.Queryable<SysParamValue>()
            .Where(v => v.Key == key)
            .ToListAsync(ct);

        return CacheKeyValues(cacheKey, rows);
    }

    private IReadOnlyList<CachedParamValue> CacheKeyValues(string cacheKey, List<SysParamValue> rows)
    {
        var list = rows
            .Select(r => new CachedParamValue(r.ScopeType.ToLowerInvariant(), r.ScopeId, r.Value))
            .ToList();
        cache.Set(cacheKey, (IReadOnlyList<CachedParamValue>)list, TimeSpan.FromMinutes(30));
        return list;
    }

    private IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>> GetAllTenantValues(long tenantId)
    {
        var ver = ParamCacheKeys.GetTenantVersion(cache, tenantId);
        var cacheKey = ParamCacheKeys.TenantValuesKey(tenantId, ver);

        if (cache.TryGetValue(cacheKey, out IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>>? cached)
            && cached is not null)
        {
            return cached;
        }

        var rows = db.Queryable<SysParamValue>().ToList();
        return CacheAllTenantValues(cacheKey, rows);
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>>> GetAllTenantValuesAsync(
        long tenantId,
        CancellationToken ct)
    {
        var ver = ParamCacheKeys.GetTenantVersion(cache, tenantId);
        var cacheKey = ParamCacheKeys.TenantValuesKey(tenantId, ver);

        if (cache.TryGetValue(cacheKey, out IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>>? cached)
            && cached is not null)
        {
            return cached;
        }

        var rows = await db.Queryable<SysParamValue>().ToListAsync(ct);
        return CacheAllTenantValues(cacheKey, rows);
    }

    private IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>> CacheAllTenantValues(
        string cacheKey,
        List<SysParamValue> rows)
    {
        var dict = rows
            .GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<CachedParamValue>)g
                    .Select(x => new CachedParamValue(x.ScopeType.ToLowerInvariant(), x.ScopeId, x.Value))
                    .ToList(),
                StringComparer.OrdinalIgnoreCase);

        cache.Set(cacheKey, (IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>>)dict, TimeSpan.FromMinutes(30));
        return dict;
    }

    internal static IReadOnlyList<string> ParseScopes(string scopesJson)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<string>>(scopesJson, AdminJsonOptions.Default);
            return list is { Count: > 0 }
                ? list.Select(s => s.Trim().ToLowerInvariant()).ToList()
                : [ParamScopeTypes.Global];
        }
        catch
        {
            return [ParamScopeTypes.Global];
        }
    }

    /// <summary>
    /// 冻结快照实现：构造时锁定全部定义与当前租户覆盖值副本，脱离数据库与缓存生命周期独立工作。
    /// </summary>
    private sealed class FrozenParamSnapshot(
        IReadOnlyDictionary<string, CachedParamDef> definitions,
        IReadOnlyDictionary<string, IReadOnlyList<CachedParamValue>> valuesByKey) : IParamSnapshot
    {
        private readonly Dictionary<string, CachedParamDef> _defs = new(definitions, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<CachedParamValue>> _values = valuesByKey.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<CachedParamValue>)kv.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);

        public T Get<T>(string key, ParamResolveContext? context = null)
            => ParamResolutionEngine.ConvertValue<T>(GetRaw(key, context));

        public string GetRaw(string key, ParamResolveContext? context = null)
        {
            if (!_defs.TryGetValue(key.Trim(), out var def))
            {
                throw new BizException($"参数 '{key}' 未定义", 404, 404);
            }

            _values.TryGetValue(def.Key, out var values);
            return ParamResolutionEngine.ResolveRaw(def, values ?? [], context);
        }

        public Task<T> GetAsync<T>(string key, ParamResolveContext? context = null, CancellationToken ct = default)
            => Task.FromResult(Get<T>(key, context));

        public Task<string> GetRawAsync(string key, ParamResolveContext? context = null, CancellationToken ct = default)
            => Task.FromResult(GetRaw(key, context));
    }
}

internal static class ParamResolutionEngine
{
    public static string ResolveRaw(
        CachedParamDef def,
        IReadOnlyList<CachedParamValue> values,
        ParamResolveContext? context)
    {
        if (values.Count == 0)
        {
            return def.DefaultValue;
        }

        var ctx = context ?? ParamResolveContext.Empty;
        var globalChecked = false;

        foreach (var scope in def.Scopes)
        {
            switch (scope)
            {
                case ParamScopeTypes.Material when ctx.MaterialId is > 0:
                {
                    var match = FindValue(values, ParamScopeTypes.Material, ctx.MaterialId.Value);
                    if (match is not null) return match;
                    break;
                }
                case ParamScopeTypes.Partner when ctx.PartnerId is > 0:
                {
                    var match = FindValue(values, ParamScopeTypes.Partner, ctx.PartnerId.Value);
                    if (match is not null) return match;
                    break;
                }
                case ParamScopeTypes.Category:
                {
                    foreach (var catId in ctx.GetEffectiveCategoryAncestors())
                    {
                        if (catId <= 0) continue;
                        var match = FindValue(values, ParamScopeTypes.Category, catId);
                        if (match is not null) return match;
                    }
                    break;
                }
                case ParamScopeTypes.Warehouse when ctx.WarehouseId is > 0:
                {
                    var match = FindValue(values, ParamScopeTypes.Warehouse, ctx.WarehouseId.Value);
                    if (match is not null) return match;
                    break;
                }
                case ParamScopeTypes.Global:
                {
                    globalChecked = true;
                    var match = FindValue(values, ParamScopeTypes.Global, 0);
                    if (match is not null) return match;
                    break;
                }
            }
        }

        if (!globalChecked)
        {
            var globalMatch = FindValue(values, ParamScopeTypes.Global, 0);
            if (globalMatch is not null) return globalMatch;
        }

        return def.DefaultValue;
    }

    private static string? FindValue(IReadOnlyList<CachedParamValue> values, string scopeType, long scopeId)
    {
        for (var i = 0; i < values.Count; i++)
        {
            var item = values[i];
            if (item.ScopeId == scopeId && string.Equals(item.ScopeType, scopeType, StringComparison.OrdinalIgnoreCase))
            {
                return item.Value;
            }
        }

        return null;
    }

    public static T ConvertValue<T>(string raw)
    {
        var targetType = typeof(T);
        var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;

        if (underlying == typeof(string))
        {
            return (T)(object)raw;
        }

        if (underlying == typeof(int))
        {
            return (T)(object)int.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        if (underlying == typeof(long))
        {
            return (T)(object)long.Parse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        if (underlying == typeof(decimal))
        {
            return (T)(object)decimal.Parse(raw, NumberStyles.Number, CultureInfo.InvariantCulture);
        }

        if (underlying == typeof(double))
        {
            return (T)(object)double.Parse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        }

        if (underlying == typeof(bool))
        {
            var normalized = raw.Trim();
            var parsed = normalized switch
            {
                "1" => true,
                "0" => false,
                _ => bool.Parse(normalized)
            };
            return (T)(object)parsed;
        }

        if (underlying.IsEnum)
        {
            return (T)Enum.Parse(underlying, raw.Trim(), ignoreCase: true);
        }

        return (T)Convert.ChangeType(raw, underlying, CultureInfo.InvariantCulture);
    }
}
