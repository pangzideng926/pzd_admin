using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// S5 B5-01 MES 派工与工序排程服务契约。
/// </summary>
public interface IMesDispatchService
{
    Task<PagedResult<PendingDispatchOperationDto>> GetPendingOperationsAsync(PendingDispatchQuery query, CancellationToken ct = default);
    Task<PagedResult<MesDispatchDto>> GetDispatchesAsync(DispatchQuery query, CancellationToken ct = default);
    Task<MesDispatchDto> GetDispatchByIdAsync(long id, CancellationToken ct = default);
    Task<BatchDispatchResultDto> BatchDispatchAsync(BatchDispatchRequest request, CancellationToken ct = default);
    Task<MesDispatchDto> CreateDispatchAsync(DispatchItemInput request, CancellationToken ct = default);
    Task<MesDispatchDto> UpdateDispatchAsync(long id, UpdateDispatchRequest request, CancellationToken ct = default);
    Task<MesDispatchDto> CancelDispatchAsync(long id, string? reason = null, CancellationToken ct = default);
    Task<IReadOnlyList<MesOperatorOptionDto>> GetOperatorsAsync(CancellationToken ct = default);
}
