using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Controllers;

/// <summary>
/// 上架策略与推荐留痕 API 控制器（<c>/api/v1/wms/putaway</c>，S2 B2-01）。
/// </summary>
[ApiController]
[Route("api/v1/wms/putaway")]
public sealed class PutawayController(IPutawayStrategyService putawayService) : ControllerBase
{
    [HttpGet("rules")]
    [Permission(PutawayReplenishPermissions.PutawaySelect)]
    public async Task<ApiResult<PagedResult<PutawayRuleDto>>> GetRules(
        [FromQuery] PutawayRulePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await putawayService.GetRulesAsync(query, ct));

    [HttpGet("rules/{id:long}")]
    [Permission(PutawayReplenishPermissions.PutawaySelect)]
    public async Task<ApiResult<PutawayRuleDto>> GetRuleById(long id, CancellationToken ct)
        => ApiResult.Ok(await putawayService.GetRuleByIdAsync(id, ct));

    [HttpPost("rules")]
    [Permission(PutawayReplenishPermissions.PutawayCreate)]
    [OpLog("新增上架策略规则", "上架管理")]
    public async Task<ApiResult<PutawayRuleDto>> CreateRule(
        [FromBody] SavePutawayRuleRequest request,
        CancellationToken ct)
    {
        request.Id = null;
        return ApiResult.Ok(await putawayService.SaveRuleAsync(request, ct));
    }

    [HttpPut("rules/{id:long}")]
    [Permission(PutawayReplenishPermissions.PutawayUpdate)]
    [OpLog("更新上架策略规则", "上架管理")]
    public async Task<ApiResult<PutawayRuleDto>> UpdateRule(
        long id,
        [FromBody] SavePutawayRuleRequest request,
        CancellationToken ct)
    {
        request.Id = id;
        return ApiResult.Ok(await putawayService.SaveRuleAsync(request, ct));
    }

    [HttpDelete("rules/{id:long}")]
    [Permission(PutawayReplenishPermissions.PutawayDelete)]
    [OpLog("删除上架策略规则", "上架管理")]
    public async Task<ApiResult<object?>> DeleteRule(long id, CancellationToken ct)
    {
        await putawayService.DeleteRuleAsync(id, ct);
        return ApiResult.Ok<object?>(null);
    }

    [HttpPost("recommend")]
    [Permission(PutawayReplenishPermissions.PutawaySelect)]
    public async Task<ApiResult<PutawayRecommendResultDto>> Recommend(
        [FromBody] PutawayRecommendRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await putawayService.RecommendLocationAsync(request, ct));

    [HttpPost("confirm")]
    [Permission(PutawayReplenishPermissions.PutawayUpdate)]
    [OpLog("确认上架并留痕", "上架管理")]
    public async Task<ApiResult<ConfirmPutawayResultDto>> Confirm(
        [FromBody] ConfirmPutawayRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await putawayService.ConfirmPutawayAsync(request, ct));

    [HttpGet("logs")]
    [Permission(PutawayReplenishPermissions.PutawaySelect)]
    public async Task<ApiResult<PagedResult<PutawayLogDto>>> GetLogs(
        [FromQuery] PutawayLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await putawayService.GetLogsAsync(query, ct));
}
