using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点 API 控制器（B2-03：ABC 分类、盘点规则、自动生单与差异阈值复盘）。
/// </summary>
[ApiController]
[Route("api/v1/wms/cycle-count")]
public sealed class CycleCountController(ICycleCountService cycleCountService) : ControllerBase
{
    [HttpGet("abc")]
    [Permission(CycleCountPermissions.Select)]
    public async Task<ApiResult<PagedResult<MaterialAbcDto>>> GetAbcList(
        [FromQuery] CycleCountAbcQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.GetAbcListAsync(query, ct));

    [HttpPut("abc")]
    [Permission(CycleCountPermissions.Update)]
    [OpLog("维护物料ABC分类", "循环盘点")]
    public async Task<ApiResult<MaterialAbcDto>> UpsertAbc(
        [FromBody] UpsertMaterialAbcRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.UpsertAbcAsync(request, ct));

    [HttpPost("abc/recalculate")]
    [Permission(CycleCountPermissions.Update)]
    [OpLog("自动计算物料ABC分类", "循环盘点")]
    public async Task<ApiResult<RecalculateAbcResultDto>> RecalculateAbc(
        [FromBody] RecalculateAbcRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.RecalculateAbcAsync(request ?? new RecalculateAbcRequest(), ct));

    [HttpGet("rules")]
    [Permission(CycleCountPermissions.Select)]
    public async Task<ApiResult<IReadOnlyList<CycleCountRuleDto>>> GetRules(
        [FromQuery] long? warehouseId,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.GetRulesAsync(warehouseId, ct));

    [HttpPost("rules")]
    [Permission(CycleCountPermissions.Update)]
    [OpLog("新增循环盘点规则", "循环盘点")]
    public async Task<ApiResult<CycleCountRuleDto>> CreateRule(
        [FromBody] SaveCycleCountRuleRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.SaveRuleAsync(request, ct));

    [HttpPut("rules/{id:long}")]
    [Permission(CycleCountPermissions.Update)]
    [OpLog("更新循环盘点规则", "循环盘点")]
    public async Task<ApiResult<CycleCountRuleDto>> UpdateRule(
        long id,
        [FromBody] SaveCycleCountRuleRequest request,
        CancellationToken ct)
    {
        request.Id = id;
        return ApiResult.Ok(await cycleCountService.SaveRuleAsync(request, ct));
    }

    [HttpDelete("rules/{id:long}")]
    [Permission(CycleCountPermissions.Update)]
    [OpLog("删除循环盘点规则", "循环盘点")]
    public async Task<ApiResult<object?>> DeleteRule(long id, CancellationToken ct)
    {
        await cycleCountService.DeleteRuleAsync(id, ct);
        return ApiResult.Ok<object?>(null);
    }

    [HttpPost("generate-due")]
    [Permission(CycleCountPermissions.Generate)]
    [OpLog("自动生成到期循环盘点计划", "循环盘点")]
    public async Task<ApiResult<GenerateDueCycleCountResultDto>> GenerateDuePlans(
        [FromBody] GenerateDueCycleCountRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.GenerateDuePlansAsync(request ?? new GenerateDueCycleCountRequest(), ct));

    [HttpGet("run-logs")]
    [Permission(CycleCountPermissions.Select)]
    public async Task<ApiResult<PagedResult<CycleCountRunLogDto>>> GetRunLogs(
        [FromQuery] CycleCountRunLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.GetRunLogsAsync(query, ct));

    [HttpPost("evaluate-variance/{planId:long}")]
    [Permission(CycleCountPermissions.Generate)]
    [OpLog("循环盘点差异阈值复盘评估", "循环盘点")]
    public async Task<ApiResult<CycleCountVarianceEvalResultDto>> EvaluateVariance(
        long planId,
        [FromBody] EvaluateVarianceRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await cycleCountService.EvaluateVarianceAsync(planId, request, ct));
}
