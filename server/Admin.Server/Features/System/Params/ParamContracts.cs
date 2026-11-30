using System.Globalization;

namespace Admin.Server.Features.System.Params;

/// <summary>支持的参数值类型常量。</summary>
public static class ParamValueTypes
{
    public const string Int = "int";
    public const string Decimal = "decimal";
    public const string Bool = "bool";
    public const string String = "string";
    public const string Enum = "enum";
}

/// <summary>支持的参数覆盖维度常量。</summary>
public static class ParamScopeTypes
{
    public const string Material = "material";
    public const string Partner = "partner";
    public const string Category = "category";
    public const string Warehouse = "warehouse";
    public const string Global = "global";
}

/// <summary>枚举型参数的候选项。</summary>
public sealed record ParamEnumOption(string Value, string Label);

/// <summary>代码侧注册的参数定义模型。</summary>
public sealed record ParamDefinition(
    string Key,
    string Name,
    string Module,
    string ValueType,
    string DefaultValue,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<ParamEnumOption>? EnumOptions = null,
    string? Description = null);

/// <summary>
/// 业务模块向参数中心注册参数定义的扩展点接口。
/// </summary>
public interface IParamDefinitionProvider
{
    IEnumerable<ParamDefinition> GetDefinitions();
}

/// <summary>
/// 平台底座内置参数定义提供者。
/// </summary>
public sealed class BuiltinParamDefinitionProvider : IParamDefinitionProvider
{
    public IEnumerable<ParamDefinition> GetDefinitions()
    {
        yield return new ParamDefinition(
            Key: "sys.file.max_size_mb",
            Name: "单文件上传上限(MB)",
            Module: "系统基础",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "20",
            Scopes: [ParamScopeTypes.Global],
            Description: "单个文件允许上传的最大体积（MB）");

        yield return new ParamDefinition(
            Key: "sys.task.default_due_minutes",
            Name: "任务默认超时时间(分钟)",
            Module: "任务中心",
            ValueType: ParamValueTypes.Int,
            DefaultValue: "120",
            Scopes: [ParamScopeTypes.Global],
            Description: "新建任务未显式指定截止时间时的默认超时分钟数");
    }
}

/// <summary>
/// 参数解析上下文，由调用方传入待匹配的细维度标识，避免参数模块直接耦合业务表。
/// </summary>
public sealed record ParamResolveContext(
    long? MaterialId = null,
    long? PartnerId = null,
    IReadOnlyList<long>? CategoryAncestorIds = null,
    long? WarehouseId = null,
    string? CategoryTreePath = null)
{
    public static ParamResolveContext Empty { get; } = new();

    /// <summary>
    /// 按由近到远（叶子到根）顺序返回分类祖先 ID 序列；
    /// 优先使用 <see cref="CategoryAncestorIds"/>，未提供时从 <see cref="CategoryTreePath"/> 解析并反转。
    /// </summary>
    public IReadOnlyList<long> GetEffectiveCategoryAncestors()
    {
        if (CategoryAncestorIds is { Count: > 0 })
        {
            return CategoryAncestorIds;
        }

        if (string.IsNullOrWhiteSpace(CategoryTreePath))
        {
            return [];
        }

        var parts = CategoryTreePath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return [];
        }

        var result = new List<long>(parts.Length);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            if (long.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0)
            {
                result.Add(id);
            }
        }

        return result;
    }
}

/// <summary>只读参数读取器抽象，由实时解析器与命令快照共同实现。</summary>
public interface IParamReader
{
    T Get<T>(string key, ParamResolveContext? context = null);
    string GetRaw(string key, ParamResolveContext? context = null);
    Task<T> GetAsync<T>(string key, ParamResolveContext? context = null, CancellationToken ct = default);
    Task<string> GetRawAsync(string key, ParamResolveContext? context = null, CancellationToken ct = default);
}

/// <summary>
/// 命令内参数快照：创建时锁定当前租户的参数视图，同一命令执行期内结果恒定不变。
/// </summary>
public interface IParamSnapshot : IParamReader
{
}

/// <summary>
/// 参数解析器：支持按定义维度顺序由细到粗回退（含分类树向上查找）、租户缓存与失效、命令快照。
/// </summary>
public interface IParamResolver : IParamReader
{
    IParamSnapshot CreateSnapshot();
    Task<IParamSnapshot> CreateSnapshotAsync(CancellationToken ct = default);
    void InvalidateCache(long tenantId, string? key = null);
}
