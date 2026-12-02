using System.Text.Json;
using Admin.Server.Features.LowCode.Config;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 运行时页面元数据响应 DTO（仅基于已发布快照）。
/// </summary>
public sealed class RuntimePageMetaDto
{
    /// <summary>页面 ID（通过全局转换器序列化为字符串）。</summary>
    public long PageId { get; set; }

    /// <summary>页面编码。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>页面名称。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>当前已发布版本号。</summary>
    public int Version { get; set; }

    /// <summary>已发布版本的完整页面配置快照。</summary>
    public PageConfig Config { get; set; } = new();

    /// <summary>当前用户的字段级权限映射（键为 <c>header.{field}</c> 或 <c>details.{detail}.{field}</c>）。</summary>
    public IReadOnlyDictionary<string, string> FieldPermissions { get; set; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>当前用户在该页面下拥有的操作权限码集合（<c>lc:{code}:*</c>）。</summary>
    public IReadOnlyList<string> Permissions { get; set; } = [];
}

/// <summary>
/// 运行时列表分页查询请求。
/// </summary>
public sealed class RuntimePageQueryRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    /// <summary>页码（从 1 开始）。</summary>
    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    /// <summary>每页条数（1..200）。</summary>
    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 200 ? 200 : value;
    }

    /// <summary>快速关键字搜索内容。</summary>
    public string? Keyword { get; set; }

    /// <summary>结构化查询条件列表（按“且”组合）。</summary>
    public List<RuntimeQueryCondition>? Conditions { get; set; }

    /// <summary>排序字段编码。</summary>
    public string? SortBy { get; set; }

    /// <summary>是否降序排序。</summary>
    public bool? SortDesc { get; set; }

    /// <summary>是否计算并返回后端全量汇总（null 时采用页面配置 basic.showTotalSummary，默认为 true）。</summary>
    public bool? IncludeSummary { get; set; }
}

/// <summary>
/// 运行时单条查询条件。
/// </summary>
public sealed class RuntimeQueryCondition
{
    /// <summary>字段编码。</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>操作符：contains | eq | neq | gt | lt | between | isEmpty。</summary>
    public string Op { get; set; } = "eq";

    /// <summary>条件值（或区间起始值）。</summary>
    public JsonElement? Value { get; set; }

    /// <summary>区间结束值（仅 between 使用）。</summary>
    public JsonElement? ValueEnd { get; set; }
}

/// <summary>
/// 运行时批量软删除请求。
/// </summary>
public sealed class RuntimeBatchDeleteRequest
{
    /// <summary>待删除的主表记录 ID 列表（兼容字符串与数字形式的雪花 ID）。</summary>
    public List<long> Ids { get; set; } = [];
}

/// <summary>
/// 数据源选项查询请求（<c>POST /api/v1/lc/options</c>）。
/// </summary>
public sealed class RuntimeOptionsQueryRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    /// <summary>数据源引用配置。</summary>
    public DataSourceRef Source { get; set; } = new();

    /// <summary>关键字过滤。</summary>
    public string? Keyword { get; set; }

    /// <summary>页码（从 1 开始）。</summary>
    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    /// <summary>每页条数（1..200）。</summary>
    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 200 ? 200 : value;
    }

    /// <summary>按已选值回显过滤的值集合。</summary>
    public List<JsonElement>? Values { get; set; }

    /// <summary>SQL 数据源动态参数值映射（不得包含系统保留参数）。</summary>
    public Dictionary<string, JsonElement>? Params { get; set; }
}

/// <summary>
/// 运行时列表导出请求（支持 csv / xlsx）。
/// </summary>
public sealed class RuntimeExportRequest
{
    /// <summary>导出格式：csv（默认）或 xlsx。</summary>
    public string? Format { get; set; }

    /// <summary>快速关键字搜索内容。</summary>
    public string? Keyword { get; set; }

    /// <summary>结构化查询条件列表（按“且”组合）。</summary>
    public List<RuntimeQueryCondition>? Conditions { get; set; }

    /// <summary>排序字段编码。</summary>
    public string? SortBy { get; set; }

    /// <summary>是否降序排序。</summary>
    public bool? SortDesc { get; set; }

    /// <summary>可选指定导出的记录 ID 列表。</summary>
    public List<long>? Ids { get; set; }
}

/// <summary>
/// 运行时批量打印数据组装请求。
/// </summary>
public sealed class RuntimePrintDataRequest
{
    /// <summary>待打印的单据主键 ID 列表。</summary>
    public List<long> Ids { get; set; } = [];
}

/// <summary>
/// 运行时列表汇总查询请求（沿用列表筛选条件）。
/// </summary>
public sealed class RuntimeSummaryRequest
{
    /// <summary>快速关键字搜索内容。</summary>
    public string? Keyword { get; set; }

    /// <summary>结构化查询条件列表（按“且”组合）。</summary>
    public List<RuntimeQueryCondition>? Conditions { get; set; }
}

/// <summary>
/// 数据源选项单条结果。
/// </summary>
public sealed class RuntimeOptionItem
{
    /// <summary>选项值。</summary>
    public object? Value { get; set; }

    /// <summary>选项显示标签。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>来源原始记录字段字典（供 <c>source.fill</c> 自动带出）。</summary>
    public Dictionary<string, object?>? Raw { get; set; }
}

/// <summary>
/// 数据源选项查询响应。
/// </summary>
public sealed class RuntimeOptionsResponse
{
    /// <summary>当前页选项列表。</summary>
    public IReadOnlyList<RuntimeOptionItem> Items { get; set; } = [];

    /// <summary>匹配总条数。</summary>
    public int Total { get; set; }
}

/// <summary>
/// 运行时规则上下文参数按需解析请求（<c>POST /api/v1/lc/{code}/resolve-params</c>）。
/// </summary>
public sealed class RuntimeResolveParamsRequest
{
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public long? CategoryId { get; set; }
    public long? WarehouseId { get; set; }
    public List<string>? Keys { get; set; }
}
