using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.Core;

/// <summary>
/// 基础数据系统表绑定公共元数据与上下文取值工具。
/// </summary>
internal static class MasterDataSystemBindingHelper
{
    public static readonly IReadOnlyList<string> StandardMasterActions =
    [
        "builtin.new",
        "builtin.edit",
        "builtin.view",
        "builtin.delete",
        "builtin.export",
        "builtin.import",
        "builtin.print",
        "builtin.hold",
        "builtin.release"
    ];

    public static readonly IReadOnlyList<string> EmptyStatusFields = [];

    public static IReadOnlyList<string> BuildFilterableFields(
        IReadOnlyList<SystemFieldDescriptor> fields,
        bool includeCreatedAt = true)
    {
        var list = fields.Where(f => f.Filterable).Select(f => f.Code).ToList();
        if (includeCreatedAt && !list.Contains("created_at", StringComparer.Ordinal))
        {
            list.Add("created_at");
        }
        return list;
    }

    public static IReadOnlyList<string> BuildSortableFields(IReadOnlyList<SystemFieldDescriptor> fields)
    {
        var list = fields.Where(f => f.Sortable).Select(f => f.Code).ToList();
        if (!list.Contains("created_at", StringComparer.Ordinal))
        {
            list.Add("created_at");
        }
        if (!list.Contains("updated_at", StringComparer.Ordinal))
        {
            list.Add("updated_at");
        }
        return list;
    }

