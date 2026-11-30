using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Barcode.Controllers;

[ApiController]
[Route("api/v1/containers")]
public sealed class ContainersController(IContainerService containerService) : ControllerBase
{
    [HttpGet]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<PagedResult<BcContainerDto>>> GetPage(
        [FromQuery] ContainerPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await containerService.GetContainersAsync(query, ct));

    [HttpGet("{code}")]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<ContainerDetailDto>> GetDetail(string code, CancellationToken ct)
        => ApiResult.Ok(await containerService.GetDetailAsync(Uri.UnescapeDataString(code), ct));

    [HttpPost("generate")]
    [Permission("barcode:container:update")]
    [OpLog("批量生成容器码", "条码中心")]
    public async Task<ApiResult<IReadOnlyList<BcContainerDto>>> Generate(
        [FromBody] ContainerGenerateRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await containerService.GenerateAsync(request, ct));

    [HttpPost("{code}/pack")]
    [Permission("barcode:container:update")]
    [OpLog("容器装箱", "条码中心")]
    public async Task<ApiResult<ContainerDetailDto>> Pack(
        string code,
        [FromBody] ContainerPackRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await containerService.PackAsync(Uri.UnescapeDataString(code), request, ct));
    }

    [HttpPost("{code}/unpack")]
    [Permission("barcode:container:update")]
    [OpLog("容器拆箱", "条码中心")]
    public async Task<ApiResult<ContainerDetailDto>> Unpack(
        string code,
        [FromBody] ContainerUnpackRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await containerService.UnpackAsync(Uri.UnescapeDataString(code), request, ct));
    }

    [HttpPost("{code}/transfer")]
    [Permission("barcode:container:update")]
    [OpLog("容器转箱", "条码中心")]
    public async Task<ApiResult<ContainerTransferResultDto>> Transfer(
        string code,
        [FromBody] ContainerTransferRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await containerService.TransferAsync(Uri.UnescapeDataString(code), request, ct));
    }
}
