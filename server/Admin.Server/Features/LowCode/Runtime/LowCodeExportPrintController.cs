using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码运行时 CSV 导出、打印数据组装与列表汇总控制器（路由前缀 <c>/api/v1/lc</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc")]
public sealed class LowCodeExportPrintController(ILowCodeExportPrintService exportPrintService) : ControllerBase
{
    /// <summary>导出可见列数据（默认 UTF-8 BOM CSV，format=xlsx 时导出 Excel）。</summary>
    [HttpPost("{code}/export")]
    [OpLog("导出单据", "低代码运行时")]
    public async Task<IActionResult> Export(
        string code,
        [FromBody] RuntimeExportRequest? request,
        CancellationToken ct)
    {
        var (content, fileName, contentType) = await exportPrintService.ExportAsync(
            code,
            request ?? new RuntimeExportRequest(),
            ct);
        return File(content, contentType, fileName);
    }

    /// <summary>批量组装单据打印数据（主表平铺 + 明细数组，自动剔除 Hidden 字段）。</summary>
    [HttpPost("{code}/print-data")]
    public async Task<ApiResult<List<Dictionary<string, object?>>>> GetPrintData(
        string code,
        [FromBody] RuntimePrintDataRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await exportPrintService.GetPrintDataAsync(code, request, ct));

    /// <summary>计算列表汇总行数值（sum / avg / count，自动忽略 Hidden 字段）。</summary>
    [HttpPost("{code}/summary")]
    public async Task<ApiResult<Dictionary<string, decimal?>>> GetSummary(
        string code,
        [FromBody] RuntimeSummaryRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await exportPrintService.GetSummaryAsync(code, request ?? new RuntimeSummaryRequest(), ct));
}
