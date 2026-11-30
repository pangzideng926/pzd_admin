using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Dicts;

[ApiController]
[Route("api/v1/dicts")]
public sealed class DictsController(IDictService dictService) : ControllerBase
{
    [HttpGet("types")]
    [Permission("system:dict:select")]
    public async Task<ApiResult<PagedResult<DictTypeDto>>> GetTypesPage([FromQuery] DictPageQuery query, CancellationToken ct)
        => ApiResult.Ok(await dictService.GetTypesPageAsync(query, ct));

    [HttpPost("types")]
    [Permission("system:dict:create")]
    [OpLog("新增字典类型", "字典管理")]
    public async Task<ApiResult<DictTypeDto>> CreateType([FromBody] DictTypeSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await dictService.CreateTypeAsync(request, ct));

    [HttpPut("types/{id:long}")]
    [Permission("system:dict:update")]
    [OpLog("修改字典类型", "字典管理")]
    public async Task<ApiResult<DictTypeDto>> UpdateType(long id, [FromBody] DictTypeSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await dictService.UpdateTypeAsync(id, request, ct));

    [HttpDelete("types/{id:long}")]
    [Permission("system:dict:delete")]
    [OpLog("删除字典类型", "字典管理")]
    public async Task<ApiResult> DeleteType(long id, CancellationToken ct)
    {
        await dictService.DeleteTypeAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpGet("items/{dictCode}")]
    public async Task<ApiResult<List<DictDataDto>>> GetItemsByCode(string dictCode, CancellationToken ct)
        => ApiResult.Ok(await dictService.GetItemsByCodeAsync(dictCode, ct));

    [HttpGet("types/{dictTypeId:long}/items")]
    [Permission("system:dict:select")]
    public async Task<ApiResult<PagedResult<DictDataDto>>> GetItemsPageByType(
        long dictTypeId,
        [FromQuery] DictPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await dictService.GetItemsPageByTypeAsync(dictTypeId, query, ct));

    [HttpPost("items")]
    [Permission("system:dict:create")]
    [OpLog("新增字典数据", "字典管理")]
    public async Task<ApiResult<DictDataDto>> CreateItem([FromBody] DictDataSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await dictService.CreateItemAsync(request, ct));

    [HttpPut("items/{id:long}")]
    [Permission("system:dict:update")]
    [OpLog("修改字典数据", "字典管理")]
    public async Task<ApiResult<DictDataDto>> UpdateItem(long id, [FromBody] DictDataSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await dictService.UpdateItemAsync(id, request, ct));

    [HttpDelete("items/{id:long}")]
    [Permission("system:dict:delete")]
    [OpLog("删除字典数据", "字典管理")]
    public async Task<ApiResult> DeleteItem(long id, CancellationToken ct)
    {
        await dictService.DeleteItemAsync(id, ct);
        return ApiResult.Ok();
    }
}
