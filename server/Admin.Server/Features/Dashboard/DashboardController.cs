using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Server.Features.System.Tasks;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Dashboard;

/// <summary>
/// 首页工作台概览接口：按用户角色与权限返回今日待办、库存预警与基础仓储报表。
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/dashboard")]
public sealed class DashboardController(IDashboardService dashboardService) : ControllerBase
{
    [HttpGet("overview")]
    public async Task<ApiResult<DashboardOverviewDto>> GetOverview(
        [FromQuery] int days = 7,
        CancellationToken ct = default)
        => ApiResult.Ok(await dashboardService.GetOverviewAsync(days, ct));
}
