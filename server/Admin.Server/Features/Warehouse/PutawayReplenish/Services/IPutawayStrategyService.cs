using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Services;

/// <summary>
/// 上架策略规则、库位推荐与上架确认留痕服务契约（S2 B2-01）。
/// </summary>
public interface IPutawayStrategyService
{
    Task<PagedResult<PutawayRuleDto>> GetRulesAsync(
        PutawayRulePageQuery query,
        CancellationToken ct = default);

    Task<PutawayRuleDto> GetRuleByIdAsync(long id, CancellationToken ct = default);

    Task<PutawayRuleDto> SaveRuleAsync(
        SavePutawayRuleRequest request,
        CancellationToken ct = default);

    Task DeleteRuleAsync(long id, CancellationToken ct = default);

    Task<PutawayRecommendResultDto> RecommendLocationAsync(
        PutawayRecommendRequest request,
        CancellationToken ct = default);

    Task<ConfirmPutawayResultDto> ConfirmPutawayAsync(
        ConfirmPutawayRequest request,
        CancellationToken ct = default);

    Task<PagedResult<PutawayLogDto>> GetLogsAsync(
        PutawayLogQuery query,
        CancellationToken ct = default);
}
