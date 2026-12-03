using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Quality.Engine.Entities;
using Admin.Server.Features.Quality.Engine.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Quality.Engine;

/// <summary>
/// 统一检验方案、GB/T 2828.1 抽样引擎与统一质量门禁接口（S6 B6-01/B6-02/B6-05）。
/// </summary>
[ApiController]
[Route("api/v1/qms")]
public sealed class QmsEngineController(
    IInspectPlanService planService,
    ISamplingEngine samplingEngine,
    IQualityGate qualityGate) : ControllerBase
{
    // ==================== B6-01 检验方案 ====================

    [HttpGet("inspect-plans")]
    [Permission(QmsEnginePermissions.PlanSelect)]
    public async Task<ApiResult<PagedResult<InspectPlanDto>>> GetPlans(
        [FromQuery] InspectPlanQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await planService.GetPlansAsync(query, ct));

    [HttpGet("inspect-plans/resolve")]
    [Permission(QmsEnginePermissions.PlanSelect)]
    public async Task<ApiResult<ResolvedInspectPlanDto?>> ResolvePlan(
        [FromQuery] string stage,
        [FromQuery] long materialId,
        [FromQuery] long? partnerId = null,
        [FromQuery] DateTime? asOfDate = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await planService.ResolvePlanAsync(stage, materialId, partnerId, asOfDate, ct));

    [HttpGet("inspect-plans/{id:long}")]
    [Permission(QmsEnginePermissions.PlanSelect)]
    public async Task<ApiResult<InspectPlanDto>> GetPlanById(long id, CancellationToken ct)
        => ApiResult.Ok(await planService.GetPlanByIdAsync(id, ct));

    [HttpPost("inspect-plans")]
    [Permission(QmsEnginePermissions.PlanCreate)]
    [OpLog("新建检验方案", "质量管理")]
    public async Task<ApiResult<InspectPlanDto>> CreatePlan(
        [FromBody] SaveInspectPlanRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await planService.CreatePlanAsync(request, ct));

    [HttpPut("inspect-plans/{id:long}")]
    [Permission(QmsEnginePermissions.PlanUpdate)]
    [OpLog("编辑检验方案", "质量管理")]
    public async Task<ApiResult<InspectPlanDto>> UpdatePlan(
        long id,
        [FromBody] SaveInspectPlanRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await planService.UpdatePlanAsync(id, request, ct));

    [HttpDelete("inspect-plans/{id:long}")]
    [Permission(QmsEnginePermissions.PlanDelete)]
    [OpLog("删除检验方案", "质量管理")]
    public async Task<ApiResult> DeletePlan(long id, CancellationToken ct)
    {
        await planService.DeletePlanAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("inspect-plans/{id:long}/audit")]
    [Permission(QmsEnginePermissions.PlanAudit)]
    [OpLog("审核生效检验方案", "质量管理")]
    public async Task<ApiResult<InspectPlanDto>> AuditPlan(long id, CancellationToken ct)
        => ApiResult.Ok(await planService.AuditPlanAsync(id, ct));

    [HttpPost("inspect-plans/{id:long}/invalidate")]
    [Permission(QmsEnginePermissions.PlanInvalidate)]
    [OpLog("失效检验方案", "质量管理")]
    public async Task<ApiResult<InspectPlanDto>> InvalidatePlan(long id, CancellationToken ct)
        => ApiResult.Ok(await planService.InvalidatePlanAsync(id, ct));

    [HttpPost("inspect-plans/{id:long}/new-version")]
    [Permission(QmsEnginePermissions.PlanCreate)]
    [OpLog("基于版本生成新检验方案", "质量管理")]
    public async Task<ApiResult<InspectPlanDto>> CreateNewVersion(
        long id,
        [FromBody] CreateNewVersionRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await planService.CreateNewVersionAsync(id, request, ct));

    // ==================== B6-02 抽样引擎与严宽转移 ====================

    [HttpPost("sampling/calculate")]
    [Permission(QmsEnginePermissions.SamplingCalculate)]
    public async Task<ApiResult<SamplingCalculateResult>> CalculateSampling(
        [FromBody] SamplingCalculateRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await samplingEngine.CalculateSamplingAsync(request, ct));

    [HttpGet("sampling/switch-state")]
    [Permission(QmsEnginePermissions.PlanSelect)]
    public async Task<ApiResult<AqlSwitchStateDto>> GetSwitchState(
        [FromQuery] string stage,
        [FromQuery] long materialId,
        [FromQuery] long? partnerId = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await samplingEngine.GetSwitchStateAsync(stage, materialId, partnerId, ct));

    [HttpPost("sampling/record-result")]
    [Permission(QmsEnginePermissions.SamplingCalculate)]
    [OpLog("记录检验批结果并执行AQL严宽转移", "质量管理")]
    public async Task<ApiResult<AqlSwitchTransitionResult>> RecordInspectionResult(
        [FromBody] RecordInspectionResultRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await samplingEngine.RecordInspectionResultAsync(request, ct));

    [HttpPost("sampling/switch-state/reset")]
    [Permission(QmsEnginePermissions.PlanUpdate)]
    [OpLog("重置AQL严格度状态", "质量管理")]
    public async Task<ApiResult<AqlSwitchStateDto>> ResetSwitchState(
        [FromQuery] string stage,
        [FromQuery] long materialId,
        [FromQuery] long? partnerId = null,
        [FromQuery] string? targetSeverity = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await samplingEngine.ResetSwitchStateAsync(stage, materialId, partnerId, targetSeverity, ct));

    // ==================== B6-05 质量门禁配置与审计日志 ====================

    [HttpGet("gates/overrides")]
    [Permission(QmsEnginePermissions.GateSelect)]
    public async Task<ApiResult<PagedResult<GateOverrideDto>>> GetOverrides(
        [FromQuery] GateOverrideQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await qualityGate.GetOverridesAsync(query, ct));

    [HttpPost("gates/overrides")]
    [Permission(QmsEnginePermissions.GateManage)]
    [OpLog("新增质量门禁豁免开关", "质量管理")]
    public async Task<ApiResult<GateOverrideDto>> CreateOverride(
        [FromBody] SaveGateOverrideRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await qualityGate.CreateOverrideAsync(request, ct));

    [HttpPut("gates/overrides/{id:long}")]
    [Permission(QmsEnginePermissions.GateManage)]
    [OpLog("编辑质量门禁豁免开关", "质量管理")]
    public async Task<ApiResult<GateOverrideDto>> UpdateOverride(
        long id,
        [FromBody] SaveGateOverrideRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await qualityGate.UpdateOverrideAsync(id, request, ct));

    [HttpDelete("gates/overrides/{id:long}")]
    [Permission(QmsEnginePermissions.GateManage)]
    [OpLog("删除质量门禁豁免开关", "质量管理")]
    public async Task<ApiResult> DeleteOverride(long id, CancellationToken ct)
    {
        await qualityGate.DeleteOverrideAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpGet("gates/logs")]
    [Permission(QmsEnginePermissions.GateSelect)]
    public async Task<ApiResult<PagedResult<GateLogDto>>> GetLogs(
        [FromQuery] GateLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await qualityGate.GetLogsAsync(query, ct));

    [HttpPost("gates/check")]
    [Permission(QmsEnginePermissions.GateCheck)]
    [OpLog("执行统一质量门禁校验", "质量管理")]
    public async Task<ApiResult<QualityGateResult>> CheckGate(
        [FromBody] QualityGateCheckRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await qualityGate.CheckAsync(request, ct));
}
