using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码运行时字段级变更异动日志查询控制器（路由前缀 <c>/api/v1/lc</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc")]
public sealed class LowCodeChangeLogController(ILowCodeChangeLogService changeLogService) : ControllerBase
{
    /// <summary>按主单 ID 分页查询字段级变更异动记录（按批次倒序，自动裁剪 Hidden 字段）。</summary>
    [HttpGet("{code}/{id:long}/change-logs")]
    public async Task<ApiResult<ChangeLogPageResult>> GetRecordChangeLogs(
        string code,
        long id,
        [FromQuery] ChangeLogQueryRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await changeLogService.GetRecordChangeLogsAsync(code, id, request ?? new ChangeLogQueryRequest(), ct));

    /// <summary>按页面维度分页查询字段级变更异动记录（受 DataScope 与 Hidden 字段权限约束）。</summary>
    [HttpGet("{code}/change-logs")]
    public async Task<ApiResult<ChangeLogPageResult>> GetPageChangeLogs(
        string code,
        [FromQuery] ChangeLogQueryRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await changeLogService.GetPageChangeLogsAsync(code, request ?? new ChangeLogQueryRequest(), ct));
}
