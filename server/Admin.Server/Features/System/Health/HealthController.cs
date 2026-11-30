using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Health;

[ApiController]
[Route("api/v1/health")]
public sealed class HealthController : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public ApiResult<object> Get()
        => ApiResult.Ok<object>(new { status = "healthy", timestamp = DateTime.UtcNow });
}
