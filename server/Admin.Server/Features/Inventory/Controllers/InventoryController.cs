using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Inventory.Dtos;
using Admin.Server.Features.Inventory.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Inventory.Controllers;

/// <summary>
/// 库存中心 API 控制器（Spec §11.10）：
/// 仅提供只读查询、手动加解锁（经过账内核）、一致性核对触发、FIFO 推荐与越序导出、以及正反向追溯。
/// 严禁暴露直接修改 <c>inv_balance.on_hand</c> 的写入接口。
/// </summary>
[ApiController]
[Route("api/v1/inventory")]
public sealed class InventoryController(
    IInventoryQueryService queryService,
    IFifoService fifoService,
    IInventoryConsistencyService consistencyService,
    IInventoryReservationService reservationService) : ControllerBase
{
    [HttpGet("balances")]
    [Permission("inv:balance:select")]
    public async Task<ApiResult<PagedResult<InvBalanceDto>>> GetBalances(
        [FromQuery] InventoryBalancePageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.GetBalancesAsync(query, ct));

    [HttpGet("balances/{id:long}/drilldown")]
    [Permission("inv:balance:select")]
    public async Task<ApiResult<InvBalanceDrilldownDto>> GetBalanceDrilldown(
        long id,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.GetBalanceDrilldownAsync(id, ct));

    [HttpGet("ledger")]
    [Permission("inv:ledger:select")]
    public async Task<ApiResult<PagedResult<InvLedgerDto>>> GetLedger(
        [FromQuery] InventoryLedgerPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.GetLedgerAsync(query, ct));

    [HttpGet("locks")]
    [Permission("inv:lock:select")]
    public async Task<ApiResult<PagedResult<InvLockDto>>> GetLocks(
        [FromQuery] InventoryLockPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.GetLocksAsync(query, ct));

    [HttpPost("locks")]
    [Permission("inv:lock:update")]
    [OpLog("手动加锁库存", "库存中心")]
    public async Task<ApiResult<InvLockDto>> CreateLock(
        [FromBody] CreateInventoryLockRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await queryService.CreateManualLockAsync(request, ct));
    }

    [HttpPost("locks/{id:long}/unlock")]
    [Permission("inv:lock:update")]
    [OpLog("手动解锁库存", "库存中心")]
    public async Task<ApiResult<InvLockDto>> Unlock(
        long id,
        [FromBody] UnlockInventoryRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey)
            && Request.Headers.TryGetValue("Idempotency-Key", out var headerKey))
        {
            request.IdempotencyKey = headerKey.ToString();
        }

        return ApiResult.Ok(await queryService.UnlockAsync(id, request, ct));
    }

    [HttpGet("fifo/recommend")]
    [Permission("inv:balance:select")]
    public async Task<ApiResult<FifoRecommendResultDto>> GetFifoRecommend(
        [FromQuery] FifoRecommendQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await fifoService.RecommendAsync(query, ct));

    [HttpGet("fifo/violations")]
    [Permission("inv:fifo:select")]
    public async Task<ApiResult<PagedResult<InvFifoViolationDto>>> GetFifoViolations(
        [FromQuery] InventoryFifoViolationPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.GetFifoViolationsAsync(query, ct));

    [HttpGet("fifo/violations/export")]
    [Permission("inv:fifo:export")]
    [OpLog("导出FIFO越序记录", "库存中心")]
    public async Task<IActionResult> ExportFifoViolations(
        [FromQuery] InventoryFifoViolationPageQuery query,
        CancellationToken ct)
    {
        var (content, fileName) = await queryService.ExportFifoViolationsAsync(query, ct);
        return File(
            content,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    [HttpGet("checks")]
    [Permission("inv:check:select")]
    public async Task<ApiResult<PagedResult<InvCheckResultDto>>> GetChecks(
        [FromQuery] InventoryCheckPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.GetCheckResultsAsync(query, ct));

    [HttpPost("checks/run")]
    [Permission("inv:check:other")]
    [OpLog("手动执行库存一致性核对", "库存中心")]
    public async Task<ApiResult<InvCheckRunSummaryDto>> RunChecks(CancellationToken ct)
        => ApiResult.Ok(await consistencyService.RunCheckAsync(ct));

    [HttpGet("trace")]
    [Permission("inv:trace:select")]
    public async Task<ApiResult<InvTraceResultDto>> Trace(
        [FromQuery] InventoryTraceQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await queryService.TraceAsync(query, ct));

    [HttpGet("reservations")]
    [Permission("inv:balance:select")]
    public async Task<ApiResult<PagedResult<InvReservationDto>>> GetReservations(
        [FromQuery] InventoryReservationPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await reservationService.GetPageAsync(query, ct));

    [HttpPost("reservations/{id:long}/release")]
    [Permission("inv:lock:update")]
    [OpLog("手动释放库存预留", "库存中心")]
    public async Task<ApiResult<InvReservationDto>> ReleaseReservation(
        long id,
        [FromBody] ReleaseInventoryReservationRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await reservationService.ReleaseByIdAsync(id, request?.Qty, request?.Remark, ct));

    [HttpPost("reservations/expire")]
    [Permission("inv:lock:update")]
    [OpLog("清理过期库存预留", "库存中心")]
    public async Task<ApiResult<ExpireInventoryReservationsResultDto>> ExpireReservations(CancellationToken ct)
    {
        var count = await reservationService.ExpireOverdueAsync(null, ct);
        return ApiResult.Ok(new ExpireInventoryReservationsResultDto { ExpiredCount = count });
    }
}
