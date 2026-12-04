using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Materials.Entities;
using Admin.Server.Features.Mes.Materials.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Materials.Controllers;

/// <summary>
/// MES 生产领退补料、倒扣料与 WIP 在制余额接口（全部受 <c>MesFeatureGuard</c> 租户 MES 开关保护）。
/// </summary>
[ApiController]
[Route("api/v1/mes")]
public sealed class MesMaterialsController(
    IMesMaterialService materialService,
    IMesBackflushService backflushService,
    IMesWipService wipService) : ControllerBase
{
    // ==================== 生产领料 / 补料单 ====================

    [HttpGet("materials/issues")]
    [Permission(MesMaterialPermissions.IssueSelect)]
    public async Task<ApiResult<PagedResult<ProdIssueDto>>> GetIssues(
        [FromQuery] ProdIssueQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.GetIssuesAsync(query, ct));

    [HttpGet("materials/issues/pull-candidates")]
    [Permission(MesMaterialPermissions.IssueSelect)]
    public async Task<ApiResult<IReadOnlyList<IssuePullCandidateLineDto>>> GetIssuePullCandidates(
        [FromQuery] long workOrderId,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.GetIssuePullCandidatesAsync(workOrderId, ct));

    [HttpGet("materials/issues/{id:long}")]
    [Permission(MesMaterialPermissions.IssueSelect)]
    public async Task<ApiResult<ProdIssueDto>> GetIssueById(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.GetIssueByIdAsync(id, ct));

    [HttpPost("materials/issues")]
    [Permission(MesMaterialPermissions.IssueCreate)]
    [OpLog("创建生产领/补料单", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> CreateIssue(
        [FromBody] CreateProdIssueRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.CreateIssueAsync(request, ct));

    [HttpPost("materials/issues/create-and-audit")]
    [Permission(MesMaterialPermissions.IssueCreate)]
    [Permission(MesMaterialPermissions.IssueAudit)]
    [OpLog("创建并审核过账生产领/补料单", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> CreateAndAuditIssue(
        [FromBody] CreateAndAuditProdIssueRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.CreateAndAuditIssueAsync(request, ct));

    [HttpPut("materials/issues/{id:long}")]
    [Permission(MesMaterialPermissions.IssueUpdate)]
    [OpLog("编辑生产领/补料单", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> UpdateIssue(
        long id,
        [FromBody] UpdateProdIssueRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.UpdateIssueAsync(id, request, ct));

    [HttpDelete("materials/issues/{id:long}")]
    [Permission(MesMaterialPermissions.IssueDelete)]
    [OpLog("删除生产领/补料单", "生产制造")]
    public async Task<ApiResult> DeleteIssue(long id, CancellationToken ct)
    {
        await materialService.DeleteIssueAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("materials/issues/{id:long}/reserve")]
    [Permission(MesMaterialPermissions.IssueCreate)]
    [OpLog("领料单建立库存预留", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> ReserveIssue(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.ReserveIssueAsync(id, ct));

    [HttpPost("materials/issues/{id:long}/audit")]
    [Permission(MesMaterialPermissions.IssueAudit)]
    [OpLog("审核过账生产领/补料单", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> AuditIssue(
        long id,
        [FromBody] AuditProdIssueRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.AuditIssueAsync(id, request, ct));

    [HttpPost("materials/issues/{id:long}/unaudit")]
    [Permission(MesMaterialPermissions.IssueUnaudit)]
    [OpLog("反审核生产领/补料单", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> UnauditIssue(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.UnauditIssueAsync(id, ct));

    [HttpPost("materials/issues/{id:long}/cancel")]
    [Permission(MesMaterialPermissions.IssueUpdate)]
    [OpLog("取消生产领/补料单", "生产制造")]
    public async Task<ApiResult<ProdIssueDto>> CancelIssue(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.CancelIssueAsync(id, ct));

    // ==================== 生产退料单 ====================

    [HttpGet("materials/returns")]
    [Permission(MesMaterialPermissions.ReturnSelect)]
    public async Task<ApiResult<PagedResult<ProdReturnDto>>> GetReturns(
        [FromQuery] ProdReturnQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.GetReturnsAsync(query, ct));

    [HttpGet("materials/returns/{id:long}")]
    [Permission(MesMaterialPermissions.ReturnSelect)]
    public async Task<ApiResult<ProdReturnDto>> GetReturnById(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.GetReturnByIdAsync(id, ct));

    [HttpPost("materials/returns")]
    [Permission(MesMaterialPermissions.ReturnCreate)]
    [OpLog("创建生产退料单", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> CreateReturn(
        [FromBody] CreateProdReturnRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.CreateReturnAsync(request, ct));

    [HttpPost("materials/returns/create-and-audit")]
    [Permission(MesMaterialPermissions.ReturnCreate)]
    [Permission(MesMaterialPermissions.ReturnAudit)]
    [OpLog("创建并审核入库生产退料单", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> CreateAndAuditReturn(
        [FromBody] CreateAndAuditProdReturnRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.CreateAndAuditReturnAsync(request, ct));

    [HttpPut("materials/returns/{id:long}")]
    [Permission(MesMaterialPermissions.ReturnUpdate)]
    [OpLog("编辑生产退料单", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> UpdateReturn(
        long id,
        [FromBody] UpdateProdReturnRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.UpdateReturnAsync(id, request, ct));

    [HttpDelete("materials/returns/{id:long}")]
    [Permission(MesMaterialPermissions.ReturnDelete)]
    [OpLog("删除生产退料单", "生产制造")]
    public async Task<ApiResult> DeleteReturn(long id, CancellationToken ct)
    {
        await materialService.DeleteReturnAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("materials/returns/{id:long}/inspect")]
    [Permission(MesMaterialPermissions.ReturnInspect)]
    [OpLog("生产退料检验", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> InspectReturn(
        long id,
        [FromBody] InspectProdReturnRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await materialService.InspectReturnAsync(id, request, ct));

    [HttpPost("materials/returns/{id:long}/audit")]
    [Permission(MesMaterialPermissions.ReturnAudit)]
    [OpLog("审核入库生产退料单", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> AuditReturn(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.AuditReturnAsync(id, ct));

    [HttpPost("materials/returns/{id:long}/unaudit")]
    [Permission(MesMaterialPermissions.ReturnUnaudit)]
    [OpLog("反审核生产退料单", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> UnauditReturn(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.UnauditReturnAsync(id, ct));

    [HttpPost("materials/returns/{id:long}/cancel")]
    [Permission(MesMaterialPermissions.ReturnUpdate)]
    [OpLog("取消生产退料单", "生产制造")]
    public async Task<ApiResult<ProdReturnDto>> CancelReturn(long id, CancellationToken ct)
        => ApiResult.Ok(await materialService.CancelReturnAsync(id, ct));

    // ==================== 倒扣料引擎 ====================

    [HttpGet("backflush/logs")]
    [Permission(MesMaterialPermissions.BackflushSelect)]
    public async Task<ApiResult<PagedResult<BackflushLogDto>>> GetBackflushLogs(
        [FromQuery] BackflushLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await backflushService.GetBackflushLogsAsync(query, ct));

    [HttpPost("backflush/execute")]
    [Permission(MesMaterialPermissions.BackflushExecute)]
    [OpLog("执行生产倒扣料", "生产制造")]
    public async Task<ApiResult<BackflushExecutionResultDto>> ExecuteBackflush(
        [FromBody] BackflushRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await backflushService.ExecuteBackflushAsync(request, ct));

    [HttpPost("backflush/reverse/{reportOrCompletionId:long}")]
    [Permission(MesMaterialPermissions.BackflushExecute)]
    [OpLog("冲回生产倒扣料", "生产制造")]
    public async Task<ApiResult<IReadOnlyList<BackflushLogDto>>> ReverseBackflush(
        long reportOrCompletionId,
        CancellationToken ct)
        => ApiResult.Ok(await backflushService.ReverseBackflushAsync(reportOrCompletionId, ct));

    // ==================== WIP 在制余额与对账 ====================

    [HttpGet("wip")]
    [Permission(MesMaterialPermissions.WipSelect)]
    public async Task<ApiResult<PagedResult<WipBalanceDto>>> GetWipPage(
        [FromQuery] WipQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await wipService.GetWipPageAsync(query, ct));

    [HttpGet("wip/ledgers")]
    [Permission(MesMaterialPermissions.WipSelect)]
    public async Task<ApiResult<PagedResult<WipLedgerDto>>> GetWipLedgers(
        [FromQuery] WipLedgerQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await wipService.GetWipLedgersAsync(query, ct));

    [HttpGet("wip/work-orders/{workOrderId:long}/summary")]
    [Permission(MesMaterialPermissions.WipSelect)]
    public async Task<ApiResult<WorkOrderWipSummaryDto>> GetWorkOrderWipSummary(
        long workOrderId,
        CancellationToken ct)
        => ApiResult.Ok(await wipService.GetWorkOrderWipSummaryAsync(workOrderId, ct));
}
