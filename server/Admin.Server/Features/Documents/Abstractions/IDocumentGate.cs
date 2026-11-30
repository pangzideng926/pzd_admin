using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.System.Params;
using SqlSugar;

namespace Admin.Server.Features.Documents.Abstractions;

/// <summary>
/// 通用单据门禁校验上下文。
/// </summary>
public sealed class DocumentGateContext
{
    public required DocTypeDefinition Definition { get; init; }
    public required DocumentAggregate Document { get; init; }
    public required DocGateStage Stage { get; init; }
    public DocAction? Action { get; init; }
    public GateBinding? Binding { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public IParamSnapshot? ParamSnapshot { get; init; }
    public ScanResolveResultDto? ScanResult { get; init; }
    public DocumentLine? TargetLine { get; init; }
    public IReadOnlyDictionary<string, object?>? ActionPayload { get; init; }

    /// <summary>警告级门禁输出的可继续提示消息列表（如出库审核可用量提示）。</summary>
    public List<string> Warnings { get; } = [];
}

/// <summary>
/// 通用单据门禁契约：由代码编写，对 Web 与 PDA 所有入口统一生效。
/// </summary>
public interface IDocumentGate
{
    string Code { get; }
    Task EvaluateAsync(DocumentGateContext context, CancellationToken ct = default);
}
