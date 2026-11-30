using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Barcode.Controllers;

[ApiController]
[Route("api/v1/barcodes")]
public sealed class BarcodesController(
    IBarcodeGenerationService generationService,
    IBarcodeOperationService operationService) : ControllerBase
{
    [HttpPost("generate")]
    [Permission("barcode:generate:create")]
    [OpLog("生成或预览条码", "条码中心")]
    public async Task<ApiResult<BarcodeGenerateResultDto>> Generate(
        [FromBody] BarcodeGenerateRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await generationService.GenerateOrPreviewAsync(request, ct));
    }

    [HttpGet("batches")]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<PagedResult<BcGenerateBatchDto>>> GetBatches(
        [FromQuery] BarcodeBatchPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await operationService.GetBatchesAsync(query, ct));

    [HttpGet]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<PagedResult<BcBarcodeDto>>> GetPage(
        [FromQuery] BarcodePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await operationService.GetBarcodesAsync(query, ct));

    [HttpGet("{code}")]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<BarcodeDetailDto>> GetDetail(string code, CancellationToken ct)
        => ApiResult.Ok(await operationService.GetDetailAsync(Uri.UnescapeDataString(code), ct));

    [HttpPost("print-record")]
    [Permission("barcode:barcode:other")]
    [OpLog("登记条码打印次数", "条码中心")]
    public async Task<ApiResult> RecordPrint(
        [FromBody] BarcodeBatchPrintRecordRequest request,
        CancellationToken ct)
    {
        await operationService.RecordPrintAsync(request, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{code}/actions/reprint")]
    [Permission("barcode:barcode:other")]
    [OpLog("补打条码", "条码中心")]
    public async Task<ApiResult<BarcodeOperationResultDto>> Reprint(
        string code,
        [FromBody] BarcodeReprintRequest? request,
        CancellationToken ct)
    {
        var req = request ?? new BarcodeReprintRequest();
        if (string.IsNullOrWhiteSpace(req.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            req.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await operationService.ReprintAsync(Uri.UnescapeDataString(code), req, ct));
    }

    [HttpPost("{code}/actions/void")]
    [Permission("lc:barcode:action:void")]
    [OpLog("作废条码", "条码中心")]
    public async Task<ApiResult<BarcodeOperationResultDto>> Void(
        string code,
        [FromBody] BarcodeVoidRequest? request,
        CancellationToken ct)
    {
        var req = request ?? new BarcodeVoidRequest();
        if (string.IsNullOrWhiteSpace(req.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            req.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await operationService.VoidAsync(Uri.UnescapeDataString(code), req, ct));
    }

    [HttpPost("{code}/actions/split")]
    [Permission("lc:barcode:action:split")]
    [OpLog("拆分条码", "条码中心")]
    public async Task<ApiResult<BarcodeOperationResultDto>> Split(
        string code,
        [FromBody] BarcodeSplitRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await operationService.SplitAsync(Uri.UnescapeDataString(code), request, ct));
    }

    [HttpPost("{code}/actions/merge")]
    [Permission("lc:barcode:action:merge")]
    [OpLog("合并条码", "条码中心")]
    public async Task<ApiResult<BarcodeOperationResultDto>> Merge(
        string code,
        [FromBody] BarcodeMergeRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await operationService.MergeAsync(Uri.UnescapeDataString(code), request, ct));
    }

    [HttpPost("{code}/actions/replace")]
    [Permission("lc:barcode:action:replace")]
    [OpLog("条码换码", "条码中心")]
    public async Task<ApiResult<BarcodeOperationResultDto>> Replace(
        string code,
        [FromBody] BarcodeReplaceRequest? request,
        CancellationToken ct)
    {
        var req = request ?? new BarcodeReplaceRequest();
        if (string.IsNullOrWhiteSpace(req.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            req.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await operationService.ReplaceAsync(Uri.UnescapeDataString(code), req, ct));
    }
}
