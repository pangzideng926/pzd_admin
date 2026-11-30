using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.MasterData.SystemBinding.ProdQuality;

/// <summary>
/// 生产与质量基础数据系统写入适配器共享辅助方法。
/// </summary>
internal static class ProdQualityWriterHelper
{
    public static readonly IReadOnlyList<string> StandardMasterActions =
    [
        "builtin.new",
        "builtin.edit",
        "builtin.view",
        "builtin.delete",
        "builtin.export",
        "builtin.import",
        "enable",
        "disable"
    ];

    public static long ResolveOrgId(SystemWriteContext context, ICurrentUser? currentUser)
        => context.OrgId > 0 ? context.OrgId : (currentUser?.OrgId ?? 0);

    public static string? ReadString(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
            return null;

        return val switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            _ => Convert.ToString(val, CultureInfo.InvariantCulture)
        };
    }

    public static int? ReadInt(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
            return null;

        return val switch
        {
            int i => i,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            decimal m when m is >= int.MinValue and <= int.MaxValue => (int)m,
            double d when d is >= int.MinValue and <= int.MaxValue => (int)d,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var i) => i,
            JsonElement { ValueKind: JsonValueKind.String } je
                when int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    public static long? ReadLong(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
            return null;

        return val switch
        {
            long l => l,
            int i => i,
            decimal m => (long)m,
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var l) => l,
            JsonElement { ValueKind: JsonValueKind.String } je
                when long.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    public static decimal? ReadDecimal(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
            return null;

        return val switch
        {
            decimal d => d,
            int i => i,
            long l => l,
            double dbl => Convert.ToDecimal(dbl, CultureInfo.InvariantCulture),
            float flt => Convert.ToDecimal(flt, CultureInfo.InvariantCulture),
            JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDecimal(out var dec) => dec,
            JsonElement { ValueKind: JsonValueKind.String } je
                when decimal.TryParse(je.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) => parsed,
            string s when decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    public static bool ReadBool(IDictionary<string, object?> dict, string key, bool defaultValue = false)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
            return defaultValue;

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

    private static bool ParseBoolString(string? raw, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return defaultValue;

        var trimmed = raw.Trim();
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1" || trimmed == "是")
            return true;
        if (trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed == "0" || trimmed == "否")
            return false;

        return defaultValue;
    }

    public static DateTime? ReadDateTime(IDictionary<string, object?> dict, string key)
    {
        if (!dict.TryGetValue(key, out var val) || val is null)
            return null;

        if (val is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);

        if (val is DateOnly dOnly)
            return dOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var str = ReadString(dict, key)?.Trim();
        if (string.IsNullOrEmpty(str))
            return null;

        if (DateOnly.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDateOnly))
            return parsedDateOnly.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDt))
            return DateTime.SpecifyKind(parsedDt, DateTimeKind.Utc);

        return null;
    }

    public static int ResolveStatusOrDefault(IDictionary<string, object?> dict, int defaultStatus)
    {
        var status = ReadInt(dict, "status") ?? defaultStatus;
        if (!MasterDataStatus.IsValid(status))
            throw new BizException("状态值无效，必须为 1(启用) 或 0(停用)", 422, 422);
        return status;
    }

    public static string RequireNonEmptyCode(IDictionary<string, object?> dict, string label)
    {
        var code = ReadString(dict, "code")?.Trim();
        if (string.IsNullOrWhiteSpace(code))
            throw new BizException($"{label}编码不能为空", 422, 422);
        return code;
    }

    public static string RequireNonEmptyName(IDictionary<string, object?> dict, string label)
    {
        var name = ReadString(dict, "name")?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new BizException($"{label}名称不能为空", 422, 422);
        return name;
    }

    public static void EnsureVersionMatch(int actualVersion, int? expectedVersion)
    {
        if (expectedVersion.HasValue && actualVersion != expectedVersion.Value)
            throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
    }

    public static async Task<object?> ExecuteStandardEnableDisableAsync<TEntity>(
        SystemActionContext context,
        IMasterDataReferenceGuard referenceGuard,
        string entityType,
        string entityDisplayName,
        Func<TEntity, int> getStatus,
        Action<TEntity, int> setStatus,
        Func<TEntity, int> getVersion,
        Action<TEntity, int> setVersion,
        Func<TEntity, CancellationToken, Task>? beforeEnableAsync = null,
        CancellationToken ct = default)
        where TEntity : EntityBase, new()
    {
        var action = (string.IsNullOrWhiteSpace(context.Handler) ? context.ActionCode : context.Handler)
            .Trim()
            .ToLowerInvariant();

        if (action is not ("enable" or "disable"))
        {
            throw new BizException($"{entityDisplayName}不支持操作 '{context.ActionCode}'", 400, 400);
        }

        if (context.Ids.Count == 0)
        {
            return new { updated = 0 };
        }

        var targetStatus = action == "enable" ? MasterDataStatus.Enabled : MasterDataStatus.Disabled;
        var items = await context.Db.Queryable<TEntity>()
            .Where(x => context.Ids.Contains(x.Id))
            .ToListAsync(ct);

        if (items.Count != context.Ids.Count)
        {
            throw new BizException($"部分{entityDisplayName}记录不存在", 404, 404);
        }

        var now = DateTime.UtcNow;
        var updatedCount = 0;

        foreach (var item in items)
        {
            if (getStatus(item) == targetStatus)
                continue;

            if (targetStatus == MasterDataStatus.Disabled)
            {
                await referenceGuard.EnsureCanDisableAsync(entityType, item.Id, ct);
            }
            else if (beforeEnableAsync is not null)
            {
                await beforeEnableAsync(item, ct);
            }

            setStatus(item, targetStatus);
            setVersion(item, getVersion(item) + 1);
            item.UpdatedBy = context.UserId;
            item.UpdatedAt = now;

            await context.Db.Updateable(item)
                .UpdateColumns("Status", "Version", nameof(EntityBase.UpdatedBy), nameof(EntityBase.UpdatedAt))
                .ExecuteCommandAsync(ct);

            updatedCount++;
        }

        return new { updated = updatedCount, status = targetStatus };
    }
}
