using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Publish;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Designs;

[ApiController]
[Route("api/v1/lowcode/forms")]
public sealed class LowCodeFormsController(
    ILowCodeDesignService designService,
    ILowCodePublishService publishService) : ControllerBase
{
    [HttpGet]
    [Permission("lowcode:form:view")]
    public async Task<ApiResult<PagedResult<LowCodeFormDto>>> GetPage(
        [FromQuery] LowCodeFormPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await designService.GetPageAsync(query, ct));

    [HttpGet("all")]
    [Permission("lowcode:form:view")]
    public async Task<ApiResult<List<LowCodeFormDto>>> GetAll([FromQuery] int? status, CancellationToken ct)
        => ApiResult.Ok(await designService.GetAllAsync(status, ct));

    [HttpGet("{id:long}")]
    [Permission("lowcode:form:view")]
    public async Task<ApiResult<LowCodeFormDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await designService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("lowcode:form:add")]
    [OpLog("新增低代码表单", "低代码")]
    public async Task<ApiResult<LowCodeFormDto>> Create([FromBody] LowCodeFormCreateRequest request, CancellationToken ct)
        => ApiResult.Ok(await designService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("lowcode:form:edit")]
    [OpLog("编辑低代码表单", "低代码")]
    public async Task<ApiResult<LowCodeFormDto>> Update(long id, [FromBody] LowCodeFormUpdateRequest request, CancellationToken ct)
        => ApiResult.Ok(await designService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("lowcode:form:delete")]
    [OpLog("删除低代码表单", "低代码")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await designService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{id:long}/publish-preview")]
    [Permission("lowcode:form:publish")]
    public async Task<ApiResult<PublishPreviewDto>> PublishPreview(long id, CancellationToken ct)
        => ApiResult.Ok(await publishService.PreviewAsync(id, ct));

    [HttpPost("{id:long}/publish")]
    [Permission("lowcode:form:publish")]
    [OpLog("发布低代码表单", "低代码")]
    public async Task<IActionResult> Publish(
        long id,
        [FromBody] PublishFormRequest? request,
        CancellationToken ct)
    {
        var outcome = await publishService.PublishAsync(id, request ?? new PublishFormRequest(), ct);
        if (outcome.RequiresConfirmation)
        {
            return StatusCode(
                StatusCodes.Status409Conflict,
                ApiResult.Fail(
                    40901,
                    "存在有损变更，需二次确认后发布",
                    new
                    {
                        requiresConfirmation = true,
                        changes = outcome.Changes
                    }));
        }

        return Ok(ApiResult.Ok(outcome.Form!));
    }
}
