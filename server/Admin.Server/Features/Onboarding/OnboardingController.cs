using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Onboarding;

/// <summary>
/// 新客户初始化向导进度与状态接口。
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1/onboarding")]
public sealed class OnboardingController(IOnboardingService onboardingService) : ControllerBase
{
    [HttpGet("status")]
    public async Task<ApiResult<OnboardingStatusDto>> GetStatus(CancellationToken ct)
        => ApiResult.Ok(await onboardingService.GetStatusAsync(ct));

    [HttpPost("complete")]
    public async Task<ApiResult<OnboardingStatusDto>> Complete(CancellationToken ct)
        => ApiResult.Ok(await onboardingService.CompleteAsync(ct));

    [HttpPost("dismiss")]
    public async Task<ApiResult<OnboardingStatusDto>> Dismiss(CancellationToken ct)
        => ApiResult.Ok(await onboardingService.DismissAsync(ct));

    [HttpPost("reopen")]
    public async Task<ApiResult<OnboardingStatusDto>> Reopen(CancellationToken ct)
        => ApiResult.Ok(await onboardingService.ReopenAsync(ct));
}
