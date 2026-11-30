using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码通用页面运行时控制器（路由前缀 <c>/api/v1/lc</c>）。
/// 权限码校验在运行时按页面编码 <c>lc:{code}:*</c> 动态执行。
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

    /// <summary>新增主从单据（单事务提交、生成流水号、校验约束与写变更日志）。</summary>
    [HttpPost("{code}")]
    [OpLog("新增单据", "低代码运行时")]
    public async Task<ApiResult<Dictionary<string, object?>>> Create(
        string code,
        [FromBody] JsonElement body,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.CreateAsync(code, body, ct));

    /// <summary>编辑主从单据（乐观并发校验 rowVersion，单事务协调明细增改删）。</summary>
    [HttpPut("{code}/{id:long}")]
    [OpLog("编辑单据", "低代码运行时")]
    public async Task<ApiResult<Dictionary<string, object?>>> Update(
        string code,
        long id,
        [FromBody] JsonElement body,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.UpdateAsync(code, id, body, ct));

    /// <summary>批量软删除单据及其明细行。</summary>
    [HttpDelete("{code}")]
    [OpLog("删除单据", "低代码运行时")]
    public async Task<ApiResult> Delete(
        string code,
        [FromBody] RuntimeBatchDeleteRequest request,
        CancellationToken ct)
    {
        await runtimeService.DeleteAsync(code, request, ct);
        return ApiResult.Ok();
    }

    /// <summary>批量变更单据审核状态（确认 / 取消确认 / 审核 / 反审核）。</summary>
    [HttpPost("{code}/status")]
    [OpLog("单据状态流转", "低代码运行时")]
    public async Task<ApiResult> ChangeStatus(
        string code,
        [FromBody] RuntimeStatusChangeRequest request,
        CancellationToken ct)
    {
        await runtimeService.ChangeStatusAsync(code, request, ct);
        return ApiResult.Ok();
    }

    /// <summary>执行已配置的自定义业务操作。</summary>
    [HttpPost("{code}/actions/{actionCode}")]
    [OpLog("执行自定义操作", "低代码运行时")]
    public async Task<ApiResult<object?>> ExecuteCustomAction(
        string code,
        string actionCode,
        [FromBody] RuntimeCustomActionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.ExecuteCustomActionAsync(code, actionCode, request, ct));

    /// <summary>统一数据源选项查询（支持 dict / options / page / entity）。</summary>
    [HttpPost("options")]
    public async Task<ApiResult<RuntimeOptionsResponse>> QueryOptions(
        [FromBody] RuntimeOptionsQueryRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await optionsService.QueryOptionsAsync(request, ct));
}
