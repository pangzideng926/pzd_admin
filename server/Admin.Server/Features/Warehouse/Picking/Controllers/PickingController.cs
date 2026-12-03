using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Picking.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Warehouse.Picking.Controllers;

/// <summary>
/// 拣货单管理 API 控制器（<c>/api/v1/wms/pick-lists</c>，S1 B1-03）。
/// </summary>
[ApiController]
[Route("api/v1/wms/pick-lists")]
public sealed class PickingController(IPickingService pickingService) : ControllerBase
{
    [HttpGet]
    [Permission(PickingPermissions.PickSelect)]
    public async Task<ApiResult<PagedResult<PickListSummaryDto>>> GetPage(
        [FromQuery] PickListPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.GetPageAsync(query, ct));

    [HttpGet("sources")]
    [Permission(PickingPermissions.PickSelect)]
    public async Task<ApiResult<IReadOnlyList<PickableSourceDocDto>>> GetSources(
        [FromQuery] string? sourcePage = null,
        [FromQuery] long? warehouseId = null,
        [FromQuery] string? keyword = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pickingService.GetPickableSourcesAsync(sourcePage, warehouseId, keyword, ct));

    [HttpGet("shortages")]
    [Permission(PickingPermissions.PickSelect)]
    public async Task<ApiResult<IReadOnlyList<PickShortageDto>>> GetShortages(
        [FromQuery] long? pickListId = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pickingService.GetShortagesAsync(pickListId, ct));

    [HttpGet("{id:long}")]
    [Permission(PickingPermissions.PickSelect)]
    public async Task<ApiResult<PickListDetailDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await pickingService.GetByIdAsync(id, ct));

    [HttpPost("generate")]
    [Permission(PickingPermissions.PickCreate)]
    [OpLog("生成拣货单", "拣货管理")]
    public async Task<ApiResult<PickListDetailDto>> Generate(
        [FromBody] GeneratePickListRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.GenerateAsync(request, ct));

    [HttpPost("{id:long}/release")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("下达拣货单", "拣货管理")]
    public async Task<ApiResult<PickListDetailDto>> Release(
        long id,
        [FromBody] ReleasePickListRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.ReleaseAsync(id, request, ct));

    [HttpPost("{id:long}/cancel")]
    [Permission(PickingPermissions.PickOther)]
    [OpLog("取消拣货单", "拣货管理")]
    public async Task<ApiResult<PickListDetailDto>> Cancel(
        long id,
        [FromBody] CancelPickListRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.CancelAsync(id, request, ct));

    [HttpPost("{id:long}/pick-line")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("确认拣货明细", "拣货管理")]
    public async Task<ApiResult<PickListDetailDto>> PickLine(
        long id,
        [FromBody] PickLineRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.PickLineAsync(id, request, ct));

    [HttpPost("{id:long}/shortage")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("登记拣货缺货", "拣货管理")]
    public async Task<ApiResult<PickListDetailDto>> ReportShortage(
        long id,
        [FromBody] ReportShortageRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.ReportShortageAsync(id, request, ct));

    [HttpPost("{id:long}/pack")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("复核打包拣货单", "拣货管理")]
    public async Task<ApiResult<PickListDetailDto>> Pack(
        long id,
        [FromBody] PackPickListRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await pickingService.PackAsync(id, request, ct));
}
