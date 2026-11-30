using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码通用导入控制器（路由前缀 <c>/api/v1/lc</c>）。
/// </summary>
[ApiController]
[Route("api/v1/lc")]
public sealed class LowCodeImportController(ILowCodeImportService importService) : ControllerBase
{
    /// <summary>下载当前页面的 Excel (.xlsx) 导入模板。</summary>
    [HttpGet("{code}/import/template")]
    public async Task<IActionResult> DownloadTemplate(string code, CancellationToken ct)
    {
        var (content, fileName, contentType) = await importService.GetTemplateAsync(code, ct);
        return File(content, contentType, fileName);
    }

    /// <summary>上传 Excel/CSV 文件并解析列名、样本行与自动字段映射建议。</summary>
    [HttpPost("{code}/import/preview")]
    [Consumes("multipart/form-data")]
    public async Task<ApiResult<ImportPreviewResponse>> Preview(
        string code,
        [FromForm] ImportPreviewFormRequest form,
        CancellationToken ct)
        => ApiResult.Ok(await importService.PreviewAsync(code, form.File, ct));

    /// <summary>执行通用数据导入（支持部分成功与整批回滚、主从分组与反向标签映射）。</summary>
    [HttpPost("{code}/import/execute")]
    [Consumes("multipart/form-data")]
    [OpLog("导入单据", "低代码运行时")]
    public async Task<ApiResult<ImportExecuteResult>> Execute(
        string code,
        [FromForm] ImportExecuteFormRequest form,
        CancellationToken ct)
        => ApiResult.Ok(await importService.ExecuteAsync(code, form.File, form.Options, ct));

    /// <summary>获取当前页面的全部导入字段映射方案。</summary>
    [HttpGet("{code}/import/mappings")]
    public async Task<ApiResult<List<ImportMappingDto>>> GetMappings(string code, CancellationToken ct)
        => ApiResult.Ok(await importService.GetMappingsAsync(code, ct));

    /// <summary>新增导入字段映射方案。</summary>
    [HttpPost("{code}/import/mappings")]
    public async Task<ApiResult<ImportMappingDto>> CreateMapping(
        string code,
        [FromBody] SaveImportMappingRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await importService.CreateMappingAsync(code, request, ct));

    /// <summary>更新导入字段映射方案。</summary>
    [HttpPut("{code}/import/mappings/{id:long}")]
    public async Task<ApiResult<ImportMappingDto>> UpdateMapping(
        string code,
        long id,
        [FromBody] SaveImportMappingRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await importService.UpdateMappingAsync(code, id, request, ct));

    /// <summary>删除导入字段映射方案。</summary>
    [HttpDelete("{code}/import/mappings/{id:long}")]
    public async Task<ApiResult> DeleteMapping(string code, long id, CancellationToken ct)
    {
        await importService.DeleteMappingAsync(code, id, ct);
        return ApiResult.Ok();
    }

    /// <summary>分页查询当前页面的历史导入记录。</summary>
    [HttpGet("{code}/import/logs")]
    public async Task<ApiResult<PagedResult<ImportLogListItemDto>>> GetLogs(
        string code,
        [FromQuery] ImportLogQueryRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await importService.GetLogsAsync(code, request, ct));

    /// <summary>获取单条导入记录详情及失败明细。</summary>
    [HttpGet("{code}/import/logs/{id:long}")]
    public async Task<ApiResult<ImportLogDetailDto>> GetLogById(
        string code,
        long id,
        CancellationToken ct)
        => ApiResult.Ok(await importService.GetLogByIdAsync(code, id, ct));

    /// <summary>下载指定导入记录的失败行明细 Excel。</summary>
    [HttpGet("{code}/import/logs/{id:long}/errors-excel")]
    public async Task<IActionResult> DownloadErrorExcel(
        string code,
        long id,
        CancellationToken ct)
    {
        var (content, fileName, contentType) = await importService.ExportErrorExcelAsync(code, id, ct);
        return File(content, contentType, fileName);
    }
}
