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
/// MES BOM 升级版接口（版本审核、替代料、多级展开/导出、Where-Used 反查，S3 B3-01）。
/// 全部端点受 <see cref="MesFeatureGuard.IsTenantMesEnabledAsync"/> 门禁保护。
/// </summary>
[ApiController]
[Route("api/v1/mes/bom")]
public sealed class MesBomController(
    IBomService bomService,
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : ControllerBase
{
    [HttpGet("{id:long}")]
    [Permission("lc:md_bom:select")]
    public async Task<ApiResult<BomDetailDto>> GetById(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.GetByIdAsync(id, ct));
    }

    [HttpPost("{id:long}/audit")]
    [Permission("lc:md_bom:update")]
    [OpLog("审核BOM", "生产制造")]
    public async Task<ApiResult<BomDetailDto>> Audit(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.AuditAsync(id, ct));
    }

    [HttpPost("{id:long}/unaudit")]
    [Permission("lc:md_bom:update")]
    [OpLog("反审核BOM", "生产制造")]
    public async Task<ApiResult<BomDetailDto>> Unaudit(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.UnauditAsync(id, ct));
    }

    [HttpPost("{id:long}/disable")]
    [Permission("lc:md_bom:update")]
    [OpLog("停用BOM", "生产制造")]
    public async Task<ApiResult<BomDetailDto>> Disable(long id, CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.DisableAsync(id, ct));
    }

    [HttpPost("{id:long}/new-version")]
    [Permission("lc:md_bom:create")]
    [OpLog("创建BOM新版本", "生产制造")]
    public async Task<ApiResult<BomDetailDto>> CreateNewVersion(
        long id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateBomNewVersionRequest? request,
        CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.CreateNewVersionAsync(id, request, ct));
    }

    [HttpGet("{bomId:long}/substitutes")]
    [Permission("lc:md_bom:select")]
    public async Task<ApiResult<IReadOnlyList<BomSubstituteDto>>> GetSubstitutes(
        long bomId,
        [FromQuery] long? bomLineId,
        CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.GetSubstitutesAsync(bomId, bomLineId, ct));
    }

    [HttpPost("{bomId:long}/substitutes")]
    [Permission("lc:md_bom:update")]
    [OpLog("新增BOM替代料", "生产制造")]
    public async Task<ApiResult<BomSubstituteDto>> CreateSubstitute(
        long bomId,
        [FromBody] SaveBomSubstituteRequest request,
        CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.CreateSubstituteAsync(bomId, request, ct));
    }

    [HttpPut("{bomId:long}/substitutes/{subId:long}")]
    [Permission("lc:md_bom:update")]
    [OpLog("更新BOM替代料", "生产制造")]
    public async Task<ApiResult<BomSubstituteDto>> UpdateSubstitute(
        long bomId,
        long subId,
        [FromBody] SaveBomSubstituteRequest request,
        CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.UpdateSubstituteAsync(bomId, subId, request, ct));
    }

    [HttpDelete("{bomId:long}/substitutes/{subId:long}")]
    [Permission("lc:md_bom:update")]
    [OpLog("删除BOM替代料", "生产制造")]
    public async Task<ApiResult<object>> DeleteSubstitute(
        long bomId,
        long subId,
        CancellationToken ct)
    {
        await EnsureMesEnabledAsync(ct);
        await bomService.DeleteSubstituteAsync(bomId, subId, ct);
        return ApiResult.Ok<object>(new { deleted = true });
    }

    [HttpGet("{id:long}/explode")]
    [Permission("lc:md_bom:select")]
    public async Task<ApiResult<BomExplodeResultDto>> Explode(
        long id,
        [FromQuery] decimal qty = 1m,
        [FromQuery] DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.ExplodeAsync(id, qty, asOfDate, ct));
    }

    [HttpGet("{id:long}/explode/export")]
    [Permission("lc:md_bom:export")]
    [OpLog("导出BOM多级展开", "生产制造")]
    public async Task<IActionResult> ExportExplode(
        long id,
        [FromQuery] decimal qty = 1m,
        [FromQuery] DateTime? asOfDate = null,
        CancellationToken ct = default)
    {
        await EnsureMesEnabledAsync(ct);
        var (content, fileName) = await bomService.ExportExplodeExcelAsync(id, qty, asOfDate, ct);
        return File(
            content,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    [HttpGet("where-used")]
    [Permission("lc:md_bom:select")]
    public async Task<ApiResult<IReadOnlyList<BomWhereUsedItemDto>>> WhereUsed(
        [FromQuery] long materialId,
        [FromQuery] bool includeSubstitutes = true,
        CancellationToken ct = default)
    {
        await EnsureMesEnabledAsync(ct);
        return ApiResult.Ok(await bomService.WhereUsedAsync(materialId, includeSubstitutes, ct));
    }

    private Task EnsureMesEnabledAsync(CancellationToken ct)
        => MesControllerGuard.EnsureMesEnabledAsync(db, currentUser, currentTenant, ct);
}
