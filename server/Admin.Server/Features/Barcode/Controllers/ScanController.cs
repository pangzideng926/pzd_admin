using Admin.Framework.Auth;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Barcode.Controllers;

[ApiController]
[Route("api/v1/scan")]
public sealed class ScanController(IScanResolverService scanResolverService) : ControllerBase
{
    [HttpGet("{value}")]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<ScanResolveResultDto>> Resolve(string value, CancellationToken ct)
        => ApiResult.Ok(await scanResolverService.ResolveAsync(Uri.UnescapeDataString(value), ct));
}
