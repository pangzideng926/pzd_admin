using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Params.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Params;

public interface IParamService
{
    Task<List<ParamModuleGroupDto>> GetGroupedAsync(ParamQuery query, CancellationToken ct = default);
    Task<List<ParamValueDto>> GetValuesByKeyAsync(string key, CancellationToken ct = default);
    Task<ParamValueDto> UpsertValueAsync(string key, ParamValueSaveRequest request, CancellationToken ct = default);
    Task DeleteValueAsync(long id, CancellationToken ct = default);
}

public sealed class ParamService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IParamResolver paramResolver) : IParamService
{
    public async Task<List<ParamModuleGroupDto>> GetGroupedAsync(ParamQuery query, CancellationToken ct = default)
    {
        var moduleFilter = query.Module?.Trim();
        var keyword = query.Keyword?.Trim();

        List<SysParamDef> defs;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            defs = await db.Queryable<SysParamDef>()
                .Where(d => !d.IsDeleted)
                .WhereIF(!string.IsNullOrEmpty(moduleFilter), d => d.Module == moduleFilter)
                .WhereIF(!string.IsNullOrEmpty(keyword),
                    d => d.Key.Contains(keyword!) || d.Name.Contains(keyword!) || (d.Description != null && d.Description.Contains(keyword!)))
                .OrderBy(d => d.Module)
                .OrderBy(d => d.Key)
                .ToListAsync(ct);
        }

        if (defs.Count == 0)
        {
            return [];
        }

        var keys = defs.Select(d => d.Key).ToList();
        var allValues = await db.Queryable<SysParamValue>()
            .Where(v => keys.Contains(v.Key))
            .OrderBy(v => v.ScopeType)
            .OrderBy(v => v.ScopeId)
            .ToListAsync(ct);

        var valuesByKey = allValues
            .GroupBy(v => v.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(MapValueDto).ToList(), StringComparer.OrdinalIgnoreCase);

