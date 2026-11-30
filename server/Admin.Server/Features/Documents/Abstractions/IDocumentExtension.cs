using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.Documents.Abstractions;

/// <summary>
/// 单据扩展点生命周期上下文（在单事务内触发，抛异常将回滚当前事务）。
/// </summary>
public sealed class DocumentExtensionContext
{
    public required DocTypeDefinition Definition { get; init; }
    public required DocumentAggregate Document { get; init; }
    public required DocAction Action { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public long OrgId { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public IParamSnapshot? ParamSnapshot { get; init; }
    public string? Opinion { get; init; }
    public string? Reason { get; init; }
    public long? LineId { get; init; }
    public IReadOnlyDictionary<string, object?>? Payload { get; init; }
    public PostingBatchResult? PostingResult { get; set; }
    public StockExecutionResult? StockResult { get; set; }
    public List<string> Warnings { get; } = [];
    public Dictionary<string, object?> Items { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 通用单据业务扩展点契约：供后续业务期挂载（如暂收需检自动生 IQC、盘点冻结下发、报废锁扣等）。
/// </summary>
public interface IDocumentExtension
{
    string Code { get; }

    Task BeforeSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
        => BeforeActionAsync(context, ct);

    Task AfterSaveAsync(DocumentExtensionContext context, CancellationToken ct = default)
        => AfterActionAsync(context, ct);

    Task BeforeActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
        => Task.CompletedTask;

    Task AfterActionAsync(DocumentExtensionContext context, CancellationToken ct = default)
        => Task.CompletedTask;
}
