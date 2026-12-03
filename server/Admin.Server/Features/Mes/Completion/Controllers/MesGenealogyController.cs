using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Completion.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Completion.Controllers;

/// <summary>
/// MES 生产谱系正反向追溯、召回影响报告与受影响库存一键冻结接口（全部受 <c>MesFeatureGuard</c> 租户 MES 开关保护）。
/// </summary>
[ApiController]
[Route("api/v1/mes/genealogy")]
public sealed class MesGenealogyController(IMesGenealogyService genealogyService) : ControllerBase
{
    private const string ExcelMimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet("forward")]
    [Permission(MesCompletionPermissions.GenealogySelect)]
    public async Task<ApiResult<GenealogyForwardTraceResultDto>> ForwardTrace(
        [FromQuery] GenealogyTraceQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await genealogyService.ForwardTraceAsync(query, ct));

    [HttpGet("backward")]
    [Permission(MesCompletionPermissions.GenealogySelect)]
    public async Task<ApiResult<GenealogyBackwardTraceResultDto>> BackwardTrace(
        [FromQuery] GenealogyTraceQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await genealogyService.BackwardTraceAsync(query, ct));

    [HttpGet("recall-report")]
    [Permission(MesCompletionPermissions.GenealogySelect)]
    public async Task<ApiResult<RecallReportDto>> GetRecallReport(
        [FromQuery] GenealogyTraceQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await genealogyService.GetRecallReportAsync(query, ct));

    [HttpGet("recall-report/export")]
    [Permission(MesCompletionPermissions.GenealogyExport)]
    [OpLog("导出生产召回影响报告", "生产制造")]
    public async Task<IActionResult> ExportRecallReport(
        [FromQuery] GenealogyTraceQuery query,
        CancellationToken ct)
    {
        var (content, fileName) = await genealogyService.ExportRecallReportAsync(query, ct);
        return File(content, ExcelMimeType, fileName);
    }

    [HttpPost("recall-freeze")]
    [Permission(MesCompletionPermissions.GenealogyFreeze)]
    [OpLog("召回受影响库存一键冻结", "生产制造")]
    public async Task<ApiResult<RecallFreezeResultDto>> FreezeAffectedInventory(
        [FromBody] RecallFreezeRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await genealogyService.FreezeAffectedInventoryAsync(request, ct));
}
