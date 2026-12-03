using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Equipment.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Equipment.Controllers;

/// <summary>
/// S9 B9-03 安灯呼叫、升级链与响应时长统计控制器。
/// </summary>
[ApiController]
[Route("api/v1/mes/andon")]
public sealed class MesAndonController(IMesAndonService andonService) : ControllerBase
{
    [HttpGet("calls")]
    [Permission(MesEquipmentPermissions.AndonSelect)]
    public async Task<ApiResult<PagedResult<MesAndonCallDto>>> GetCalls(
        [FromQuery] AndonCallQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.GetCallsAsync(query, ct));

    [HttpGet("calls/{id:long}")]
    [Permission(MesEquipmentPermissions.AndonSelect)]
    public async Task<ApiResult<MesAndonCallDto>> GetCallById(long id, CancellationToken ct)
        => ApiResult.Ok(await andonService.GetCallByIdAsync(id, ct));

    [HttpPost("calls")]
    [Permission(MesEquipmentPermissions.AndonCreate)]
    [OpLog("发起安灯呼叫", "安灯管理")]
    public async Task<ApiResult<MesAndonCallDto>> CreateCall(
        [FromBody] CreateAndonCallRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.CreateCallAsync(request, ct));

    [HttpPost("calls/{id:long}/acknowledge")]
    [Permission(MesEquipmentPermissions.AndonAcknowledge)]
    [OpLog("响应安灯呼叫", "安灯管理")]
    public async Task<ApiResult<MesAndonCallDto>> AcknowledgeCall(
        long id,
        [FromBody] AndonActionRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.AcknowledgeCallAsync(id, request, ct));

    [HttpPost("calls/{id:long}/resolve")]
    [Permission(MesEquipmentPermissions.AndonResolve)]
    [OpLog("解决安灯呼叫", "安灯管理")]
    public async Task<ApiResult<MesAndonCallDto>> ResolveCall(
        long id,
        [FromBody] AndonActionRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.ResolveCallAsync(id, request, ct));

    [HttpPost("calls/{id:long}/close")]
    [Permission(MesEquipmentPermissions.AndonClose)]
    [OpLog("关闭安灯呼叫", "安灯管理")]
    public async Task<ApiResult<MesAndonCallDto>> CloseCall(
        long id,
        [FromBody] AndonActionRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.CloseCallAsync(id, request, ct));

    [HttpPost("scan-escalations")]
    [Permission(MesEquipmentPermissions.AndonEscalate)]
    [OpLog("扫描安灯超时升级", "安灯管理")]
    public async Task<ApiResult<ScanAndonEscalationsResultDto>> ScanEscalations(
        [FromBody] ScanAndonEscalationsRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.ScanEscalationsAsync(request, ct));

    [HttpGet("stats")]
    [Permission(MesEquipmentPermissions.AndonSelect)]
    public async Task<ApiResult<AndonStatsDto>> GetStats(
        [FromQuery] AndonStatsQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.GetStatsAsync(query, ct));
}
