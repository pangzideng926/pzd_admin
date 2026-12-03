using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.Picking.Dtos;

namespace Admin.Server.Features.Warehouse.Picking.Services;

/// <summary>
/// 波次管理（<c>wms_wave</c>）核心服务契约（S1 B1-04）。
/// </summary>
public interface IWaveService
{
    Task<PagedResult<WaveSummaryDto>> GetPageAsync(WavePageQuery query, CancellationToken ct = default);
    Task<WaveDetailDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<WaveDetailDto> CreateAsync(CreateWaveRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<WaveDetailDto>> AutoGroupAsync(AutoGroupWaveRequest request, CancellationToken ct = default);
    Task<WaveDetailDto> ReleaseAsync(long id, ReleaseWaveRequest? request = null, CancellationToken ct = default);
    Task<WaveDetailDto> SplitAsync(long id, SplitWaveRequest request, CancellationToken ct = default);
    Task<WaveDetailDto> RollbackAsync(long id, RollbackWaveRequest? request = null, CancellationToken ct = default);
    Task<WaveDetailDto> CancelAsync(long id, string? reason = null, CancellationToken ct = default);
}
