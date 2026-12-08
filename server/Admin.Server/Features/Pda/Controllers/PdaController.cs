using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Pda.Dtos;
using Admin.Server.Features.Pda.Services;
using Admin.Server.Features.Warehouse.Picking.Dtos;
using Admin.Server.Features.Warehouse.Picking.Entities;
using Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;
using Admin.Server.Features.Warehouse.PutawayReplenish.Entities;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Pda.Controllers;

/// <summary>
/// WP12 PDA 移动终端薄层 API 控制器（Spec §13）。
/// 全部写入接口强制校验 <c>Idempotency-Key</c> 请求头并委派至领域服务。
/// </summary>
[ApiController]
[Route("api/v1/pda")]
public sealed class PdaController(
    PdaAppService pdaAppService,
    PdaIdempotencyService idempotencyService) : ControllerBase
{
    [HttpGet("bootstrap")]
    public async Task<ApiResult<PdaBootstrapDto>> Bootstrap(CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetBootstrapAsync(ct));

    [HttpGet("requests/{key}")]
    public async Task<ApiResult<PdaRequestStatusDto>> GetRequestStatus(string key, CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetRequestStatusAsync(Uri.UnescapeDataString(key), ct));

    [HttpGet("scan/{value}")]
    public async Task<ApiResult<PdaScanCheckResultDto>> ScanGet(string value, CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.ScanAsync(new PdaScanRequest
        {
            Value = Uri.UnescapeDataString(value),
            Scene = "query"
        }, ct));

    [HttpPost("scan")]
    public async Task<ApiResult<PdaScanCheckResultDto>> ScanPost(
        [FromBody] PdaScanRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.ScanAsync(request, ct));

    [HttpGet("documents/{docType}/todos")]
    public async Task<ApiResult<PagedResult<PdaTodoDocDto>>> GetDocumentTodos(
        string docType,
        [FromQuery] string? keyword = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool includePull = true,
        [FromQuery] string? mode = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.GetTodosAsync(docType, keyword, page, pageSize, includePull, mode, ct));

    [HttpGet("documents/{docType}/{id:long}")]
    public async Task<ApiResult<PdaDocumentDetailDto>> GetDocumentDetail(
        string docType,
        long id,
        CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetDocumentDetailAsync(docType, id, ct));

    [HttpPost("documents/{docType}/submit")]
    [OpLog("PDA单据提交", "PDA作业")]
    public async Task<ApiResult<PdaCommandResponseDto<DocumentCommandResult>>> SubmitDocument(
        string docType,
        [FromBody] PdaDocumentSubmitRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var result = await pdaAppService.SubmitDocumentAsync(docType, request, key, Response, ct);
        return ApiResult.Ok(result, result.Message ?? "ok");
    }

    [HttpPost("documents/{docType}/{id:long}/actions/{actionCode}")]
    [OpLog("PDA单据动作执行", "PDA作业")]
    public async Task<ApiResult<PdaCommandResponseDto<DocumentCommandResult>>> ExecuteDocumentAction(
        string docType,
        long id,
        string actionCode,
        [FromBody] PdaDocumentActionRequest? request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.ExecuteDocumentActionAsync(docType, id, actionCode, request, key, Response, ct));
    }

    [HttpPost("documents/pur_iqc/{id:long}/inspect")]
    [OpLog("PDA来料检验提交", "PDA质检")]
    public async Task<ApiResult<PdaCommandResponseDto<DocumentCommandResult>>> InspectIqc(
        long id,
        [FromBody] PdaIqcInspectRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.InspectIqcAsync(id, request, key, Response, ct));
    }

    [HttpPost("stocktake/{planId:long}/count")]
    [OpLog("PDA盘点录入提交", "PDA作业")]
    public async Task<ApiResult<PdaCommandResponseDto<DocumentCommandResult>>> SubmitStocktakeCount(
        long planId,
        [FromBody] PdaStocktakeCountRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var result = await pdaAppService.SubmitStocktakeCountAsync(planId, request, key, Response, ct);
        return ApiResult.Ok(result, result.Message ?? "ok");
    }

    [HttpPost("stocktake/diffs/{diffId:long}/audit")]
    [Permission("lc:stk_diff:audit")]
    [OpLog("PDA盘点差异单审核", "PDA作业")]
    public async Task<ApiResult<PdaCommandResponseDto<DocumentCommandResult>>> AuditStocktakeDiff(
        long diffId,
        [FromBody] PdaAuditStocktakeDiffRequest? request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        var result = await pdaAppService.AuditStocktakeDiffAsync(diffId, request, key, Response, ct);
        return ApiResult.Ok(result, result.Message ?? "ok");
    }

    [HttpPost("barcodes/generate")]
    [Permission("barcode:generate:create")]
    [OpLog("PDA生成条码", "PDA条码")]
    public async Task<ApiResult<PdaCommandResponseDto<BarcodeGenerateResultDto>>> GenerateBarcodes(
        [FromBody] BarcodeGenerateRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.GenerateBarcodesAsync(request, key, Response, ct));
    }

    [HttpPost("barcodes/bind-in-stock")]
    [Permission("barcode:barcode:create")]
    [OpLog("PDA在库补码绑定", "PDA条码")]
    public async Task<ApiResult<PdaCommandResponseDto<BarcodeGenerateResultDto>>> BindInStockBarcodes(
        [FromBody] PdaBindInStockBarcodeRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.BindInStockBarcodesAsync(request, key, Response, ct));
    }

    [HttpPost("barcodes/{code}/reprint")]
    [Permission("barcode:barcode:other")]
    [OpLog("PDA补打条码", "PDA条码")]
    public async Task<ApiResult<PdaCommandResponseDto<BarcodeOperationResultDto>>> ReprintBarcode(
        string code,
        [FromBody] BarcodeReprintRequest? request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.ReprintBarcodeAsync(code, request, key, Response, ct));
    }

    [HttpPost("barcodes/{code}/split")]
    [Permission("lc:barcode:action:split")]
    [OpLog("PDA拆分条码", "PDA条码")]
    public async Task<ApiResult<PdaCommandResponseDto<BarcodeOperationResultDto>>> SplitBarcode(
        string code,
        [FromBody] BarcodeSplitRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.SplitBarcodeAsync(code, request, key, Response, ct));
    }

    [HttpPost("barcodes/{code}/merge")]
    [Permission("lc:barcode:action:merge")]
    [OpLog("PDA合并条码", "PDA条码")]
    public async Task<ApiResult<PdaCommandResponseDto<BarcodeOperationResultDto>>> MergeBarcodes(
        string code,
        [FromBody] BarcodeMergeRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.MergeBarcodesAsync(code, request, key, Response, ct));
    }

    [HttpPost("containers/{code}/pack")]
    [Permission("barcode:container:update")]
    [OpLog("PDA容器装箱", "PDA容器")]
    public async Task<ApiResult<PdaCommandResponseDto<ContainerDetailDto>>> PackContainer(
        string code,
        [FromBody] ContainerPackRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.PackContainerAsync(code, request, key, Response, ct));
    }

    [HttpPost("containers/{code}/unpack")]
    [Permission("barcode:container:update")]
    [OpLog("PDA容器拆箱", "PDA容器")]
    public async Task<ApiResult<PdaCommandResponseDto<ContainerDetailDto>>> UnpackContainer(
        string code,
        [FromBody] ContainerUnpackRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.UnpackContainerAsync(code, request, key, Response, ct));
    }

    [HttpPost("containers/{code}/transfer")]
    [Permission("barcode:container:update")]
    [OpLog("PDA容器转箱", "PDA容器")]
    public async Task<ApiResult<PdaCommandResponseDto<ContainerTransferResultDto>>> TransferContainer(
        string code,
        [FromBody] ContainerTransferRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.TransferContainerAsync(code, request, key, Response, ct));
    }

    [HttpGet("inventory/balances")]
    [Permission("inv:balance:select")]
    public async Task<ApiResult<PagedResult<InvBalanceDto>>> GetInventoryBalances(
        [FromQuery] InventoryBalancePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetInventoryBalancesAsync(query, ct));

    [HttpGet("inventory/available-lots")]
    public async Task<ApiResult<List<PdaAvailableLotDto>>> GetAvailableLots(
        [FromQuery] long? materialId = null,
        [FromQuery] long? warehouseId = null,
        [FromQuery] string? keyword = null,
        [FromQuery] string? sourceDocType = null,
        [FromQuery] long? sourceDocId = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.GetAvailableLotsAsync(materialId ?? 0, warehouseId, keyword, sourceDocType, sourceDocId, ct));

    [HttpGet("barcodes/{code}")]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<BarcodeDetailDto>> GetBarcodeDetail(string code, CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetBarcodeDetailAsync(code, ct));

    [HttpGet("containers/{code}")]
    [Permission("barcode:barcode:select")]
    public async Task<ApiResult<ContainerDetailDto>> GetContainerDetail(string code, CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetContainerDetailAsync(code, ct));

    [HttpGet("lookup/warehouses")]
    public async Task<ApiResult<IReadOnlyList<PdaWarehouseOptionDto>>> LookupWarehouses(
        [FromQuery] string? keyword = null,
        [FromQuery] string? type = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.LookupWarehousesAsync(keyword, type, ct));

    [HttpGet("lookup/locations")]
    public async Task<ApiResult<IReadOnlyList<PdaLocationOptionDto>>> LookupLocations(
        [FromQuery] long? warehouseId = null,
        [FromQuery] string? keyword = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.LookupLocationsAsync(warehouseId, keyword, ct));

    [HttpGet("lookup/materials")]
    public async Task<ApiResult<IReadOnlyList<PdaMaterialOptionDto>>> LookupMaterials(
        [FromQuery] string? keyword = null,
        [FromQuery] string? controlType = null,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.LookupMaterialsAsync(keyword, controlType, ct));

    [HttpGet("picking/todos")]
    [Permission(PickingPermissions.PickSelect)]
    public async Task<ApiResult<PagedResult<PickListSummaryDto>>> GetPickingTodos(
        [FromQuery] string? mode = null,
        [FromQuery] long? warehouseId = null,
        [FromQuery] string? keyword = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.GetPickingTodosAsync(mode, warehouseId, keyword, page, pageSize, ct));

    [HttpGet("picking/{id:long}")]
    [Permission(PickingPermissions.PickSelect)]
    public async Task<ApiResult<PickListDetailDto>> GetPickingDetail(long id, CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.GetPickingDetailAsync(id, ct));

    [HttpPost("picking/{id:long}/pick-line")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("PDA拣货确认", "PDA拣货")]
    public async Task<ApiResult<PdaCommandResponseDto<PickListDetailDto>>> PickLine(
        long id,
        [FromBody] PdaPickLineRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.PickLineAsync(id, request, key, Response, ct));
    }

    [HttpPost("picking/{id:long}/shortage")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("PDA拣货缺货上报", "PDA拣货")]
    public async Task<ApiResult<PdaCommandResponseDto<PickListDetailDto>>> ReportPickShortage(
        long id,
        [FromBody] PdaPickShortageRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.ReportPickShortageAsync(id, request, key, Response, ct));
    }

    [HttpPost("picking/{id:long}/pack")]
    [Permission(PickingPermissions.PickUpdate)]
    [OpLog("PDA复核打包", "PDA拣货")]
    public async Task<ApiResult<PdaCommandResponseDto<PickListDetailDto>>> PackPickList(
        long id,
        [FromBody] PdaPickPackRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.PackPickListAsync(id, request, key, Response, ct));
    }

    [HttpPost("putaway/recommend")]
    [Permission(PutawayReplenishPermissions.PutawaySelect)]
    public async Task<ApiResult<PutawayRecommendResultDto>> RecommendPutaway(
        [FromBody] PdaPutawayRecommendRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await pdaAppService.RecommendPutawayAsync(request, ct));

    [HttpPost("putaway/confirm")]
    [Permission(PutawayReplenishPermissions.PutawayUpdate)]
    [OpLog("PDA确认上架", "PDA上架")]
    public async Task<ApiResult<PdaCommandResponseDto<ConfirmPutawayResultDto>>> ConfirmPutaway(
        [FromBody] PdaPutawayConfirmRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.ConfirmPutawayAsync(request, key, Response, ct));
    }

    [HttpGet("replenishment/todos")]
    [Permission(PutawayReplenishPermissions.ReplenishSelect)]
    public async Task<ApiResult<PagedResult<ReplenishTaskDto>>> GetReplenishmentTodos(
        [FromQuery] long? warehouseId = null,
        [FromQuery] string? status = null,
        [FromQuery] string? keyword = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => ApiResult.Ok(await pdaAppService.GetReplenishmentTodosAsync(warehouseId, status, keyword, page, pageSize, ct));

    [HttpPost("replenishment/{id:long}/execute")]
    [Permission(PutawayReplenishPermissions.ReplenishUpdate)]
    [OpLog("PDA执行补货移库", "PDA补货")]
    public async Task<ApiResult<PdaCommandResponseDto<ReplenishTaskDto>>> ExecuteReplenishmentTask(
        long id,
        [FromBody] PdaReplenishExecuteRequest request,
        CancellationToken ct)
    {
        var key = idempotencyService.RequireIdempotencyKey(Request);
        return ApiResult.Ok(await pdaAppService.ExecuteReplenishmentTaskAsync(id, request, key, Response, ct));
    }
}