        return defs
            .GroupBy(d => d.Module)
            .Select(g => new ParamModuleGroupDto
            {
                Module = g.Key,
                Items = g.Select(d =>
                {
                    valuesByKey.TryGetValue(d.Key, out var vals);
                    vals ??= [];
                    var globalVal = vals.FirstOrDefault(v =>
                        string.Equals(v.ScopeType, ParamScopeTypes.Global, StringComparison.OrdinalIgnoreCase)
                        && v.ScopeId == 0)?.Value;

                    return new ParamDefWithValuesDto
                    {
                        Id = d.Id,
                        Key = d.Key,
                        Name = d.Name,
                        Module = d.Module,
                        ValueType = d.ValueType,
                        DefaultValue = d.DefaultValue,
                        Scopes = ParamResolver.ParseScopes(d.ScopesJson),
                        EnumOptions = ParseEnumOptions(d.EnumOptionsJson),
                        Description = d.Description,
                        GlobalValue = globalVal,
                        EffectiveGlobalValue = globalVal ?? d.DefaultValue,
                        OverrideCount = vals.Count,
                        Values = vals
                    };
                }).ToList()
            })
            .ToList();
    }

    public async Task<List<ParamValueDto>> GetValuesByKeyAsync(string key, CancellationToken ct = default)
    {
        var def = await RequireDefAsync(key, ct);
        var values = await db.Queryable<SysParamValue>()
            .Where(v => v.Key == def.Key)
            .OrderBy(v => v.ScopeType)
            .OrderBy(v => v.ScopeId)
            .ToListAsync(ct);

        return values.Select(MapValueDto).ToList();
    }

    public async Task<ParamValueDto> UpsertValueAsync(string key, ParamValueSaveRequest request, CancellationToken ct = default)
    {
        var def = await RequireDefAsync(key, ct);
        var scopeType = request.ScopeType.Trim().ToLowerInvariant();
        var allowedScopes = ParamResolver.ParseScopes(def.ScopesJson);

        if (!allowedScopes.Contains(scopeType, StringComparer.OrdinalIgnoreCase))
        {
            throw new BizException($"参数 '{def.Key}' 不允许在维度 '{scopeType}' 下配置覆盖值");
        }

        var scopeId = scopeType == ParamScopeTypes.Global ? 0 : request.ScopeId;
        if (scopeType != ParamScopeTypes.Global && scopeId <= 0)
        {
            throw new BizException($"维度 '{scopeType}' 必须指定有效的 ScopeId");
        }

        var normalizedValue = ValidateAndNormalizeValue(def, request.Value);

        var existing = await db.Queryable<SysParamValue>()
            .Where(v => v.Key == def.Key && v.ScopeType == scopeType && v.ScopeId == scopeId)
            .FirstAsync(ct);

        if (existing is not null)
        {
            existing.Value = normalizedValue;
            await db.Updateable(existing).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            InvalidateTenantParamCache(def.Key);
            return MapValueDto(existing);
        }

        var entity = new SysParamValue
        {
            Key = def.Key,
            ScopeType = scopeType,
            ScopeId = scopeId,
            Value = normalizedValue
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        InvalidateTenantParamCache(def.Key);
        return MapValueDto(entity);
    }

    public async Task DeleteValueAsync(long id, CancellationToken ct = default)
    {
        var existing = await db.Queryable<SysParamValue>()
            .Where(v => v.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("参数覆盖值不存在", 404, 404);

        await db.SoftDeleteByIdAsync<SysParamValue>(id, currentUser.UserId);
        InvalidateTenantParamCache(existing.Key);
    }

    private async Task<SysParamDef> RequireDefAsync(string key, CancellationToken ct)
    {
        var normalizedKey = key.Trim();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            return await db.Queryable<SysParamDef>()
                .Where(d => d.Key == normalizedKey && !d.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException($"参数 '{normalizedKey}' 不存在", 404, 404);
        }
    }

    private void InvalidateTenantParamCache(string key)
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        paramResolver.InvalidateCache(tenantId, key);
    }

    private static string ValidateAndNormalizeValue(SysParamDef def, string rawValue)
    {
        var trimmed = rawValue.Trim();
        var valueType = def.ValueType.Trim().ToLowerInvariant();

        switch (valueType)
        {
            case ParamValueTypes.Int:
                if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                {
                    throw new BizException($"参数 '{def.Key}' 的值必须为整数");
                }
                return intVal.ToString(CultureInfo.InvariantCulture);

            case ParamValueTypes.Decimal:
                if (!decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal))
                {
                    throw new BizException($"参数 '{def.Key}' 的值必须为数值");
                }
                return decVal.ToString(CultureInfo.InvariantCulture);

            case ParamValueTypes.Bool:
                if (trimmed is "1") return "true";
                if (trimmed is "0") return "false";
                if (!bool.TryParse(trimmed, out var boolVal))
                {
                    throw new BizException($"参数 '{def.Key}' 的值必须为布尔值 (true/false)");
                }
                return boolVal ? "true" : "false";

            case ParamValueTypes.Enum:
                var options = ParseEnumOptions(def.EnumOptionsJson);
                if (options is { Count: > 0 } && !options.Any(o => string.Equals(o.Value, trimmed, StringComparison.Ordinal)))
                {
                    throw new BizException($"参数 '{def.Key}' 的值不在允许的枚举选项内");
                }
                return trimmed;

            default:
                return rawValue;
        }
    }

    private static List<ParamEnumOption>? ParseEnumOptions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<ParamEnumOption>>(json, AdminJsonOptions.Default);
        }
        catch
        {
            return null;
        }
    }

    private static ParamValueDto MapValueDto(SysParamValue entity)
        => new()
        {
            Id = entity.Id,
            Key = entity.Key,
            ScopeType = entity.ScopeType,
            ScopeId = entity.ScopeId,
            Value = entity.Value,
            UpdatedBy = entity.UpdatedBy,
            UpdatedAt = entity.UpdatedAt
        };
}
