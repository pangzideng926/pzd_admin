using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// 质量异常单（NC）业务服务契约（S8 B8-01）。
/// </summary>
public interface IQmNcService
{
    Task<PagedResult<NcDto>> GetPageAsync(NcPageQuery query, CancellationToken ct = default);
    Task<NcDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<NcDto> CreateAsync(CreateNcRequest request, CancellationToken ct = default);
    Task<NcDto> CreateFromSourceAsync(CreateNcFromSourceRequest request, CancellationToken ct = default);
    Task<NcDto> UpdateAsync(long id, UpdateNcRequest request, CancellationToken ct = default);
    Task<NcDto> StartReviewAsync(long id, CancellationToken ct = default);
    Task<NcDto> DisposeAsync(long id, DisposeNcRequest request, CancellationToken ct = default);
    Task<NcDto> CloseAsync(long id, CloseNcRequest? request = null, CancellationToken ct = default);
    Task<NcDto> FreezeInventoryAsync(long id, CancellationToken ct = default);
    Task<CapaDto> EscalateToCapaAsync(long id, EscalateNcToCapaRequest? request = null, CancellationToken ct = default);
}
