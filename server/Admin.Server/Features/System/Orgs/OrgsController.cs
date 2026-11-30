using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Orgs;

[ApiController]
[Route("api/v1/orgs")]
public sealed class OrgsController(IOrgService orgService) : ControllerBase
{
    [HttpGet("tree")]
    [Permission("system:org:select")]
    public async Task<ApiResult<List<OrgTreeNode>>> GetTree([FromQuery] OrgTreeQuery query, CancellationToken ct)
        => ApiResult.Ok(await orgService.GetTreeAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission("system:org:select")]
    public async Task<ApiResult<OrgTreeNode>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await orgService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:org:create")]
    [OpLog("新增机构", "机构管理")]
    public async Task<ApiResult<OrgTreeNode>> Create([FromBody] OrgSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await orgService.CreateAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:org:update")]
    [OpLog("修改机构", "机构管理")]
    public async Task<ApiResult<OrgTreeNode>> Update(long id, [FromBody] OrgSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await orgService.UpdateAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:org:delete")]
    [OpLog("删除机构", "机构管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await orgService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
