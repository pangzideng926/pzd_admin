using System.Text.Json;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

[ApiController]
[Route("api/v1/lowcode/{code}")]
public sealed class LowCodeRuntimeController(ILowCodeRuntimeService runtimeService) : ControllerBase
{
    [HttpGet("meta")]
    public async Task<ApiResult<LowCodeRuntimeMetaDto>> GetMeta(string code, CancellationToken ct)
        => ApiResult.Ok(await runtimeService.GetMetaAsync(code, ct));

    [HttpPost("page")]
    public async Task<ApiResult<PagedResult<Dictionary<string, object?>>>> GetPage(
        string code,
        [FromBody] LowCodePageRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.GetPageAsync(code, request ?? new LowCodePageRequest(), ct));

    [HttpGet("{id:long}")]
    public async Task<ApiResult<Dictionary<string, object?>>> GetById(string code, long id, CancellationToken ct)
        => ApiResult.Ok(await runtimeService.GetByIdAsync(code, id, ct));

    [HttpPost]
    [OpLog("新增低代码数据", "低代码")]
    public async Task<ApiResult<LowCodeCreateResultDto>> Create(
        string code,
        [FromBody] Dictionary<string, JsonElement> payload,
        CancellationToken ct)
        => ApiResult.Ok(await runtimeService.CreateAsync(code, payload, ct));

    [HttpPut("{id:long}")]
    [OpLog("编辑低代码数据", "低代码")]
    public async Task<ApiResult> Update(
        string code,
        long id,
        [FromBody] Dictionary<string, JsonElement> payload,
        CancellationToken ct)
    {
        await runtimeService.UpdateAsync(code, id, payload, ct);
        return ApiResult.Ok();
    }

    [HttpDelete]
    [OpLog("删除低代码数据", "低代码")]
    public async Task<ApiResult> Delete(
        string code,
        [FromBody] LowCodeDeleteRequest request,
        CancellationToken ct)
    {
        await runtimeService.DeleteAsync(code, request, ct);
        return ApiResult.Ok();
    }
}
