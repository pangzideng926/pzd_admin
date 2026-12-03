using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.Picking.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Warehouse.Picking.Controllers;

/// <summary>
/// 波次管理 API 控制器（<c>/api/v1/wms/waves</c>，S1 B1-04）。
/// </summary>
[ApiController]
[Route("api/v1/wms/waves")]
public sealed class WavesController(IWaveService waveService) : ControllerBase
{
    [HttpGet]
    [Permission(PickingPermissions.WaveSelect)]
    public async Task<ApiResult<PagedResult<WaveSummaryDto>>> GetPage(
        [FromQuery] WavePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission(PickingPermissions.WaveSelect)]
    public async Task<ApiResult<WaveDetailDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await waveService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission(PickingPermissions.WaveCreate)]
    [OpLog("创建波次", "波次管理")]
    public async Task<ApiResult<WaveDetailDto>> Create(
        [FromBody] CreateWaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.CreateAsync(request, ct));

    [HttpPost("auto-group")]
    [Permission(PickingPermissions.WaveCreate)]
    [OpLog("自动分组创建波次", "波次管理")]
    public async Task<ApiResult<IReadOnlyList<WaveDetailDto>>> AutoGroup(
        [FromBody] AutoGroupWaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.AutoGroupAsync(request, ct));

    [HttpPost("{id:long}/release")]
    [Permission(PickingPermissions.WaveUpdate)]
    [OpLog("释放波次", "波次管理")]
    public async Task<ApiResult<WaveDetailDto>> Release(
        long id,
        [FromBody] ReleaseWaveRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.ReleaseAsync(id, request, ct));

    [HttpPost("{id:long}/split")]
    [Permission(PickingPermissions.WaveUpdate)]
    [OpLog("拆分波次", "波次管理")]
    public async Task<ApiResult<WaveDetailDto>> Split(
        long id,
        [FromBody] SplitWaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.SplitAsync(id, request, ct));

    [HttpPost("{id:long}/rollback")]
    [Permission(PickingPermissions.WaveOther)]
    [OpLog("回退波次", "波次管理")]
    public async Task<ApiResult<WaveDetailDto>> Rollback(
        long id,
        [FromBody] RollbackWaveRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.RollbackAsync(id, request, ct));

    [HttpPost("{id:long}/cancel")]
    [Permission(PickingPermissions.WaveOther)]
    [OpLog("取消波次", "波次管理")]
    public async Task<ApiResult<WaveDetailDto>> Cancel(
        long id,
        [FromBody] CancelPickListRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await waveService.CancelAsync(id, request?.Reason, ct));
}
