using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Services;

/// <summary>
/// 最小最大补货规则、低库存自动生单与补货移库过账服务契约（S2 B2-02）。
/// </summary>
public interface IReplenishmentService
{
    Task<PagedResult<ReplenishRuleDto>> GetRulesAsync(
        ReplenishRulePageQuery query,
        CancellationToken ct = default);

    Task<ReplenishRuleDto> SaveRuleAsync(
        SaveReplenishRuleRequest request,
        CancellationToken ct = default);

    Task DeleteRuleAsync(long id, CancellationToken ct = default);

    Task<ScanReplenishResultDto> ScanAndGenerateTasksAsync(
        ScanReplenishRequest request,
        CancellationToken ct = default);

    Task<PagedResult<ReplenishTaskDto>> GetTasksAsync(
        ReplenishTaskPageQuery query,
        CancellationToken ct = default);

    Task<ReplenishTaskDto> GetTaskByIdAsync(long id, CancellationToken ct = default);

    Task<ReplenishTaskDto> ExecuteTaskAsync(
        long id,
        ExecuteReplenishTaskRequest request,
        CancellationToken ct = default);

    Task<ReplenishTaskDto> CancelTaskAsync(
        long id,
        CancelReplenishTaskRequest? request = null,
        CancellationToken ct = default);
}
