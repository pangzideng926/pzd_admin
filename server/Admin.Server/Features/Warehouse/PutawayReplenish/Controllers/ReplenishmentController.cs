using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Controllers;

/// <summary>
/// 补货规则与补货任务单 API 控制器（<c>/api/v1/wms/replenishment</c>，S2 B2-02）。
/// </summary>
[ApiController]
[Route("api/v1/wms/replenishment")]
public sealed class ReplenishmentController(IReplenishmentService replenishmentService) : ControllerBase
{
    [HttpGet("rules")]
    [Permission(PutawayReplenishPermissions.ReplenishSelect)]
    public async Task<ApiResult<PagedResult<ReplenishRuleDto>>> GetRules(
        [FromQuery] ReplenishRulePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await replenishmentService.GetRulesAsync(query, ct));

    [HttpPost("rules")]
    [Permission(PutawayReplenishPermissions.ReplenishCreate)]
    [OpLog("新增补货规则", "补货管理")]
    public async Task<ApiResult<ReplenishRuleDto>> CreateRule(
        [FromBody] SaveReplenishRuleRequest request,
        CancellationToken ct)
    {
        request.Id = null;
        return ApiResult.Ok(await replenishmentService.SaveRuleAsync(request, ct));
    }

    [HttpPut("rules/{id:long}")]
    [Permission(PutawayReplenishPermissions.ReplenishUpdate)]
    [OpLog("更新补货规则", "补货管理")]
    public async Task<ApiResult<ReplenishRuleDto>> UpdateRule(
        long id,
        [FromBody] SaveReplenishRuleRequest request,
        CancellationToken ct)
    {
        request.Id = id;
        return ApiResult.Ok(await replenishmentService.SaveRuleAsync(request, ct));
    }

    [HttpDelete("rules/{id:long}")]
    [Permission(PutawayReplenishPermissions.ReplenishDelete)]
    [OpLog("删除补货规则", "补货管理")]
    public async Task<ApiResult<object?>> DeleteRule(long id, CancellationToken ct)
    {
        await replenishmentService.DeleteRuleAsync(id, ct);
        return ApiResult.Ok<object?>(null);
    }

    [HttpPost("scan")]
    [Permission(PutawayReplenishPermissions.ReplenishCreate)]
    [OpLog("扫描低库存生成补货任务", "补货管理")]
    public async Task<ApiResult<ScanReplenishResultDto>> Scan(
        [FromBody] ScanReplenishRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await replenishmentService.ScanAndGenerateTasksAsync(request ?? new ScanReplenishRequest(), ct));

    [HttpGet("tasks")]
    [Permission(PutawayReplenishPermissions.ReplenishSelect)]
    public async Task<ApiResult<PagedResult<ReplenishTaskDto>>> GetTasks(
        [FromQuery] ReplenishTaskPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await replenishmentService.GetTasksAsync(query, ct));

    [HttpGet("tasks/{id:long}")]
    [Permission(PutawayReplenishPermissions.ReplenishSelect)]
    public async Task<ApiResult<ReplenishTaskDto>> GetTaskById(long id, CancellationToken ct)
        => ApiResult.Ok(await replenishmentService.GetTaskByIdAsync(id, ct));

    [HttpPost("tasks/{id:long}/execute")]
    [Permission(PutawayReplenishPermissions.ReplenishUpdate)]
    [OpLog("执行补货移库过账", "补货管理")]
    public async Task<ApiResult<ReplenishTaskDto>> ExecuteTask(
        long id,
        [FromBody] ExecuteReplenishTaskRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await replenishmentService.ExecuteTaskAsync(id, request ?? new ExecuteReplenishTaskRequest(), ct));

    [HttpPost("tasks/{id:long}/cancel")]
    [Permission(PutawayReplenishPermissions.ReplenishOther)]
    [OpLog("取消补货任务", "补货管理")]
    public async Task<ApiResult<ReplenishTaskDto>> CancelTask(
        long id,
        [FromBody] CancelReplenishTaskRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await replenishmentService.CancelTaskAsync(id, request, ct));
}
