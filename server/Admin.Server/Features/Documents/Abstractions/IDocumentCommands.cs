using Admin.Server.Features.Barcode.Dtos;

namespace Admin.Server.Features.Documents.Abstractions;

/// <summary>
/// 通用单据保存请求。
/// </summary>
public sealed class DocumentSaveRequest
{
    public string DocType { get; set; } = string.Empty;
    public DocumentAggregate Document { get; set; } = new();
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
    public int? ExpectedVersion { get; set; }
    public IReadOnlyList<string>? AcknowledgedWarnings { get; set; }
}

/// <summary>
/// 通用单据动作执行请求（Confirm / Audit / Execute / Unexecute / Reject / RevokeLine / Close / Reopen 等）。
/// </summary>
public sealed class DocumentActionRequest
{
    public string DocType { get; set; } = string.Empty;
    public long DocumentId { get; set; }
    public DocAction Action { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
    public int? ExpectedVersion { get; set; }
    public string? Opinion { get; set; }
    public string? Reason { get; set; }
    public long? LineId { get; set; }
    public decimal? Qty { get; set; }
    public long? AllowedStocktakeId { get; set; }
    public bool AllowFifoOverride { get; set; }
    public string? OverrideReason { get; set; }
    public long? AuthorizedByUserId { get; set; }
    public IReadOnlyDictionary<string, object?>? Payload { get; set; }
}

/// <summary>
/// 通用单据扫码请求。
/// </summary>
public sealed class DocumentScanRequest
{
    public string DocType { get; set; } = string.Empty;
    public string ScanValue { get; set; } = string.Empty;
    public long? DocumentId { get; set; }
    public DocumentAggregate? Document { get; set; }
    public long? LineId { get; set; }
}

/// <summary>
/// 通用单据命令执行结果。
/// </summary>
public sealed class DocumentCommandResult
{
    public DocumentAggregate Document { get; init; } = new();
    public bool Duplicated { get; init; }
    public bool AutoAudited { get; init; }
    public long? PostingId { get; init; }
    public long? ReversedPostingId { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public object? Data { get; init; }

    /// <summary>本次过账连带生成的下游单据，例如暂收生成的来料检验单。</summary>
    public string? RelatedDocType { get; set; }

    public string? RelatedDocNo { get; set; }
}

/// <summary>
/// 通用单据扫码校验结果。
/// </summary>
public sealed class DocumentScanResult
{
    public ScanResolveResultDto ScanResult { get; init; } = new();
    public long? MatchedLineId { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// 历史已审未过账单据单条补过账结果。
/// </summary>
public sealed record LegacyRemediationSingleResult(
    string Status,
    string DocNo,
    long? PostingId,
    string Message);

/// <summary>
/// 通用单据命令入口契约（Web 与 PDA 共用，Spec §12.1）。
/// </summary>
public interface IDocumentCommands
{
    Task<DocumentCommandResult> SaveAsync(DocumentSaveRequest request, CancellationToken ct = default);
    Task<DocumentCommandResult> ExecuteActionAsync(DocumentActionRequest request, CancellationToken ct = default);
    Task<DocumentScanResult> ScanAsync(DocumentScanRequest request, CancellationToken ct = default);
    Task<DocumentAggregate?> GetByIdAsync(string docType, long id, CancellationToken ct = default);
    Task DeleteAsync(string docType, long id, string? idempotencyKey = null, CancellationToken ct = default);
    Task<LegacyRemediationSingleResult> RemediateLegacyUnpostedAsync(string docType, long documentId, CancellationToken ct = default);
}
