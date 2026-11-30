using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Extensibility;

/// <summary>
/// 命令管线第 12 步待写入 Outbox 的消息项。
/// </summary>
public sealed record OutboxEnqueueItem(string Type, object Payload, string? BizKey = null);

/// <summary>
/// 明细级上游单据关联输入项（如拉单/下推场景）。
/// </summary>
public sealed record SourceLineLinkInput(
    long FromId,
    long? FromLineId,
    int? TargetRowIndex = null,
    decimal Qty = 0m);

/// <summary>
/// 上游单据关联参数（如 <c>openPage</c> 创建时同事务写入 <c>lc_doc_link</c>）。
/// </summary>
public sealed record SourceLinkInput(
    string FromPage,
    long FromId,
    long? FromLineId = null,
    decimal Qty = 0m,
    string? RuleCode = null,
    string Action = "openPage",
    IReadOnlyList<SourceLineLinkInput>? LineLinks = null);

/// <summary>
/// 命令管线第 10 步（流转与库存过账副作用）执行上下文（Spec §7.13）。
/// 供 WP5 单据流转与 WP8 过账/条码副作用处理器统一接入，所有操作必须在 <see cref="Db"/> 同事务内完成。
/// </summary>
public sealed class CommandPipelineContext
{
    public required string CommandType { get; init; }
    public required string PageCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public long OrgId { get; init; }
    public string? OperatorAccount { get; init; }
    public required LcPage Page { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public long RecordId { get; init; }
    public IReadOnlyList<long> Ids { get; init; } = [];
    public IDictionary<string, object?> HeaderValues { get; init; } = new Dictionary<string, object?>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, object?>? BeforeHeaderRow { get; init; }
    public IDictionary<string, List<Dictionary<string, object?>>> DetailRows { get; init; } =
        new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, List<Dictionary<string, object?>>>? BeforeDetailRows { get; init; }
    public string? ActionCode { get; init; }
    public PageActionConfig? ActionConfig { get; init; }
    public DocStatus? FromStatus { get; init; }
    public DocStatus? ToStatus { get; init; }
    public string? Opinion { get; init; }
    public string? Reason { get; init; }
    public string? DetailCode { get; init; }
    public long? LineId { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Payload { get; init; }
    public SourceLinkInput? SourceLink { get; init; }
    public IParamSnapshot? ParamSnapshot { get; init; }
    public object? ActionResult { get; set; }
    public List<DiffLogEntry> PendingDiffLogs { get; } = [];
    public List<OutboxEnqueueItem> PendingOutboxMessages { get; } = [];
}

/// <summary>
/// 低代码命令管线第 10 步副作用处理器接口（供后续 WP5 流转回写与 WP8 库存过账接入）。
/// </summary>
public interface ICommandSideEffectHandler
{
    Task ExecuteAsync(CommandPipelineContext ctx, CancellationToken ct = default);
}
