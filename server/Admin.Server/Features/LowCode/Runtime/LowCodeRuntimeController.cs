using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Transitions;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码通用页面运行时控制器（路由前缀 <c>/api/v1/lc</c>）。
/// 权限码校验在运行时按页面编码 <c>lc:{code}:*</c> 动态执行，所有写命令统一经 13 步命令管线与幂等控制。
/// </summary>
[ApiController]
[Route("api/v1/lc")]
public sealed class LowCodeRuntimeController(
    ILowCodeRuntimeService runtimeService,
    ILowCodeOptionsService optionsService) : ControllerBase
{
    /// <summary>获取已发布页面的运行时元数据、字段权限与操作权限。</summary>
    [HttpGet("{code}/meta")]
    public async Task<ApiResult<RuntimePageMetaDto>> GetMeta(string code, CancellationToken ct)
        => ApiResult.Ok(await runtimeService.GetMetaAsync(code, ct));

    /// <summary>分页查询已发布页面的单据列表（校验可过滤/可排序字段白名单，强制租户与数据权限，返回汇总数据）。</summary>
    [HttpPost("{code}/page")]
    public async Task<ApiResult<RuntimePageResult>> GetPage(
        string code,
        [FromBody] RuntimePageQueryRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.GetPageAsync(code, request, ct));

    /// <summary>根据主键 ID 获取单头与全部单身明细数据。</summary>
    [HttpGet("{code}/{id:long}")]
    public async Task<ApiResult<Dictionary<string, object?>>> GetById(
        string code,
        long id,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.GetByIdAsync(code, id, ct));

    /// <summary>新增主从单据（支持 <c>Idempotency-Key</c> 请求头、提示确认与上游关联写入）。</summary>
    [HttpPost("{code}")]
    [OpLog("新增单据", "低代码运行时")]
    public async Task<ApiResult<Dictionary<string, object?>>> Create(
        string code,
        [FromBody] JsonElement body,
        CancellationToken ct)
    {
        var options = new RuntimeCreateOptions
        {
            IdempotencyKey = ReadIdempotencyKeyHeader()
        };
        string? overrideReason = null;
        int depth = 1;
        if (body.ValueKind == JsonValueKind.Object)
        {
            if (body.TryGetProperty("bizDedupKey", out var dk) && dk.ValueKind == JsonValueKind.String)
                options.BizDedupKey = dk.GetString();
            if (body.TryGetProperty("acknowledgedWarnings", out var aw) && aw.ValueKind == JsonValueKind.Array)
                options.AcknowledgedWarnings = JsonSerializer.Deserialize<List<string>>(aw.GetRawText(), AdminJsonOptions.Default);
            if (body.TryGetProperty("sourceLink", out var sl) && sl.ValueKind == JsonValueKind.Object)
                options.SourceLink = JsonSerializer.Deserialize<Extensibility.SourceLinkInput>(sl.GetRawText(), AdminJsonOptions.Default);
            if (body.TryGetProperty("overrideReason", out var orEl) && orEl.ValueKind == JsonValueKind.String)
                overrideReason = orEl.GetString();
            if (body.TryGetProperty("depth", out var dpEl) && dpEl.ValueKind == JsonValueKind.Number && dpEl.TryGetInt32(out var dVal))
                depth = dVal;
        }

        using var _scope = !string.IsNullOrWhiteSpace(overrideReason) || depth != 1
            ? TransitionRuntimeExecutionScope.Push(new TransitionRuntimeExecutionState
            {
                OverrideReason = overrideReason,
                Depth = depth > 0 ? depth : 1
            })
            : null;

        var result = await runtimeService.CreateWithPipelineAsync(code, body, options, ct);
        ApplyReplayHeader(result.Duplicated);
        return ApiResult.Ok((result.Data as Dictionary<string, object?>)!);
    }

    /// <summary>编辑主从单据（乐观并发校验 version/rowVersion，支持 <c>Idempotency-Key</c>）。</summary>
    [HttpPut("{code}/{id:long}")]
    [OpLog("编辑单据", "低代码运行时")]
    public async Task<ApiResult<Dictionary<string, object?>>> Update(
        string code,
        long id,
        [FromBody] JsonElement body,
        CancellationToken ct)
    {
        var idempotencyKey = ReadIdempotencyKeyHeader();
        string? bizDedupKey = null;
        List<string>? acknowledgedWarnings = null;
        string? overrideReason = null;
        if (body.ValueKind == JsonValueKind.Object)
        {
            if (body.TryGetProperty("bizDedupKey", out var dk) && dk.ValueKind == JsonValueKind.String)
                bizDedupKey = dk.GetString();
            if (body.TryGetProperty("acknowledgedWarnings", out var aw) && aw.ValueKind == JsonValueKind.Array)
                acknowledgedWarnings = JsonSerializer.Deserialize<List<string>>(aw.GetRawText(), AdminJsonOptions.Default);
            if (body.TryGetProperty("overrideReason", out var orEl) && orEl.ValueKind == JsonValueKind.String)
                overrideReason = orEl.GetString();
        }

        using var _scope = !string.IsNullOrWhiteSpace(overrideReason)
            ? TransitionRuntimeExecutionScope.Push(new TransitionRuntimeExecutionState
            {
                OverrideReason = overrideReason
            })
            : null;

        var result = await runtimeService.UpdateWithPipelineAsync(
            code, id, body, idempotencyKey, bizDedupKey, acknowledgedWarnings, ct);
        ApplyReplayHeader(result.Duplicated);
        return ApiResult.Ok((result.Data as Dictionary<string, object?>)!);
    }

    /// <summary>批量软删除单据及其明细行（支持 <c>Idempotency-Key</c>）。</summary>
    [HttpDelete("{code}")]
    [OpLog("删除单据", "低代码运行时")]
    public async Task<ApiResult> Delete(
        string code,
        [FromBody] RuntimeBatchDeleteRequest request,
        CancellationToken ct)
    {
        var result = await runtimeService.DeleteWithPipelineAsync(code, request, ReadIdempotencyKeyHeader(), ct: ct);
        ApplyReplayHeader(result.Duplicated);
        return ApiResult.Ok();
    }

    /// <summary>批量变更单据审核状态（兼容入口：确认 / 取消确认 / 审核 / 反审核 / 关闭 / 重开）。</summary>
    [HttpPost("{code}/status")]
    [OpLog("单据状态流转", "低代码运行时")]
    public async Task<ApiResult> ChangeStatus(
        string code,
        [FromBody] RuntimeStatusChangeRequest request,
        CancellationToken ct)
    {
        request.IdempotencyKey ??= ReadIdempotencyKeyHeader();
        var result = await runtimeService.ChangeStatusWithPipelineAsync(code, request, ct);
        ApplyReplayHeader(result.Duplicated);
        return ApiResult.Ok();
    }

    /// <summary>单张单据执行已配置操作（流转 / 挂起 / 解除挂起 / 撤销明细 / 插件操作）。</summary>
    [HttpPost("{code}/{id:long}/actions/{actionCode}")]
    [OpLog("单据执行操作", "低代码运行时")]
    public async Task<ApiResult<object?>> ExecuteSingleAction(
        string code,
        long id,
        string actionCode,
        [FromBody] RuntimeActionExecuteRequest? request,
        CancellationToken ct)
    {
        var req = request ?? new RuntimeActionExecuteRequest();
        req.IdempotencyKey ??= ReadIdempotencyKeyHeader();
        var result = await runtimeService.ExecuteSingleActionAsync(code, id, actionCode, req, ct);
        ApplyReplayHeader(result.Duplicated);
        return ApiResult.Ok(result.Data);
    }

    /// <summary>批量执行已配置操作（逐单独立事务执行并返回 <c>succeeded</c> / <c>failed</c>）。</summary>
    [HttpPost("{code}/actions/{actionCode}")]
    [OpLog("执行自定义操作", "低代码运行时")]
    public async Task<ApiResult<object?>> ExecuteCustomAction(
        string code,
        string actionCode,
        [FromBody] RuntimeCustomActionRequest request,
        CancellationToken ct)
    {
        request.IdempotencyKey ??= ReadIdempotencyKeyHeader();
        return ApiResult.Ok(await runtimeService.ExecuteCustomActionAsync(code, actionCode, request, ct));
    }

    /// <summary>统一数据源选项查询（支持 dict / options / page / entity / sql）。</summary>
    [HttpPost("options")]
    public async Task<ApiResult<RuntimeOptionsResponse>> QueryOptions(
        [FromBody] RuntimeOptionsQueryRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await optionsService.QueryOptionsAsync(request, ct));

    /// <summary>按页面配置白名单与当前表单上下文解析 <c>param.{key}</c> 多维度参数值。</summary>
    [HttpPost("{code}/resolve-params")]
    public async Task<ApiResult<IReadOnlyDictionary<string, object?>>> ResolveParams(
        string code,
        [FromBody] RuntimeResolveParamsRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.ResolveParamsAsync(code, request ?? new RuntimeResolveParamsRequest(), ct));

    private string? ReadIdempotencyKeyHeader()
        => Request?.Headers["Idempotency-Key"].FirstOrDefault();

    private void ApplyReplayHeader(bool duplicated)
    {
        if (duplicated && Response is not null)
        {
            Response.Headers["X-Idempotent-Replayed"] = "true";
        }
    }
}
