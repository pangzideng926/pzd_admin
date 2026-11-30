using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Roles;

[ApiController]
[Route("api/v1/roles")]
public sealed class RolesController(IRoleService roleService) : ControllerBase
{
    [HttpGet]
    [Permission("system:role:select")]
    public async Task<ApiResult<PagedResult<RoleDto>>> GetPage([FromQuery] RolePageQuery query, CancellationToken ct)
        => ApiResult.Ok(await roleService.GetPageAsync(query, ct));

    [HttpGet("all")]
    [Permission("system:role:select")]
    public async Task<ApiResult<List<RoleDto>>> GetAll([FromQuery] int? status, CancellationToken ct)
        => ApiResult.Ok(await roleService.GetAllAsync(status, ct));

    [HttpGet("{id:long}")]
    [Permission("system:role:select")]
    public async Task<ApiResult<RoleDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await roleService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:role:create")]
    [OpLog("新增角色", "角色管理")]
    public async Task<ApiResult<RoleDto>> Create([FromBody] RoleSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await roleService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:role:update")]
    [OpLog("修改角色", "角色管理")]
    public async Task<ApiResult<RoleDto>> Update(long id, [FromBody] RoleSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await roleService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:role:delete")]
    [OpLog("删除角色", "角色管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await roleService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
