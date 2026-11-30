using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Actions;

[ApiController]
[Route("api/v1/actions")]
public sealed class ActionsController(IActionService actionService) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResult<List<ActionDto>>> GetAll(CancellationToken ct)
        => ApiResult.Ok(await actionService.GetAllAsync(ct));

    [HttpPost]
    [SuperAdminOnly]
    [OpLog("新增权限动作", "动作字典")]
    public async Task<ApiResult<ActionDto>> Create([FromBody] ActionSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await actionService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [SuperAdminOnly]
    [OpLog("修改权限动作", "动作字典")]
    public async Task<ApiResult<ActionDto>> Update(long id, [FromBody] ActionSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await actionService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [SuperAdminOnly]
    [OpLog("删除权限动作", "动作字典")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await actionService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
