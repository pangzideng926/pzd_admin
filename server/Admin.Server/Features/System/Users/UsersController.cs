using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Users;

[ApiController]
[Route("api/v1/users")]
public sealed class UsersController(IUserService userService) : ControllerBase
{
    [HttpGet]
    [Permission("system:user:select")]
    public async Task<ApiResult<PagedResult<UserDto>>> GetPage([FromQuery] UserPageQuery query, CancellationToken ct)
        => ApiResult.Ok(await userService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission("system:user:select")]
    public async Task<ApiResult<UserDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await userService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:user:create")]
    [OpLog("新增用户", "用户管理")]
    public async Task<ApiResult<UserDto>> Create([FromBody] UserSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await userService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:user:update")]
    [OpLog("修改用户", "用户管理")]
    public async Task<ApiResult<UserDto>> Update(long id, [FromBody] UserSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await userService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:user:delete")]
    [OpLog("删除用户", "用户管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await userService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{id:long}/reset-password")]
    [Permission("system:user:other")]
    [OpLog("重置用户密码", "用户管理")]
    public async Task<ApiResult> ResetPassword(long id, [FromBody] ResetPasswordRequest request, CancellationToken ct)
    {
        await userService.ResetPasswordAsync(id, request, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{id:long}/force-logout")]
    [Permission("system:user:update")]
    [OpLog("强制下线用户", "用户管理")]
    public async Task<ApiResult> ForceLogout(long id, [FromBody] ForceLogoutRequest? request, CancellationToken ct)
    {
        await userService.ForceLogoutAsync(id, request, ct);
        return ApiResult.Ok();
    }
}
