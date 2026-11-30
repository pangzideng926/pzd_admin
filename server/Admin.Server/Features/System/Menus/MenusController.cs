using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Menus;

[ApiController]
[Route("api/v1/menus")]
public sealed class MenusController(IMenuService menuService) : ControllerBase
{
    [HttpGet("tree")]
    [Permission("system:menu:select")]
    public async Task<ApiResult<IReadOnlyList<MenuTreeNodeDto>>> GetTree(
        [FromQuery] string? client,
        [FromQuery] bool tenantAvailable = false,
        CancellationToken cancellationToken = default)
        => ApiResult.Ok(await menuService.GetTreeAsync(client, tenantAvailable, cancellationToken));

    [HttpGet("{id:long}")]
    [Permission("system:menu:select")]
    public async Task<ApiResult<MenuTreeNodeDto>> GetById(long id, CancellationToken cancellationToken)
        => ApiResult.Ok(await menuService.GetByIdAsync(id, cancellationToken));

    [HttpPost]
    [Permission("system:menu:create")]
    [OpLog("新增菜单", "菜单管理")]
    public async Task<ApiResult<MenuTreeNodeDto>> Create(
        [FromBody] MenuSaveRequest request,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await menuService.CreateAsync(request, cancellationToken));

    [HttpPut("{id:long}")]
    [Permission("system:menu:update")]
    [OpLog("修改菜单", "菜单管理")]
    public async Task<ApiResult<MenuTreeNodeDto>> Update(
        long id,
        [FromBody] MenuSaveRequest request,
        CancellationToken cancellationToken)
        => ApiResult.Ok(await menuService.UpdateAsync(id, request, cancellationToken));

    [HttpDelete("{id:long}")]
    [Permission("system:menu:delete")]
    [OpLog("删除菜单", "菜单管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken cancellationToken)
    {
        await menuService.DeleteAsync(id, cancellationToken);
        return ApiResult.Ok();
    }
}
