using Admin.Server.Features.Mes.Completion.Entities;

namespace Admin.Server.Features.Mes.Completion.Services;

/// <summary>
/// 生产谱系追溯、召回报告与受影响库存一键冻结服务契约（S7 B7-02 / B7-03）。
/// </summary>
public interface IMesGenealogyService
{
    Task<IReadOnlyList<GenealogyLinkDto>> RecordFromCompletionAsync(
        MesCompletionReceipt receipt,
        IReadOnlyList<GeneratedBarcodeInfoDto> generatedBarcodes,
        CancellationToken ct = default);

    Task MarkReversedByCompletionAsync(
        long completionReceiptId,
        CancellationToken ct = default);

    Task<GenealogyForwardTraceResultDto> ForwardTraceAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default);

    Task<GenealogyBackwardTraceResultDto> BackwardTraceAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default);

    Task<RecallReportDto> GetRecallReportAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default);

    Task<(byte[] Content, string FileName)> ExportRecallReportAsync(
        GenealogyTraceQuery query,
        CancellationToken ct = default);

    Task<RecallFreezeResultDto> FreezeAffectedInventoryAsync(
        RecallFreezeRequest request,
        CancellationToken ct = default);
}
