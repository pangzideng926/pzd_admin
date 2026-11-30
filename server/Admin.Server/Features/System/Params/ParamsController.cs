using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Params;

[ApiController]
[Route("api/v1/params")]
public sealed class ParamsController(IParamService paramService) : ControllerBase
{
    [HttpGet]
    [Permission("system:param:select")]
    public async Task<ApiResult<List<ParamModuleGroupDto>>> GetGrouped([FromQuery] ParamQuery query, CancellationToken ct)
        => ApiResult.Ok(await paramService.GetGroupedAsync(query, ct));

    [HttpGet("{key}/values")]
    [Permission("system:param:select")]
    public async Task<ApiResult<List<ParamValueDto>>> GetValues(string key, CancellationToken ct)
        => ApiResult.Ok(await paramService.GetValuesByKeyAsync(key, ct));

    [HttpPut("{key}/values")]
    [Permission("system:param:update")]
    [OpLog("维护系统参数", "参数中心")]
    public async Task<ApiResult<ParamValueDto>> UpsertValue(
        string key,
        [FromBody] ParamValueSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await paramService.UpsertValueAsync(key, request, ct));

    [HttpDelete("values/{id:long}")]
    [Permission("system:param:update")]
    [OpLog("删除参数覆盖值", "参数中心")]
    public async Task<ApiResult> DeleteValue(long id, CancellationToken ct)
    {
        await paramService.DeleteValueAsync(id, ct);
        return ApiResult.Ok();
    }
}
