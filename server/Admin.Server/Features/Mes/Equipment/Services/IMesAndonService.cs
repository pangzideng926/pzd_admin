using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Equipment.Services;

/// <summary>
/// S9 B9-03 安灯呼叫、升级链与统计服务契约。
/// </summary>
public interface IMesAndonService
{
    Task<PagedResult<MesAndonCallDto>> GetCallsAsync(AndonCallQuery query, CancellationToken ct = default);
    Task<MesAndonCallDto> GetCallByIdAsync(long id, CancellationToken ct = default);
    Task<MesAndonCallDto> CreateCallAsync(CreateAndonCallRequest request, CancellationToken ct = default);
    Task<MesAndonCallDto> AcknowledgeCallAsync(long id, AndonActionRequest? request = null, CancellationToken ct = default);
    Task<MesAndonCallDto> ResolveCallAsync(long id, AndonActionRequest? request = null, CancellationToken ct = default);
    Task<MesAndonCallDto> CloseCallAsync(long id, AndonActionRequest? request = null, CancellationToken ct = default);
    Task<ScanAndonEscalationsResultDto> ScanEscalationsAsync(ScanAndonEscalationsRequest? request = null, CancellationToken ct = default);
    Task<AndonStatsDto> GetStatsAsync(AndonStatsQuery query, CancellationToken ct = default);
    Task<PdaAndonOptionsDto> GetPdaOptionsAsync(CancellationToken ct = default);
}
