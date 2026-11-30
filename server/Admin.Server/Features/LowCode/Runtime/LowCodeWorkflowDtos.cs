using System.Text.Json;
using Admin.Server.Features.LowCode.Config;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 运行时列表分页查询结果（在常规分页结构基础上附加列汇总字典）。
/// </summary>
public sealed class RuntimePageResult
{
    /// <summary>当前页数据行列表。</summary>
    public IReadOnlyList<Dictionary<string, object?>> Items { get; init; } = [];

    /// <summary>符合条件的总条数。</summary>
    public int Total { get; init; }

    /// <summary>当前页码。</summary>
    public int Page { get; init; }

    /// <summary>每页条数。</summary>
    public int PageSize { get; init; }

    /// <summary>列汇总结果（键为字段编码，值为 sum / avg / count 计算结果）。</summary>
    public Dictionary<string, decimal?> Summary { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 运行时单据状态流转请求（确认 / 取消确认 / 审核 / 反审核）。
/// </summary>
public sealed class RuntimeStatusChangeRequest
{
    /// <summary>目标单据主表 ID 集合。</summary>
    public List<long> Ids { get; set; } = [];

    /// <summary>目标单据状态：0=待确认，1=已确认，2=已审核。</summary>
    public int To { get; set; }
}

/// <summary>
/// 运行时自定义业务操作执行请求。
/// </summary>
public sealed class RuntimeCustomActionRequest
{
    /// <summary>选中的单据主表 ID 集合。</summary>
    public List<long> Ids { get; set; } = [];

    /// <summary>操作附带的扩展参数。</summary>
    public Dictionary<string, JsonElement>? Payload { get; set; }
}

/// <summary>
/// 低代码列表全量汇总查询服务接口（供运行时列表查询在有汇总列时调用）。
/// </summary>
public interface ILowCodeSummaryService
{
    /// <summary>根据过滤条件与可见汇总字段计算全量汇总值。</summary>
    Task<Dictionary<string, decimal?>> ComputeSummaryAsync(
        string physicalTable,
        string whereClause,
        IReadOnlyList<SugarParameter> parameters,
        IReadOnlyList<FieldConfig> visibleSummaryFields,
        CancellationToken ct = default);
}
