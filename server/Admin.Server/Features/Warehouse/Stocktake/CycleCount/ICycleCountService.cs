using Admin.Framework.Web;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点核心服务契约（B2-03：ABC 分类维护与自动计算、周期自动生单、差异阈值复盘）。
/// </summary>
public interface ICycleCountService
{
    Task<PagedResult<MaterialAbcDto>> GetAbcListAsync(CycleCountAbcQuery query, CancellationToken ct = default);
    Task<MaterialAbcDto> UpsertAbcAsync(UpsertMaterialAbcRequest request, CancellationToken ct = default);
    Task<RecalculateAbcResultDto> RecalculateAbcAsync(RecalculateAbcRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<CycleCountRuleDto>> GetRulesAsync(long? warehouseId = null, CancellationToken ct = default);
    Task<CycleCountRuleDto> SaveRuleAsync(SaveCycleCountRuleRequest request, CancellationToken ct = default);
    Task DeleteRuleAsync(long id, CancellationToken ct = default);

    Task<GenerateDueCycleCountResultDto> GenerateDuePlansAsync(GenerateDueCycleCountRequest request, CancellationToken ct = default);
    Task<PagedResult<CycleCountRunLogDto>> GetRunLogsAsync(CycleCountRunLogQuery query, CancellationToken ct = default);

    Task<CycleCountVarianceEvalResultDto> EvaluateVarianceAsync(long planId, EvaluateVarianceRequest? request = null, CancellationToken ct = default);
}
