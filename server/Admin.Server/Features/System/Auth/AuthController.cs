using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Auth;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(IAuthService authService) : ControllerBase
{
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ApiResult<TokenPairDto>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await authService.LoginAsync(request, cancellationToken));

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ApiResult<TokenPairDto>> Refresh(
        [FromBody] RefreshTokenRequest request,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await authService.RefreshAsync(request, cancellationToken));

    [HttpPost("logout")]
    [OpLog("退出登录", "认证")]
    public async Task<ApiResult> Logout(
        [FromBody] LogoutRequest? request,
        CancellationToken cancellationToken)
    {
        await authService.LogoutAsync(request, cancellationToken);
        return ApiResult.Ok();
    }

    [HttpGet("me")]
    public async Task<ApiResult<MeResponseDto>> Me(CancellationToken cancellationToken)
        => ApiResult.Ok(await authService.GetMeAsync(cancellationToken));

    [HttpPost("change-password")]
    [OpLog("修改密码", "认证")]
    public async Task<ApiResult> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        await authService.ChangePasswordAsync(request, cancellationToken);
        return ApiResult.Ok();
    }
}
