using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Roles;

[ApiController]
[Route("api/v1/roles/{roleId:long}/field-perms")]
public sealed class FieldPermController(IFieldPermService fieldPermService) : ControllerBase
{
    [HttpGet("{formId:long}")]
    [Permission("system:role:view")]
    public async Task<ApiResult<FieldPermFormDto>> GetFieldPerms(
        long roleId,
        long formId,
        CancellationToken ct)
        => ApiResult.Ok(await fieldPermService.GetFieldPermsAsync(roleId, formId, ct));

    [HttpPut("{formId:long}")]
    [Permission("system:role:edit")]
    [OpLog("配置字段权限", "角色管理")]
    public async Task<ApiResult> SaveFieldPerms(
        long roleId,
        long formId,
        [FromBody] SaveFieldPermsRequest request,
        CancellationToken ct)
    {
        await fieldPermService.SaveFieldPermsAsync(roleId, formId, request, ct);
        return ApiResult.Ok();
    }
}
