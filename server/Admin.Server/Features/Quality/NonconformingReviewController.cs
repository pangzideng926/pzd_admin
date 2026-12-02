using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Quality.Entities;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Quality;

/// <summary>
/// 不合格品评审处置接口（退货 / 让步接收 / 报废三选一）。
/// </summary>
[ApiController]
[Route("api/v1/quality/nonconforming")]
public sealed class NonconformingReviewController(INonconformingReviewService reviewService) : ControllerBase
{
    [HttpGet]
    [Permission(QualityPermissions.ReviewSelect)]
    public async Task<ApiResult<NonconformingReviewPageDto>> GetPage(
        [FromQuery] NonconformingReviewPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reviewService.GetPageAsync(query, ct));

    [HttpPost("{id:long}/dispose")]
    [Permission(QualityPermissions.ReviewDispose)]
    [OpLog("不合格品评审处置", "质量管理")]
    public async Task<ApiResult<NonconformingReviewDto>> Dispose(
        long id,
        [FromBody] DisposeNonconformingRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await reviewService.DisposeAsync(id, request, ct));
}
