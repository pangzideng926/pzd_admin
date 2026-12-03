using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Execution.Entities;
using Admin.Server.Features.Mes.Execution.Services;
using Admin.Server.Features.System.Tasks;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Execution.Controllers;

/// <summary>
/// MES 派工排程、报工冲回与生产看板控制器（全部接口受 <see cref="System.Tenants.MesFeatureGuard"/> 保护，租户关闭 MES 返回 403）。
/// </summary>
[ApiController]
[Route("api/v1/mes")]
public sealed class MesExecutionController(
    IMesDispatchService dispatchService,
    IMesReportService reportService,
    IMesBoardService boardService) : ControllerBase
{
    // ==================== B5-01 派工与工序排程 ====================

    [HttpGet("dispatch")]
    [Permission(MesExecutionPermissions.DispatchSelect)]
    public async Task<ApiResult<PagedResult<MesDispatchDto>>> GetDispatches(
        [FromQuery] DispatchQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await dispatchService.GetDispatchesAsync(query, ct));

    [HttpGet("dispatch/pending")]
    [Permission(MesExecutionPermissions.DispatchSelect)]
    public async Task<ApiResult<PagedResult<PendingDispatchOperationDto>>> GetPendingOperations(
        [FromQuery] PendingDispatchQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await dispatchService.GetPendingOperationsAsync(query, ct));

    [HttpGet("dispatch/operators")]
    [Permission(MesExecutionPermissions.DispatchSelect)]
    public async Task<ApiResult<IReadOnlyList<MesOperatorOptionDto>>> GetOperators(CancellationToken ct)
        => ApiResult.Ok(await dispatchService.GetOperatorsAsync(ct));

    [HttpGet("dispatch/{id:long}")]
    [Permission(MesExecutionPermissions.DispatchSelect)]
    public async Task<ApiResult<MesDispatchDto>> GetDispatchById(long id, CancellationToken ct)
        => ApiResult.Ok(await dispatchService.GetDispatchByIdAsync(id, ct));

    [HttpPost("dispatch")]
    [Permission(MesExecutionPermissions.DispatchCreate)]
    [OpLog("创建工序派工", "生产执行")]
    public async Task<ApiResult<MesDispatchDto>> CreateDispatch(
        [FromBody] DispatchItemInput request,
        CancellationToken ct)
        => ApiResult.Ok(await dispatchService.CreateDispatchAsync(request, ct));

    [HttpPost("dispatch/batch")]
    [Permission(MesExecutionPermissions.DispatchCreate)]
    [OpLog("批量工序派工", "生产执行")]
    public async Task<ApiResult<BatchDispatchResultDto>> BatchDispatch(
        [FromBody] BatchDispatchRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await dispatchService.BatchDispatchAsync(request, ct));

    [HttpPut("dispatch/{id:long}")]
    [Permission(MesExecutionPermissions.DispatchUpdate)]
    [OpLog("调整派工排程", "生产执行")]
    public async Task<ApiResult<MesDispatchDto>> UpdateDispatch(
        long id,
        [FromBody] UpdateDispatchRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await dispatchService.UpdateDispatchAsync(id, request, ct));

    [HttpPost("dispatch/{id:long}/cancel")]
    [Permission(MesExecutionPermissions.DispatchDelete)]
    [OpLog("取消工序派工", "生产执行")]
    public async Task<ApiResult<MesDispatchDto>> CancelDispatch(
        long id,
        [FromBody] ReverseReportRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await dispatchService.CancelDispatchAsync(id, request?.Reason, ct));

    // ==================== B5-02 报工与撤销冲回 ====================

    [HttpGet("reports")]
    [Permission(MesExecutionPermissions.ReportSelect)]
    public async Task<ApiResult<PagedResult<MesReportDto>>> GetReports(
        [FromQuery] MesReportQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetReportsAsync(query, ct));

    [HttpGet("reports/{id:long}")]
    [Permission(MesExecutionPermissions.ReportSelect)]
    public async Task<ApiResult<MesReportDto>> GetReportById(long id, CancellationToken ct)
        => ApiResult.Ok(await reportService.GetReportByIdAsync(id, ct));

    [HttpPost("reports/start")]
    [Permission(MesExecutionPermissions.ReportCreate)]
    [OpLog("工序开工报工", "生产执行")]
    public async Task<ApiResult<MesReportDto>> StartOperation(
        [FromBody] StartOperationRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.StartOperationAsync(request, ct));

    [HttpPost("reports/complete")]
    [Permission(MesExecutionPermissions.ReportCreate)]
    [OpLog("工序完工报工", "生产执行")]
    public async Task<ApiResult<MesReportDto>> CompleteReport(
        [FromBody] CompleteReportRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.CompleteReportAsync(request, ct));

    [HttpPost("reports/{id:long}/reverse")]
    [Permission(MesExecutionPermissions.ReportReverse)]
    [OpLog("撤销冲回报工", "生产执行")]
    public async Task<ApiResult<MesReportDto>> ReverseReport(
        long id,
        [FromBody] ReverseReportRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.ReverseReportAsync(id, request, ct));

    // ==================== B5-04 生产看板与异常任务 ====================

    [HttpGet("board/overview")]
    [Permission(MesExecutionPermissions.BoardSelect)]
    public async Task<ApiResult<MesBoardOverviewDto>> GetBoardOverview(
        [FromQuery] MesBoardOverviewQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await boardService.GetOverviewAsync(query, ct));

    [HttpPost("board/exceptions")]
    [Permission(MesExecutionPermissions.BoardSelect)]
    [OpLog("提报生产异常", "生产看板")]
    public async Task<ApiResult<TaskDto>> ReportException(
        [FromBody] ReportMesExceptionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await boardService.ReportExceptionAsync(request, ct));
}
