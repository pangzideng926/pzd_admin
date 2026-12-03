using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Services;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Controllers;

/// <summary>
/// MES 工艺路线升级版接口（版本审核、有效版本匹配与新版本复制，S3 B3-02）。
/// 全部端点受 <see cref="MesFeatureGuard.IsTenantMesEnabledAsync"/> 门禁保护。
/// </summary>
[ApiController]
[Route("api/v1/mes/routing")]
public sealed class MesRoutingController(
    IRoutingService routingService,
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : ControllerBase
{
    [HttpGet("{id:long}")]
    [Permission("lc:md_routing:select")]
    public async Task<ApiResult<RoutingDetailDto>> GetById(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await routingService.GetByIdAsync(id, ct));
    }

    [HttpGet("effective")]
    [Permission("lc:md_routing:select")]
    public async Task<ApiResult<RoutingDetailDto?>> GetEffective(
        [FromQuery] long materialId,
        [FromQuery] DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await routingService.GetEffectiveRoutingAsync(materialId, asOfDate, ct));
    }

    [HttpPost("{id:long}/audit")]
    [Permission("lc:md_routing:update")]
    [OpLog("审核工艺路线", "生产制造")]
    public async Task<ApiResult<RoutingDetailDto>> Audit(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await routingService.AuditAsync(id, ct));
    }

    [HttpPost("{id:long}/unaudit")]
    [Permission("lc:md_routing:update")]
    [OpLog("反审核工艺路线", "生产制造")]
    public async Task<ApiResult<RoutingDetailDto>> Unaudit(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await routingService.UnauditAsync(id, ct));
    }

    [HttpPost("{id:long}/disable")]
    [Permission("lc:md_routing:update")]
    [OpLog("停用工艺路线", "生产制造")]
    public async Task<ApiResult<RoutingDetailDto>> Disable(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await routingService.DisableAsync(id, ct));
    }

    [HttpPost("{id:long}/new-version")]
    [Permission("lc:md_routing:create")]
    [OpLog("创建工艺路线新版本", "生产制造")]
    public async Task<ApiResult<RoutingDetailDto>> CreateNewVersion(
        long id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateRoutingNewVersionRequest? request,
        CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await routingService.CreateNewVersionAsync(id, request, ct));
    }

    private Task EnsureMesEnabledAsync(CancellationToken ct)
        => MesControllerGuard.EnsureMesEnabledAsync(db, currentUser, currentTenant, ct);
}
