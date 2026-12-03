using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Equipment.Services;
using Admin.Server.Features.Pda.Dtos;
using Admin.Server.Features.Pda.Services;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Mvc;
using SqlSugar;

namespace Admin.Server.Features.Mes.Equipment.Controllers;

/// <summary>
/// S9 B9-03 PDA 一键安灯呼叫与现场处置控制器（独立路径 <c>/api/v1/pda/mes/andon/*</c>）。
/// 受 <see cref="MesFeatureGuard"/> 与 <c>Idempotency-Key</c> 幂等保护。
/// </summary>
[ApiController]
[Route("api/v1/pda/mes/andon")]
public sealed class MesPdaAndonController(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMesAndonService andonService,
    PdaIdempotencyService idempotencyService) : ControllerBase
{
    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    [HttpGet("options")]
    [Permission(MesEquipmentPermissions.AndonSelect)]
    public async Task<ApiResult<PdaAndonOptionsDto>> GetOptions(CancellationToken ct)
        => ApiResult.Ok(await andonService.GetPdaOptionsAsync(ct));

    [HttpGet("calls")]
    [Permission(MesEquipmentPermissions.AndonSelect)]
    public async Task<ApiResult<PagedResult<MesAndonCallDto>>> GetCalls(
        [FromQuery] AndonCallQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await andonService.GetCallsAsync(query, ct));

    [HttpPost("call")]
    [Permission(MesEquipmentPermissions.AndonCreate)]
    [OpLog("PDA一键安灯呼叫", "PDA安灯")]
    public async Task<ApiResult<PdaCommandResponseDto<MesAndonCallDto>>> TriggerCall(
        [FromBody] CreateAndonCallRequest request,
        CancellationToken ct)
    {
        await MesFeatureGuard.EnsureMesEnabledAsync(db, ResolveTenantId(), ct);
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var res = await idempotencyService.ExecuteIdempotentAsync(
            pageCode: "mes_andon",
            commandName: "andon_call",
            idempotencyKey: key,
            bizDedupKey: null,
            action: () => andonService.CreateCallAsync(request, ct),
            response: Response,
            ct: ct);
        return ApiResult.Ok(res);
    }

    [HttpPost("calls/{id:long}/acknowledge")]
    [Permission(MesEquipmentPermissions.AndonAcknowledge)]
    [OpLog("PDA响应安灯呼叫", "PDA安灯")]
    public async Task<ApiResult<PdaCommandResponseDto<MesAndonCallDto>>> AcknowledgeCall(
        long id,
        [FromBody] AndonActionRequest? request,
        CancellationToken ct)
    {
        await MesFeatureGuard.EnsureMesEnabledAsync(db, ResolveTenantId(), ct);
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var res = await idempotencyService.ExecuteIdempotentAsync(
            pageCode: "mes_andon",
            commandName: "andon_acknowledge",
            idempotencyKey: key,
            bizDedupKey: null,
            action: () => andonService.AcknowledgeCallAsync(id, request, ct),
            response: Response,
            ct: ct);
        return ApiResult.Ok(res);
    }

    [HttpPost("calls/{id:long}/resolve")]
    [Permission(MesEquipmentPermissions.AndonResolve)]
    [OpLog("PDA解决安灯呼叫", "PDA安灯")]
    public async Task<ApiResult<PdaCommandResponseDto<MesAndonCallDto>>> ResolveCall(
        long id,
        [FromBody] AndonActionRequest? request,
        CancellationToken ct)
    {
        await MesFeatureGuard.EnsureMesEnabledAsync(db, ResolveTenantId(), ct);
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var res = await idempotencyService.ExecuteIdempotentAsync(
            pageCode: "mes_andon",
            commandName: "andon_resolve",
            idempotencyKey: key,
            bizDedupKey: null,
            action: () => andonService.ResolveCallAsync(id, request, ct),
            response: Response,
            ct: ct);
        return ApiResult.Ok(res);
    }
}
