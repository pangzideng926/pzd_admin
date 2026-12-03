using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Quality.ClosedLoop.Entities;
using Admin.Server.Features.Quality.ClosedLoop.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Quality.ClosedLoop;

/// <summary>
/// S8 QMS 质量闭环控制器：NC 质量异常单（B8-01）、CAPA/8D（B8-02）、供应商质量绩效（B8-03）与质量报表（B8-04）。
/// </summary>
[ApiController]
[Route("api/v1/qms")]
public sealed class QmsClosedLoopController(
    IQmNcService ncService,
    IQmCapaService capaService,
    ISupplierQualityService supplierQualityService,
    IQualityReportService reportService) : ControllerBase
{
    // ==================== B8-01 质量异常单 NC ====================

    [HttpGet("nc")]
    [Permission(QmsClosedLoopPermissions.NcSelect)]
    public async Task<ApiResult<PagedResult<NcDto>>> GetNcPage(
        [FromQuery] NcPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.GetPageAsync(query, ct));

    [HttpGet("nc/{id:long}")]
    [Permission(QmsClosedLoopPermissions.NcSelect)]
    public async Task<ApiResult<NcDto>> GetNcById(long id, CancellationToken ct)
        => ApiResult.Ok(await ncService.GetByIdAsync(id, ct));

    [HttpPost("nc")]
    [Permission(QmsClosedLoopPermissions.NcCreate)]
    [OpLog("新建质量异常单", "质量管理")]
    public async Task<ApiResult<NcDto>> CreateNc(
        [FromBody] CreateNcRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.CreateAsync(request, ct));

    [HttpPost("nc/from-source")]
    [Permission(QmsClosedLoopPermissions.NcCreate)]
    [OpLog("从检验或冻结记录生成NC", "质量管理")]
    public async Task<ApiResult<NcDto>> CreateNcFromSource(
        [FromBody] CreateNcFromSourceRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.CreateFromSourceAsync(request, ct));

    [HttpPut("nc/{id:long}")]
    [Permission(QmsClosedLoopPermissions.NcUpdate)]
    [OpLog("更新质量异常单", "质量管理")]
    public async Task<ApiResult<NcDto>> UpdateNc(
        long id,
        [FromBody] UpdateNcRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.UpdateAsync(id, request, ct));

    [HttpPost("nc/{id:long}/review")]
    [Permission(QmsClosedLoopPermissions.NcDispose)]
    [OpLog("质量异常单进入评审", "质量管理")]
    public async Task<ApiResult<NcDto>> StartNcReview(long id, CancellationToken ct)
        => ApiResult.Ok(await ncService.StartReviewAsync(id, ct));

    [HttpPost("nc/{id:long}/dispose")]
    [Permission(QmsClosedLoopPermissions.NcDispose)]
    [OpLog("处置质量异常单", "质量管理")]
    public async Task<ApiResult<NcDto>> DisposeNc(
        long id,
        [FromBody] DisposeNcRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.DisposeAsync(id, request, ct));

    [HttpPost("nc/{id:long}/close")]
    [Permission(QmsClosedLoopPermissions.NcClose)]
    [OpLog("关闭质量异常单", "质量管理")]
    public async Task<ApiResult<NcDto>> CloseNc(
        long id,
        [FromBody] CloseNcRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.CloseAsync(id, request, ct));

    [HttpPost("nc/{id:long}/freeze")]
    [Permission(QmsClosedLoopPermissions.NcUpdate)]
    [OpLog("质量异常单联动冻结库存", "质量管理")]
    public async Task<ApiResult<NcDto>> FreezeNcInventory(long id, CancellationToken ct)
        => ApiResult.Ok(await ncService.FreezeInventoryAsync(id, ct));

    [HttpPost("nc/{id:long}/escalate-capa")]
    [Permission(QmsClosedLoopPermissions.NcEscalate)]
    [OpLog("质量异常单升级CAPA/8D", "质量管理")]
    public async Task<ApiResult<CapaDto>> EscalateNcToCapa(
        long id,
        [FromBody] EscalateNcToCapaRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await ncService.EscalateToCapaAsync(id, request, ct));

    // ==================== B8-02 CAPA / 8D ====================

    [HttpGet("capa")]
    [Permission(QmsClosedLoopPermissions.CapaSelect)]
    public async Task<ApiResult<PagedResult<CapaDto>>> GetCapaPage(
        [FromQuery] CapaPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.GetPageAsync(query, ct));

    [HttpGet("capa/{id:long}")]
    [Permission(QmsClosedLoopPermissions.CapaSelect)]
    public async Task<ApiResult<CapaDto>> GetCapaById(long id, CancellationToken ct)
        => ApiResult.Ok(await capaService.GetByIdAsync(id, ct));

    [HttpPost("capa")]
    [Permission(QmsClosedLoopPermissions.CapaCreate)]
    [OpLog("新建CAPA/8D单", "质量管理")]
    public async Task<ApiResult<CapaDto>> CreateCapa(
        [FromBody] CreateCapaRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.CreateAsync(request, ct));

    [HttpPut("capa/{id:long}")]
    [Permission(QmsClosedLoopPermissions.CapaUpdate)]
    [OpLog("更新CAPA/8D内容", "质量管理")]
    public async Task<ApiResult<CapaDto>> UpdateCapa(
        long id,
        [FromBody] UpdateCapaRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.UpdateAsync(id, request, ct));

    [HttpPost("capa/{id:long}/investigate")]
    [Permission(QmsClosedLoopPermissions.CapaUpdate)]
    [OpLog("CAPA进入根因调查", "质量管理")]
    public async Task<ApiResult<CapaDto>> StartCapaInvestigation(
        long id,
        [FromBody] AdvanceCapaStageRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.StartInvestigationAsync(id, request, ct));

    [HttpPost("capa/{id:long}/start-action")]
    [Permission(QmsClosedLoopPermissions.CapaUpdate)]
    [OpLog("CAPA进入措施执行", "质量管理")]
    public async Task<ApiResult<CapaDto>> StartCapaActioning(
        long id,
        [FromBody] AdvanceCapaStageRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.StartActioningAsync(id, request, ct));

    [HttpPost("capa/{id:long}/submit-verify")]
    [Permission(QmsClosedLoopPermissions.CapaVerify)]
    [OpLog("CAPA提交效果验证", "质量管理")]
    public async Task<ApiResult<CapaDto>> SubmitCapaVerification(
        long id,
        [FromBody] AdvanceCapaStageRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.SubmitVerificationAsync(id, request, ct));

    [HttpPost("capa/{id:long}/close")]
    [Permission(QmsClosedLoopPermissions.CapaClose)]
    [OpLog("关闭CAPA/8D单", "质量管理")]
    public async Task<ApiResult<CapaDto>> CloseCapa(
        long id,
        [FromBody] AdvanceCapaStageRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.CloseAsync(id, request, ct));

    [HttpPost("capa/{id:long}/actions")]
    [Permission(QmsClosedLoopPermissions.CapaUpdate)]
    [OpLog("新增CAPA明细措施", "质量管理")]
    public async Task<ApiResult<CapaActionDto>> AddCapaAction(
        long id,
        [FromBody] CreateCapaActionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.AddActionAsync(id, request, ct));

    [HttpPost("capa/{id:long}/actions/{actionId:long}/complete")]
    [Permission(QmsClosedLoopPermissions.CapaUpdate)]
    [OpLog("完成CAPA明细措施", "质量管理")]
    public async Task<ApiResult<CapaActionDto>> CompleteCapaAction(
        long id,
        long actionId,
        [FromBody] CompleteCapaActionRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.CompleteActionAsync(id, actionId, request, ct));

    [HttpPost("capa/{id:long}/actions/{actionId:long}/verify")]
    [Permission(QmsClosedLoopPermissions.CapaVerify)]
    [OpLog("验证CAPA明细措施", "质量管理")]
    public async Task<ApiResult<CapaActionDto>> VerifyCapaAction(
        long id,
        long actionId,
        [FromBody] CompleteCapaActionRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.VerifyActionAsync(id, actionId, request, ct));

    [HttpPost("capa/scan-overdue")]
    [Permission(QmsClosedLoopPermissions.CapaScanOverdue)]
    [OpLog("扫描CAPA超期并升级任务", "质量管理")]
    public async Task<ApiResult<CapaOverdueScanResult>> ScanCapaOverdue(
        [FromBody] ScanCapaOverdueRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await capaService.ScanOverdueAsync(request, ct));

    // ==================== B8-03 供应商质量绩效与预警 ====================

    [HttpGet("supplier-quality")]
    [Permission(QmsClosedLoopPermissions.SupplierQualitySelect)]
    public async Task<ApiResult<PagedResult<SupplierQualityDto>>> GetSupplierQualityPage(
        [FromQuery] SupplierQualityQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await supplierQualityService.GetPageAsync(query, ct));

    [HttpGet("supplier-quality/{id:long}")]
    [Permission(QmsClosedLoopPermissions.SupplierQualitySelect)]
    public async Task<ApiResult<SupplierQualityDto>> GetSupplierQualityById(long id, CancellationToken ct)
        => ApiResult.Ok(await supplierQualityService.GetByIdAsync(id, ct));

    [HttpPost("supplier-quality/calculate")]
    [Permission(QmsClosedLoopPermissions.SupplierQualityCalculate)]
    [OpLog("计算供应商质量绩效", "质量管理")]
    public async Task<ApiResult<List<SupplierQualityDto>>> CalculateSupplierQuality(
        [FromBody] CalculateSupplierQualityRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await supplierQualityService.CalculateAsync(request, ct));

    [HttpPost("supplier-quality/{id:long}/toggle-suspension")]
    [Permission(QmsClosedLoopPermissions.SupplierQualitySuspend)]
    [OpLog("切换供应商准入暂停状态", "质量管理")]
    public async Task<ApiResult<SupplierQualityDto>> ToggleSupplierSuspension(
        long id,
        [FromBody] ToggleSupplierSuspensionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await supplierQualityService.ToggleSuspensionAsync(id, request, ct));

    [HttpPost("supplier-quality/partners/{partnerId:long}/suspension")]
    [Permission(QmsClosedLoopPermissions.SupplierQualitySuspend)]
    [OpLog("按供应商切换准入暂停状态", "质量管理")]
    public async Task<ApiResult<SupplierSuspensionStatusDto>> TogglePartnerSuspension(
        long partnerId,
        [FromBody] ToggleSupplierSuspensionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await supplierQualityService.TogglePartnerSuspensionAsync(partnerId, request, ct));

    [HttpGet("supplier-quality/partners/{partnerId:long}/suspended")]
    [Permission(QmsClosedLoopPermissions.SupplierQualitySelect)]
    public async Task<ApiResult<SupplierSuspensionStatusDto>> GetPartnerSuspensionStatus(
        long partnerId,
        CancellationToken ct)
        => ApiResult.Ok(await supplierQualityService.GetSuspensionStatusAsync(partnerId, ct));

    // ==================== B8-04 质量统计报表 ====================

    [HttpGet("reports/summary")]
    [Permission(QmsClosedLoopPermissions.ReportSelect)]
    public async Task<ApiResult<QualityReportSummaryDto>> GetReportSummary(
        [FromQuery] QualityReportQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetSummaryAsync(query, ct));

    [HttpGet("reports/pareto")]
    [Permission(QmsClosedLoopPermissions.ReportSelect)]
    public async Task<ApiResult<QualityParetoDto>> GetReportPareto(
        [FromQuery] QualityReportQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetParetoAsync(query, ct));

    [HttpGet("reports/trend")]
    [Permission(QmsClosedLoopPermissions.ReportSelect)]
    public async Task<ApiResult<QualityTrendDto>> GetReportTrend(
        [FromQuery] QualityReportQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetTrendAsync(query, ct));
}