    public static string? ReadString(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        return val switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement je => je.ToString(),
            _ => Convert.ToString(val, CultureInfo.InvariantCulture)
        };
    }

    public static string? ReadOptionalTrimmedString(IDictionary<string, object?> dict, string key)
    {
        var s = ReadString(dict, key);
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    public static string ReadRequiredTrimmedString(IDictionary<string, object?> dict, string key, string label)
    {
        var s = ReadOptionalTrimmedString(dict, key);
        if (string.IsNullOrEmpty(s))
        {
            throw new BizException($"{label}不能为空", 422, 422);
        }
        return s;
    }

    public static long? ReadNullableLong(IDictionary<string, object?> dict, string key, string label)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        switch (val)
        {
            case long l:
                return l;
            case int i:
                return i;
            case decimal d when d == Math.Truncate(d):
                return Convert.ToInt64(d);
            case JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }:
                return null;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var jl):
                return jl;
            case JsonElement { ValueKind: JsonValueKind.String } je:
            {
                var s = je.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    return null;
                if (long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl))
                    return pl;
                throw new BizException($"{label}标识格式无效", 422, 422);
            }
            case string str:
            {
                if (string.IsNullOrWhiteSpace(str))
                    return null;
                if (long.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl))
                    return pl;
                throw new BizException($"{label}标识格式无效", 422, 422);
            }
            default:
                throw new BizException($"{label}标识格式无效", 422, 422);
        }
    }

    public static long ReadRequiredPositiveLong(IDictionary<string, object?> dict, string key, string label)
    {
        var id = ReadNullableLong(dict, key, label);
        if (!id.HasValue || id.Value <= 0)
        {
            throw new BizException($"{label}不能为空", 422, 422);
        }
        return id.Value;
    }

    public static int? ReadNullableInt(IDictionary<string, object?> dict, string key, string label)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        switch (val)
        {
            case int i:
                return i;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                return (int)l;
            case decimal d when d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue:
                return (int)d;
            case JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }:
                return null;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                return ji;
            case JsonElement { ValueKind: JsonValueKind.String } je:
            {
                var s = je.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    return null;
                if (int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi))
                    return pi;
                throw new BizException($"{label}必须是有效整数", 422, 422);
            }
            case string str:
            {
                if (string.IsNullOrWhiteSpace(str))
                    return null;
                if (int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi))
                    return pi;
                throw new BizException($"{label}必须是有效整数", 422, 422);
            }
            default:
                throw new BizException($"{label}必须是有效整数", 422, 422);
        }
    }

    public static decimal? ReadNullableDecimal(IDictionary<string, object?> dict, string key, string label)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return null;
        }

        switch (val)
        {
            case decimal d:
                return d;
            case int i:
                return i;
            case long l:
                return l;
            case double dbl:
                return Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
            case float flt:
                return Convert.ToDecimal(flt, CultureInfo.InvariantCulture);
            case JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }:
                return null;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDecimal(out var jd):
                return jd;
            case JsonElement { ValueKind: JsonValueKind.String } je:
            {
                var s = je.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    return null;
                if (decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd))
                    return pd;
                throw new BizException($"{label}必须是有效数字", 422, 422);
            }
            case string str:
            {
                if (string.IsNullOrWhiteSpace(str))
                    return null;
                if (decimal.TryParse(str.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var pd))
                    return pd;
                throw new BizException($"{label}必须是有效数字", 422, 422);
            }
            default:
                throw new BizException($"{label}必须是有效数字", 422, 422);
        }
    }

    public static bool ReadBool(IDictionary<string, object?> dict, string key, bool defaultValue = false)
    {
        if (!dict.TryGetValue(key, out var val) || val is null || val is DBNull)
        {
            return defaultValue;
        }

        return val switch
        {
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var n) => n != 0,
            JsonElement { ValueKind: JsonValueKind.String } je => ParseBoolString(je.GetString(), defaultValue),
            string s => ParseBoolString(s, defaultValue),
            _ => defaultValue
        };
    }

    public static int ReadStatus(IDictionary<string, object?> dict, int defaultStatus = MasterDataStatus.Enabled)
    {
        var status = ReadNullableInt(dict, "status", "状态") ?? defaultStatus;
        if (!MasterDataStatus.IsValid(status))
        {
            throw new BizException("状态值仅支持 0（停用）或 1（启用）", 422, 422);
        }
        return status;
    }

    public static async Task EnsureEntityExistsAsync<TEntity>(
        ISqlSugarClient db,
        long id,
        string label,
        CancellationToken ct)
        where TEntity : EntityBase, new()
    {
        var exists = await db.Queryable<TEntity>().Where(e => e.Id == id).AnyAsync(ct);
        if (!exists)
        {
            throw new BizException($"{label}不存在", 422, 422);
        }
    }

    public static async Task EnsureUniqueAsync<TEntity>(
        ISqlSugarClient db,
        Expression<Func<TEntity, bool>> predicate,
        long? excludeId,
        string message,
        CancellationToken ct)
        where TEntity : EntityBase, new()
    {
        var query = db.Queryable<TEntity>().Where(predicate);
        if (excludeId.HasValue)
        {
            query = query.Where(e => e.Id != excludeId.Value);
        }

        if (await query.AnyAsync(ct))
        {
            throw new BizException(message, 422, 422);
        }
    }

    public static void EnsureExpectedVersion(int currentVersion, int? expectedVersion)
    {
        if (expectedVersion.HasValue && currentVersion != expectedVersion.Value)
        {
            throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
        }
    }

    public static long ResolveNewId(SystemWriteContext context)
        => context.RecordId > 0 ? context.RecordId : SnowFlakeSingle.Instance.NextId();

    private static bool ParseBoolString(string? raw, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) || trimmed == "1")
            return true;
        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) || trimmed == "0")
            return false;

        throw new BizException($"布尔值 '{raw}' 格式无效", 422, 422);
    }
}

/// <summary>
/// 基础数据系统表写入适配器抽象基类（统一处理并发、删除引用守卫与不支持流转提示）。
/// </summary>
public abstract class MasterDataSystemPageWriterBase(IMasterDataReferenceGuard referenceGuard) : ISystemPageWriter
{
    protected IMasterDataReferenceGuard ReferenceGuard { get; } = referenceGuard;

    public abstract string SourceCode { get; }

    public abstract Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default);

    public abstract Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default);

    public abstract Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default);

    public virtual Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        throw new BizException($"基础数据 '{SourceCode}' 不支持审批状态流转操作 '{context.Action}'", 422, 422);
    }

    public virtual Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        throw new BizException($"基础数据 '{SourceCode}' 不支持自定义操作 '{context.ActionCode}'", 400, 400);
    }

    protected async Task EnsureCanDeleteAllAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        foreach (var id in ids)
        {
            await ReferenceGuard.EnsureCanDeleteAsync(SourceCode, id, ct);
        }
    }

    protected async Task EnsureCanDisableIfTransitionedAsync(
        int previousStatus,
        int targetStatus,
        long id,
        CancellationToken ct)
    {
        if (previousStatus == MasterDataStatus.Enabled && targetStatus == MasterDataStatus.Disabled)
        {
            await ReferenceGuard.EnsureCanDisableAsync(SourceCode, id, ct);
        }
    }
}
