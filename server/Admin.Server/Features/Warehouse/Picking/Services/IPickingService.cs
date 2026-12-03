using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.Picking.Dtos;

namespace Admin.Server.Features.Warehouse.Picking.Services;

/// <summary>
/// 拣货单（<c>wms_pick_list</c>）核心服务契约（S1 B1-03）。
/// </summary>
public interface IPickingService
{
    Task<PagedResult<PickListSummaryDto>> GetPageAsync(PickListPageQuery query, CancellationToken ct = default);
    Task<PickListDetailDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<PickableSourceDocDto>> GetPickableSourcesAsync(string? sourcePage = null, long? warehouseId = null, string? keyword = null, CancellationToken ct = default);
    Task<PickListDetailDto> GenerateAsync(GeneratePickListRequest request, CancellationToken ct = default);

    Task<PickListDetailDto> CreateForWaveAsync(
        long waveId,
        long warehouseId,
        IReadOnlyList<(string SourcePage, long SourceId)> sources,
        long? assigneeUserId,
        bool autoRelease,
        string? remark,
        CancellationToken ct = default);

    Task<PickListDetailDto> ReleaseAsync(long id, ReleasePickListRequest? request = null, CancellationToken ct = default);
    Task<PickListDetailDto> CancelAsync(long id, CancelPickListRequest? request = null, CancellationToken ct = default);
    Task<PickListDetailDto> PickLineAsync(long id, PickLineRequest request, CancellationToken ct = default);
    Task<PickListDetailDto> ReportShortageAsync(long id, ReportShortageRequest request, CancellationToken ct = default);
    Task<PickListDetailDto> PackAsync(long id, PackPickListRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<PickShortageDto>> GetShortagesAsync(long? pickListId = null, CancellationToken ct = default);
}
