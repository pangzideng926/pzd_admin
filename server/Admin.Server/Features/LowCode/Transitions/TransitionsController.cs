using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 低代码单据流转规则配置与推单日志控制器（路由前缀 <c>/api/v1/lc/transitions</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc/transitions")]
public sealed class TransitionsController(
    ITransitionConfigService transitionConfigService,
    ITransitionPushRetryHandler? pushRetryHandler = null,
    ITransitionScheduleTrigger? scheduleTrigger = null) : ControllerBase
{
    /// <summary>分页查询流转规则列表。</summary>
    [HttpGet]
    [Permission("lowcode:transition:select")]
    public async Task<ApiResult<PagedResult<TransitionRuleDto>>> GetPage(
        [FromQuery] TransitionListQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.GetPageAsync(query, ct));

    /// <summary>获取当前租户已启用的全部流转规则。</summary>
    [HttpGet("all")]
    [Authorize]
    public async Task<ApiResult<List<TransitionRuleDto>>> GetAll(CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.GetAllEnabledAsync(ct));

    /// <summary>获取以指定页面为来源或目标的已启用流转规则。</summary>
    [HttpGet("by-page/{pageCode}")]
    [Authorize]
    public async Task<ApiResult<List<TransitionRuleDto>>> GetByPage(string pageCode, CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.GetByPageAsync(pageCode, ct));

    /// <summary>根据 ID 获取流转规则详情。</summary>
    [HttpGet("{id:long}")]
    [Permission("lowcode:transition:select")]
    public async Task<ApiResult<TransitionRuleDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.GetByIdAsync(id, ct));

    /// <summary>新增单据流转规则（含页面/槽位/环路/唯一写入方校验）。</summary>
    [HttpPost]
    [Permission("lowcode:transition:create")]
    [OpLog("新增单据流转规则", "单据流转")]
    public async Task<ApiResult<TransitionRuleDto>> Create(
        [FromBody] TransitionSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.CreateAsync(request, ct));

    /// <summary>编辑单据流转规则（含页面/槽位/环路/唯一写入方校验）。</summary>
    [HttpPut("{id:long}")]
    [Permission("lowcode:transition:update")]
    [OpLog("编辑单据流转规则", "单据流转")]
    public async Task<ApiResult<TransitionRuleDto>> Update(
        long id,
        [FromBody] TransitionSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.UpdateAsync(id, request, ct));

    /// <summary>软删除单据流转规则。</summary>
    [HttpDelete("{id:long}")]
    [Permission("lowcode:transition:delete")]
    [OpLog("删除单据流转规则", "单据流转")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await transitionConfigService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }

    /// <summary>分页查询自动推单与定时流转执行日志。</summary>
    [HttpGet("push-logs")]
    [Permission("lowcode:transition:select")]
    public async Task<ApiResult<PagedResult<PushLogDto>>> GetPushLogs(
        [FromQuery] PushLogListQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await transitionConfigService.GetPushLogsAsync(query, ct));

    /// <summary>手工重试单条自动推单日志（由 Wave 5A-2 注册具体重试处理器）。</summary>
    [HttpPost("push-logs/{id:long}/retry")]
    [Permission("lowcode:transition:other")]
    [OpLog("重试自动推单", "单据流转")]
    public async Task<ApiResult<object?>> RetryPushLog(long id, CancellationToken ct)
    {
        if (pushRetryHandler is not null)
        {
            return ApiResult.Ok(await pushRetryHandler.RetryAsync(id, ct));
        }

        _ = await transitionConfigService.GetPushLogByIdAsync(id, ct);
        return ApiResult.Ok<object?>(new
        {
            retried = false,
            message = "自动推单重试处理器暂未启用"
        });
    }

    /// <summary>手工触发定时流转规则扫描（由 Wave 5A-2 注册具体扫描触发器）。</summary>
    [HttpPost("scan-schedules")]
    [Permission("lowcode:transition:other")]
    [OpLog("扫描定时流转规则", "单据流转")]
    public async Task<ApiResult<object?>> ScanSchedules(CancellationToken ct)
    {
        if (scheduleTrigger is not null)
        {
            return ApiResult.Ok(await scheduleTrigger.ScanAndTriggerAsync(ct));
        }

        return ApiResult.Ok<object?>(new
        {
            triggered = 0,
            message = "定时流转扫描触发器暂未启用"
        });
    }
}
