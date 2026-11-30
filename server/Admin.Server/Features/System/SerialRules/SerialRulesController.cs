using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Admin.Server.Features.System.SerialRules;

[ApiController]
[Route("api/v1/serial-rules")]
public sealed class SerialRulesController(ISerialRuleService serialRuleService) : ControllerBase
{
    [HttpGet]
    [Permission("system:serial:select")]
    public async Task<ApiResult<PagedResult<SerialRuleDto>>> GetPage(
        [FromQuery] SerialRulePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await serialRuleService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission("system:serial:select")]
    public async Task<ApiResult<SerialRuleDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await serialRuleService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:serial:create")]
    [OpLog("新增编号规则", "编号规则")]
    public async Task<ApiResult<SerialRuleDto>> Create(
        [FromBody] SerialRuleSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await serialRuleService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:serial:update")]
    [OpLog("编辑编号规则", "编号规则")]
    public async Task<ApiResult<SerialRuleDto>> Update(
        long id,
        [FromBody] SerialRuleSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await serialRuleService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:serial:delete")]
    [OpLog("删除编号规则", "编号规则")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await serialRuleService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{code}/preview")]
    [Permission("system:serial:select")]
    public async Task<ApiResult<SerialRulePreviewDto>> Preview(
        string code,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] SerialRulePreviewRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await serialRuleService.PreviewAsync(code, request, ct));
}
