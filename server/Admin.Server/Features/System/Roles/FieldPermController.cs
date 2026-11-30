using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Roles;

/// <summary>
/// 角色字段权限配置控制器。
/// </summary>
[ApiController]
[Route("api/v1/roles/{roleId:long}/field-perms")]
public sealed class FieldPermController(IFieldPermService fieldPermService) : ControllerBase
{
    [HttpGet("{pageId:long}")]
    [Permission("system:role:select")]
    public async Task<ApiResult<FieldPermPageDto>> GetFieldPerms(
        long roleId,
        long pageId,
        CancellationToken ct)
        => ApiResult.Ok(await fieldPermService.GetFieldPermsAsync(roleId, pageId, ct));

    [HttpPut("{pageId:long}")]
    [Permission("system:role:update")]
    [OpLog("配置字段权限", "角色管理")]
    public async Task<ApiResult> SaveFieldPerms(
        long roleId,
        long pageId,
        [FromBody] SaveFieldPermsRequest request,
        CancellationToken ct)
    {
        await fieldPermService.SaveFieldPermsAsync(roleId, pageId, request, ct);
        return ApiResult.Ok();
    }
}
