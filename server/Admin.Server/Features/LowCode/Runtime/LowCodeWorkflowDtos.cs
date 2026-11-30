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
/// 运行时单据状态流转请求（确认 / 取消确认 / 审核 / 反审核 / 驳回 / 关闭 / 重开）。
/// </summary>
public sealed class RuntimeStatusChangeRequest
{
    /// <summary>目标单据主表 ID 集合。</summary>
    public List<long> Ids { get; set; } = [];

    /// <summary>目标单据状态：0=待确认，1=已确认，2=已审核，3=已关闭。</summary>
    public int To { get; set; }

    /// <summary>可选幂等键（兼容从请求体传入）。</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>可选业务去重键。</summary>
    public string? BizDedupKey { get; set; }

    /// <summary>流转/驳回/关闭/重开原因或意见。</summary>
    public string? Opinion { get; set; }

    /// <summary>流转/操作原因（<see cref="Opinion"/> 的别名）。</summary>
    public string? Reason { get; set; }

    /// <summary>超额放行原因（规则开启 <c>overrideWithReason</c> 时使用）。</summary>
    public string? OverrideReason { get; set; }

    /// <summary>级联流转深度（默认 1）。</summary>
    public int? Depth { get; set; }

    /// <summary>已确认放行的 warn 级校验规则 ID 列表。</summary>
    public List<string>? AcknowledgedWarnings { get; set; }
}

/// <summary>
/// 运行时单条单据操作执行请求（<c>POST /api/v1/lc/{code}/{id}/actions/{actionCode}</c>）。
/// </summary>
public sealed class RuntimeActionExecuteRequest
{
    /// <summary>可选幂等键（亦可通过请求头 <c>Idempotency-Key</c> 传入）。</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>可选业务去重键。</summary>
    public string? BizDedupKey { get; set; }

    /// <summary>已确认放行的 warn 级校验规则 ID 列表。</summary>
    public List<string>? AcknowledgedWarnings { get; set; }

    /// <summary>审批/驳回/关闭/重开意见。</summary>
    public string? Opinion { get; set; }

    /// <summary>挂起/撤回等操作原因。</summary>
    public string? Reason { get; set; }

    /// <summary>超额放行原因（下推超额且规则开启 <c>overrideWithReason</c> 时使用）。</summary>
    public string? OverrideReason { get; set; }

    /// <summary>级联流转深度（默认 1）。</summary>
    public int? Depth { get; set; }

    /// <summary>解挂处理说明（<c>builtin.release</c> 必填）。</summary>
    public string? ResultNote { get; set; }

    /// <summary>目标明细表编码（<c>builtin.revokeLine</c> 等按行操作使用）。</summary>
    public string? DetailCode { get; set; }

    /// <summary>目标明细行 ID（<c>builtin.revokeLine</c> 等按行操作使用）。</summary>
    public long? LineId { get; set; }

    /// <summary>操作附带的扩展参数。</summary>
    public Dictionary<string, JsonElement>? Payload { get; set; }
}

/// <summary>
/// 运行时自定义或批量业务操作执行请求（<c>POST /api/v1/lc/{code}/actions/{actionCode}</c>）。
/// </summary>
public sealed class RuntimeCustomActionRequest
{
    /// <summary>选中的单据主表 ID 集合。</summary>
    public List<long> Ids { get; set; } = [];

    /// <summary>可选幂等键（亦可通过请求头 <c>Idempotency-Key</c> 传入）。</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>可选业务去重键。</summary>
    public string? BizDedupKey { get; set; }

    /// <summary>已确认放行的 warn 级校验规则 ID 列表。</summary>
    public List<string>? AcknowledgedWarnings { get; set; }

    /// <summary>审批/驳回/关闭/重开意见。</summary>
    public string? Opinion { get; set; }

    /// <summary>挂起/撤回等操作原因。</summary>
    public string? Reason { get; set; }

    /// <summary>超额放行原因（下推超额且规则开启 <c>overrideWithReason</c> 时使用）。</summary>
    public string? OverrideReason { get; set; }

    /// <summary>级联流转深度（默认 1）。</summary>
    public int? Depth { get; set; }

    /// <summary>解挂处理说明（<c>builtin.release</c> 必填）。</summary>
    public string? ResultNote { get; set; }

    /// <summary>目标明细表编码。</summary>
    public string? DetailCode { get; set; }

    /// <summary>目标明细行 ID。</summary>
    public long? LineId { get; set; }

    /// <summary>操作附带的扩展参数。</summary>
    public Dictionary<string, JsonElement>? Payload { get; set; }
}

/// <summary>
/// 批量操作成功项。
/// </summary>
public sealed class BatchActionSucceededItem
{
    /// <summary>单据 ID。</summary>
    public long Id { get; set; }

    /// <summary>单据编号（若页面含流水号/单号字段）。</summary>
    public string? DocNo { get; set; }
}

/// <summary>
/// 批量操作失败项。
/// </summary>
public sealed class BatchActionFailedItem
{
    /// <summary>单据 ID。</summary>
    public long Id { get; set; }

    /// <summary>单据编号。</summary>
    public string? DocNo { get; set; }

    /// <summary>失败原因。</summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// 批量操作逐单执行结果。
/// </summary>
public sealed class BatchActionResult
{
    /// <summary>成功执行的单据列表。</summary>
    public List<BatchActionSucceededItem> Succeeded { get; set; } = [];

    /// <summary>执行失败的单据列表。</summary>
    public List<BatchActionFailedItem> Failed { get; set; } = [];
}

/// <summary>
/// 13 步命令管线单次执行输出（包含幂等重放标记与载荷）。
/// </summary>
public sealed class PipelineCommandResult
{
    /// <summary>业务响应数据（单条记录 / 状态流转结果 / 操作结果）。</summary>
    public object? Data { get; set; }

    /// <summary>主记录 ID（若有）。</summary>
    public long? RecordId { get; set; }

    /// <summary>主单号（若有）。</summary>
    public string? DocNo { get; set; }

    /// <summary>是否命中幂等缓存重放。</summary>
    public bool Duplicated { get; set; }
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
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? physicalColumnMap = null);
}
