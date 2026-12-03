using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Inventory.Reports;

/// <summary>
/// 库存统计报表 API 控制器（B2-04：库龄分析、呆滞库存、收发存汇总数量口径与导出）。
/// </summary>
[ApiController]
[Route("api/v1/inventory/reports")]
public sealed class InventoryReportsController(IInventoryReportService reportService) : ControllerBase
{
    private const string ExcelMimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet("aging")]
    [Permission("inv:report:select")]
    public async Task<ApiResult<InventoryAgingReportDto>> GetAging(
        [FromQuery] InventoryAgingReportQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetAgingReportAsync(query, ct));

    [HttpGet("aging/export")]
    [Permission("inv:report:export")]
    [OpLog("导出库龄分析报表", "库存报表")]
    public async Task<IActionResult> ExportAging(
        [FromQuery] InventoryAgingReportQuery query,
        CancellationToken ct)
    {
        var (content, fileName) = await reportService.ExportAgingReportAsync(query, ct);
        return File(content, ExcelMimeType, fileName);
    }

    [HttpGet("sluggish")]
    [Permission("inv:report:select")]
    public async Task<ApiResult<InventorySluggishReportDto>> GetSluggish(
        [FromQuery] InventorySluggishReportQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetSluggishReportAsync(query, ct));

    [HttpGet("sluggish/export")]
    [Permission("inv:report:export")]
    [OpLog("导出呆滞库存报表", "库存报表")]
    public async Task<IActionResult> ExportSluggish(
        [FromQuery] InventorySluggishReportQuery query,
        CancellationToken ct)
    {
        var (content, fileName) = await reportService.ExportSluggishReportAsync(query, ct);
        return File(content, ExcelMimeType, fileName);
    }

    [HttpGet("in-out-balance")]
    [Permission("inv:report:select")]
    public async Task<ApiResult<InventoryInOutBalanceReportDto>> GetInOutBalance(
        [FromQuery] InventoryInOutBalanceQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reportService.GetInOutBalanceReportAsync(query, ct));

    [HttpGet("in-out-balance/export")]
    [Permission("inv:report:export")]
    [OpLog("导出收发存汇总报表", "库存报表")]
    public async Task<IActionResult> ExportInOutBalance(
        [FromQuery] InventoryInOutBalanceQuery query,
        CancellationToken ct)
    {
        var (content, fileName) = await reportService.ExportInOutBalanceReportAsync(query, ct);
        return File(content, ExcelMimeType, fileName);
    }
}
