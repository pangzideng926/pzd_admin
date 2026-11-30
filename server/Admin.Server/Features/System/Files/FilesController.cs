using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Files;

[ApiController]
[Route("api/v1/files")]
public sealed class FilesController(IFileService fileService) : ControllerBase
{
    [HttpPost("upload")]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = 128 * 1024 * 1024)]
    [OpLog("上传文件", "文件中心")]
    public async Task<ApiResult<FileDto>> Upload(IFormFile? file, CancellationToken ct)
        => ApiResult.Ok(await fileService.UploadAsync(file, ct));

    [HttpPost("bind")]
    [OpLog("绑定文件", "文件中心")]
    public async Task<ApiResult<List<FileBindDto>>> Bind([FromBody] FileBindRequest request, CancellationToken ct)
        => ApiResult.Ok(await fileService.BindAsync(request, ct));

    [HttpGet("by-biz")]
    public async Task<ApiResult<List<FileDto>>> GetByBiz(
        [FromQuery] string bizType,
        [FromQuery] long bizId,
        [FromQuery] string? fieldCode,
        CancellationToken ct)
        => ApiResult.Ok(await fileService.GetByBizAsync(bizType, bizId, fieldCode, ct));

    [HttpGet("{id:long}/download")]
    public async Task<IActionResult> Download(long id, CancellationToken ct)
    {
        var result = await fileService.DownloadAsync(id, ct);
        return File(result.Content, result.ContentType, result.FileName);
    }

    [HttpDelete("{id:long}")]
    [OpLog("删除文件", "文件中心")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await fileService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
