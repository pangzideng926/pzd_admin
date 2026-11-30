using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 自动推单/定时流转执行日志状态常量。
/// </summary>
public static class LcPushLogStatus
{
    /// <summary>成功生成目标单据并达到目标状态。</summary>
    public const string Success = "Success";

    /// <summary>字段不齐或校验未过，已按 <c>draftWithTask</c> 生成草稿并推送待办任务。</summary>
    public const string Draft = "Draft";

    /// <summary>推单失败，等待人工在执行记录中重试。</summary>
    public const string Failed = "Failed";
}

/// <summary>
/// 低代码自动推单与定时流转执行记录实体，对应表 <c>lc_push_log</c>（Spec §7.12）。
/// 以 <c>(tenant_id, rule_code, source_id, COALESCE(source_line_id, 0), event)</c> 为幂等唯一键。
/// </summary>
[SugarTable("lc_push_log")]
public class LcPushLog : EntityBase
{
    /// <summary>流转规则编码。</summary>
    [SugarColumn(ColumnName = "rule_code", Length = 64)]
    public string RuleCode { get; set; } = string.Empty;

    /// <summary>来源页面编码。</summary>
    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    /// <summary>来源单据主表 ID。</summary>
    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    /// <summary>来源明细行 ID（按单头触发时为空）。</summary>
    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    /// <summary>触发事件标识（如 audited / confirmed / schedule:2026-11-30）。</summary>
    [SugarColumn(ColumnName = "event", Length = 128)]
    public string Event { get; set; } = string.Empty;

    /// <summary>级联推单深度（从 1 开始，超过 5 层中止并记异常）。</summary>
    [SugarColumn(ColumnName = "depth")]
    public int Depth { get; set; } = 1;

    /// <summary>执行状态：<c>Success</c> / <c>Draft</c> / <c>Failed</c>。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = LcPushLogStatus.Success;

    /// <summary>目标页面编码。</summary>
    [SugarColumn(ColumnName = "target_page", Length = 64)]
    public string TargetPage { get; set; } = string.Empty;

    /// <summary>生成的目标单据主表 ID（失败时可为空）。</summary>
    [SugarColumn(ColumnName = "target_id", IsNullable = true)]
    public long? TargetId { get; set; }

    /// <summary>关联推送的任务中心任务 ID（<c>Draft</c> 或接收方确认时生成）。</summary>
    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    /// <summary>失败或降级草稿原因详情。</summary>
    [SugarColumn(ColumnName = "error", ColumnDataType = "text", IsNullable = true)]
    public string? Error { get; set; }

    /// <summary>链路追踪 TraceId。</summary>
    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }

    /// <summary>累计尝试次数。</summary>
    [SugarColumn(ColumnName = "attempts")]
    public int Attempts { get; set; } = 1;
}
