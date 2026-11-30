using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Print;

[ApiController]
[Route("api/v1/print/requests")]
public sealed class PrintRequestsController(IPrintRequestService printRequestService) : ControllerBase
{
    [HttpPost]
    [Authorize]
    [OpLog("提交打印请求", "打印管理")]
    public async Task<ApiResult<PrintRequestDto>> Submit(
        [FromBody] PrintRequestSubmitRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await printRequestService.SubmitAsync(request, ct));

    [HttpPut("{id:long}/status")]
    [Authorize]
    public async Task<ApiResult<PrintRequestDto>> UpdateStatus(
        long id,
        [FromBody] PrintRequestStatusUpdateRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await printRequestService.UpdateStatusAsync(id, request, ct));

    [HttpGet]
    [Permission("print:request:select")]
    public async Task<ApiResult<PagedResult<PrintRequestDto>>> GetPage(
        [FromQuery] PrintRequestPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await printRequestService.GetPageAsync(query, ct));

    [HttpGet("summary")]
    [Authorize]
    public async Task<ApiResult<List<PrintSummaryItemDto>>> GetSummary(
        [FromQuery] string? bizType,
        [FromQuery] string[]? bizIds,
        CancellationToken ct)
        => ApiResult.Ok(await printRequestService.GetSummaryAsync(bizType, bizIds ?? [], ct));
}
