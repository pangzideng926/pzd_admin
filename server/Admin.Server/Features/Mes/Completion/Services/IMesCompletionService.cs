using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Completion.Services;

/// <summary>
/// 生产完工入库单应用服务契约（S7 B7-01）。
/// </summary>
public interface IMesCompletionService
{
    Task<PagedResult<CompletionReceiptDto>> GetReceiptsAsync(
        CompletionReceiptQuery query,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> GetReceiptByIdAsync(
        long id,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> CreateReceiptAsync(
        CreateCompletionReceiptRequest request,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> CreateAndAuditReceiptAsync(
        CreateAndAuditCompletionReceiptRequest request,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> UpdateReceiptAsync(
        long id,
        UpdateCompletionReceiptRequest request,
        CancellationToken ct = default);

    Task DeleteReceiptAsync(
        long id,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> AuditReceiptAsync(
        long id,
        AuditCompletionReceiptRequest? request = null,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> UnauditReceiptAsync(
        long id,
        CancellationToken ct = default);

    Task<CompletionReceiptDto> CancelReceiptAsync(
        long id,
        CancellationToken ct = default);
}
