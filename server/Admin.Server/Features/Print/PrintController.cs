using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Print;

[ApiController]
[Route("api/v1/print/templates")]
public sealed class PrintController(IPrintService printService) : ControllerBase
{
    [HttpGet]
    [Permission("print:template:select")]
    public async Task<ApiResult<PagedResult<PrintTemplateDto>>> GetPage(
        [FromQuery] PrintTemplatePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await printService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission("print:template:select")]
    public async Task<ApiResult<PrintTemplateDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await printService.GetByIdAsync(id, ct));

    [HttpGet("code/{code}")]
    public async Task<ApiResult<PrintTemplateDto>> GetByCode(string code, CancellationToken ct)
        => ApiResult.Ok(await printService.GetByCodeAsync(code, ct));

    [HttpGet("by-form/{formId:long}")]
    public async Task<ApiResult<List<PrintTemplateDto>>> GetByForm(long formId, CancellationToken ct)
        => ApiResult.Ok(await printService.GetByFormAsync(formId, ct));

    [HttpGet("form-fields/{formId:long}")]
    [Permission("print:template:select")]
    public async Task<ApiResult<PrintFormFieldsDto>> GetFormFields(long formId, CancellationToken ct)
        => ApiResult.Ok(await printService.GetFormFieldsAsync(formId, ct));

    [HttpPost]
    [Permission("print:template:create")]
    [OpLog("新增打印模板", "打印管理")]
    public async Task<ApiResult<PrintTemplateDto>> Create(
        [FromBody] PrintTemplateSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await printService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("print:template:update")]
    [OpLog("编辑打印模板", "打印管理")]
    public async Task<ApiResult<PrintTemplateDto>> Update(
        long id,
        [FromBody] PrintTemplateSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await printService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("print:template:delete")]
    [OpLog("删除打印模板", "打印管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await printService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
