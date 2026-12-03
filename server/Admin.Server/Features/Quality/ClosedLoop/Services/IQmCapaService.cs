using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// CAPA / 8D 纠正与预防措施闭环服务契约（S8 B8-02）。
/// </summary>
public interface IQmCapaService
{
    Task<PagedResult<CapaDto>> GetPageAsync(CapaPageQuery query, CancellationToken ct = default);
    Task<CapaDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<CapaDto> CreateAsync(CreateCapaRequest request, CancellationToken ct = default);
    Task<CapaDto> UpdateAsync(long id, UpdateCapaRequest request, CancellationToken ct = default);
    Task<CapaDto> StartInvestigationAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default);
    Task<CapaDto> StartActioningAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default);
    Task<CapaDto> SubmitVerificationAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default);
    Task<CapaDto> CloseAsync(long id, AdvanceCapaStageRequest? request = null, CancellationToken ct = default);
    Task<CapaActionDto> AddActionAsync(long capaId, CreateCapaActionRequest request, CancellationToken ct = default);
    Task<CapaActionDto> CompleteActionAsync(long capaId, long actionId, CompleteCapaActionRequest? request = null, CancellationToken ct = default);
    Task<CapaActionDto> VerifyActionAsync(long capaId, long actionId, CompleteCapaActionRequest? request = null, CancellationToken ct = default);
    Task<CapaOverdueScanResult> ScanOverdueAsync(ScanCapaOverdueRequest? request = null, CancellationToken ct = default);
}
