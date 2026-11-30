using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 低代码单据流转运行时接口控制器（拉单候选、服务端下推、上查下查追溯）。
/// </summary>
[ApiController]
[Route("api/v1/lc")]
public sealed class LowCodeTransitionRuntimeController(
    ITransitionExecutionService transitionExecutionService) : ControllerBase
{
    /// <summary>拉单时查询满足条件与余量大于 0 的上游单据行候选清单（校验 <c>lc:{code}:create</c>）。</summary>
    [HttpPost("{code}/pull-candidates")]
    public async Task<ApiResult<PullCandidatesResponse>> GetPullCandidates(
        string code,
        [FromBody] PullCandidatesRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await transitionExecutionService.GetPullCandidatesAsync(code, request ?? new PullCandidatesRequest(), ct));

    /// <summary>从来源单据按流转规则下推生成目标单据（校验来源页查看权限与目标页 <c>create</c>）。</summary>
    [HttpPost("{code}/{id:long}/convert")]
    [OpLog("单据下推", "单据流转")]
    public async Task<ApiResult<TransitionConvertResponse>> Convert(
        string code,
        long id,
        [FromBody] TransitionConvertRequest? request,
        CancellationToken ct)
    {
        var req = request ?? new TransitionConvertRequest();
        req.IdempotencyKey ??= Request?.Headers["Idempotency-Key"].FirstOrDefault();
        return ApiResult.Ok(await transitionExecutionService.ConvertAsync(code, id, req, ct));
    }

    /// <summary>单据上查下查追溯（校验 <c>lc:{code}:select</c>，默认深度 3，范围 1..10）。</summary>
    [HttpGet("{code}/{id:long}/trace")]
    public async Task<ApiResult<TraceResponse>> Trace(
        string code,
        long id,
        [FromQuery] string? direction = "both",
        [FromQuery] int depth = 3,
        CancellationToken ct = default)
        => ApiResult.Ok(await transitionExecutionService.TraceAsync(code, id, direction, depth, ct));
}
