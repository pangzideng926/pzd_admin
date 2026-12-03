using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.Engine.Services;

/// <summary>
/// 统一质量门禁服务接口（IQC/IPQC/FQC/OQC 通用拦截、豁免开关与审计留痕，S6 B6-05）。
/// </summary>
public interface IQualityGate
{
    Task<QualityGateResult> CheckAsync(QualityGateCheckRequest request, CancellationToken ct = default);

    Task<PagedResult<GateOverrideDto>> GetOverridesAsync(GateOverrideQuery query, CancellationToken ct = default);
    Task<GateOverrideDto> CreateOverrideAsync(SaveGateOverrideRequest request, CancellationToken ct = default);
    Task<GateOverrideDto> UpdateOverrideAsync(long id, SaveGateOverrideRequest request, CancellationToken ct = default);
    Task DeleteOverrideAsync(long id, CancellationToken ct = default);

    Task<PagedResult<GateLogDto>> GetLogsAsync(GateLogQuery query, CancellationToken ct = default);
}
