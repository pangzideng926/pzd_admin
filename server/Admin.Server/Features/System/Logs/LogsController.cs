using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Logs;

[ApiController]
[Route("api/v1/logs")]
public sealed class LogsController(ILogsService logsService) : ControllerBase
{
    [HttpGet("login")]
    [Permission("system:log:select")]
    public async Task<ApiResult<PagedResult<LoginLogDto>>> GetLoginPage(
        [FromQuery] LoginLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await logsService.GetLoginPageAsync(query, ct));

    [HttpGet("login/{id:long}")]
    [Permission("system:log:select")]
    public async Task<ApiResult<LoginLogDto>> GetLoginById(long id, CancellationToken ct)
        => ApiResult.Ok(await logsService.GetLoginByIdAsync(id, ct));

    [HttpGet("op")]
    [HttpGet("ops")]
    [Permission("system:log:select")]
    public async Task<ApiResult<PagedResult<OpLogDto>>> GetOpPage(
        [FromQuery] OpLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await logsService.GetOpPageAsync(query, ct));

    [HttpGet("op/{id:long}")]
    [Permission("system:log:select")]
    public async Task<ApiResult<OpLogDto>> GetOpById(long id, CancellationToken ct)
        => ApiResult.Ok(await logsService.GetOpByIdAsync(id, ct));

    [HttpGet("ex")]
    [Permission("system:log:select")]
    public async Task<ApiResult<PagedResult<ExLogDto>>> GetExPage(
        [FromQuery] ExLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await logsService.GetExPageAsync(query, ct));

    [HttpGet("ex/{id:long}")]
    [Permission("system:log:select")]
    public async Task<ApiResult<ExLogDto>> GetExById(long id, CancellationToken ct)
        => ApiResult.Ok(await logsService.GetExByIdAsync(id, ct));

    [HttpGet("diff")]
    [HttpGet("diffs")]
    [Permission("system:log:select")]
    public async Task<ApiResult<PagedResult<DiffLogDto>>> GetDiffPage(
        [FromQuery] DiffLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await logsService.GetDiffPageAsync(query, ct));

    [HttpGet("diff/{id:long}")]
    [Permission("system:log:select")]
    public async Task<ApiResult<DiffLogDto>> GetDiffById(long id, CancellationToken ct)
        => ApiResult.Ok(await logsService.GetDiffByIdAsync(id, ct));

    [HttpGet("{type}/export")]
    [Permission("system:log:export")]
    public async Task<IActionResult> Export(
        string type,
        [FromQuery] LogExportQuery query,
        CancellationToken ct)
    {
        var (content, fileName) = await logsService.ExportCsvAsync(type, query, ct);
        return File(content, "text/csv; charset=utf-8", fileName);
    }

    [HttpPost("clean")]
    [SuperAdminOnly]
    [Permission("system:log:other")]
    [OpLog("清理日志", "系统日志")]
    public async Task<ApiResult<CleanLogsResponse>> Clean(
        [FromBody] CleanLogsRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await logsService.CleanAsync(request, ct));
}
