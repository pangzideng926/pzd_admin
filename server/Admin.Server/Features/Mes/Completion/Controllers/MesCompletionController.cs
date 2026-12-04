using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Completion.Entities;
using Admin.Server.Features.Mes.Completion.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Completion.Controllers;

/// <summary>
/// MES 完工入库单 API 控制器（全部受 <c>MesFeatureGuard</c> 租户 MES 开关保护）。
/// </summary>
[ApiController]
[Route("api/v1/mes/completions")]
public sealed class MesCompletionController(IMesCompletionService completionService) : ControllerBase
{
    [HttpGet]
    [Permission(MesCompletionPermissions.CompletionSelect)]
    public async Task<ApiResult<PagedResult<CompletionReceiptDto>>> GetReceipts(
        [FromQuery] CompletionReceiptQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await completionService.GetReceiptsAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission(MesCompletionPermissions.CompletionSelect)]
    public async Task<ApiResult<CompletionReceiptDto>> GetReceiptById(long id, CancellationToken ct)
        => ApiResult.Ok(await completionService.GetReceiptByIdAsync(id, ct));

    [HttpPost]
    [Permission(MesCompletionPermissions.CompletionCreate)]
    [OpLog("创建生产完工入库单", "生产制造")]
    public async Task<ApiResult<CompletionReceiptDto>> CreateReceipt(
        [FromBody] CreateCompletionReceiptRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await completionService.CreateReceiptAsync(request, ct));

    [HttpPost("create-and-audit")]
    [Permission(MesCompletionPermissions.CompletionCreate)]
    [Permission(MesCompletionPermissions.CompletionAudit)]
    [OpLog("创建并审核过账生产完工入库单", "生产制造")]
    public async Task<ApiResult<CompletionReceiptDto>> CreateAndAuditReceipt(
        [FromBody] CreateAndAuditCompletionReceiptRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await completionService.CreateAndAuditReceiptAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission(MesCompletionPermissions.CompletionUpdate)]
    [OpLog("编辑生产完工入库单", "生产制造")]
    public async Task<ApiResult<CompletionReceiptDto>> UpdateReceipt(
        long id,
        [FromBody] UpdateCompletionReceiptRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await completionService.UpdateReceiptAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission(MesCompletionPermissions.CompletionDelete)]
    [OpLog("删除生产完工入库单", "生产制造")]
    public async Task<ApiResult> DeleteReceipt(long id, CancellationToken ct)
    {
        await completionService.DeleteReceiptAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{id:long}/audit")]
    [Permission(MesCompletionPermissions.CompletionAudit)]
    [OpLog("审核过账生产完工入库单", "生产制造")]
    public async Task<ApiResult<CompletionReceiptDto>> AuditReceipt(
        long id,
        [FromBody] AuditCompletionReceiptRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await completionService.AuditReceiptAsync(id, request, ct));

    [HttpPost("{id:long}/unaudit")]
    [Permission(MesCompletionPermissions.CompletionUnaudit)]
    [OpLog("反审核回冲生产完工入库单", "生产制造")]
    public async Task<ApiResult<CompletionReceiptDto>> UnauditReceipt(long id, CancellationToken ct)
        => ApiResult.Ok(await completionService.UnauditReceiptAsync(id, ct));

    [HttpPost("{id:long}/cancel")]
    [Permission(MesCompletionPermissions.CompletionUpdate)]
    [OpLog("取消生产完工入库单", "生产制造")]
    public async Task<ApiResult<CompletionReceiptDto>> CancelReceipt(long id, CancellationToken ct)
        => ApiResult.Ok(await completionService.CancelReceiptAsync(id, ct));
}
