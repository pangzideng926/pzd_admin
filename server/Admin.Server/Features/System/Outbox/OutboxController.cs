using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Outbox;

[ApiController]
[Route("api/v1/outbox")]
public sealed class OutboxController(IOutboxService outboxService) : ControllerBase
{
    [HttpGet]
    [Permission("system:outbox:select")]
    public async Task<ApiResult<PagedResult<OutboxDto>>> GetPage(
        [FromQuery] OutboxQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await outboxService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission("system:outbox:select")]
    public async Task<ApiResult<OutboxDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await outboxService.GetByIdAsync(id, ct));

    [HttpPost("{id:long}/retry")]
    [Permission("system:outbox:other")]
    [OpLog("重试后台消息", "后台消息")]
    public async Task<ApiResult<OutboxDto>> Retry(long id, CancellationToken ct)
        => ApiResult.Ok(await outboxService.RetryAsync(id, ct));
}
