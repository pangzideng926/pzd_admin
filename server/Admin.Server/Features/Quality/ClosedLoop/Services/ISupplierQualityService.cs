using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// 供应商质量绩效与准入预警服务契约（S8 B8-03）。
/// </summary>
public interface ISupplierQualityService
{
    Task<PagedResult<SupplierQualityDto>> GetPageAsync(SupplierQualityQuery query, CancellationToken ct = default);
    Task<SupplierQualityDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<List<SupplierQualityDto>> CalculateAsync(CalculateSupplierQualityRequest request, CancellationToken ct = default);
    Task<SupplierQualityDto> ToggleSuspensionAsync(long id, ToggleSupplierSuspensionRequest request, CancellationToken ct = default);
    Task<SupplierSuspensionStatusDto> TogglePartnerSuspensionAsync(long partnerId, ToggleSupplierSuspensionRequest request, CancellationToken ct = default);
    Task<SupplierSuspensionStatusDto> GetSuspensionStatusAsync(long partnerId, CancellationToken ct = default);

    /// <summary>
    /// 供采购准入与下游模块调用的公共接口：判定指定供应商当前是否处于质量准入暂停状态。
    /// </summary>
    Task<bool> IsSupplierSuspendedAsync(long tenantId, long partnerId, CancellationToken ct = default);
}
