using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.WorkOrders.Entities;
using Admin.Server.Features.Mes.WorkOrders.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.WorkOrders.Controllers;

/// <summary>
/// MES 生产工单与齐套检查接口（全部接口受租户 MES 开关 <c>enable_mes</c> 门禁保护）。
/// </summary>
[ApiController]
[Route("api/v1/mes/work-orders")]
public sealed class MesWorkOrdersController(IMesWorkOrderService service) : ControllerBase
{
    [HttpGet]
    [Permission(MesWorkOrderPermissions.Select)]
    public async Task<ApiResult<PagedResult<WorkOrderListItemDto>>> GetWorkOrders(
        [FromQuery] WorkOrderQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await service.GetWorkOrdersAsync(query, ct));

    [HttpGet("sales-order-candidates")]
    [Permission(MesWorkOrderPermissions.Select)]
    public async Task<ApiResult<IReadOnlyList<SalesOrderPushCandidateDto>>> GetSalesOrderCandidates(
        [FromQuery] string? keyword,
        CancellationToken ct)
        => ApiResult.Ok(await service.GetSalesOrderCandidatesAsync(keyword, ct));

    [HttpGet("{id:long}")]
    [Permission(MesWorkOrderPermissions.Select)]
    public async Task<ApiResult<WorkOrderDetailDto>> GetWorkOrderById(long id, CancellationToken ct)
        => ApiResult.Ok(await service.GetWorkOrderByIdAsync(id, ct));

    [HttpPost]
    [Permission(MesWorkOrderPermissions.Create)]
    [OpLog("创建生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> CreateWorkOrder(
        [FromBody] CreateWorkOrderRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.CreateWorkOrderAsync(request, ct));

    [HttpPost("from-sales-order")]
    [Permission(MesWorkOrderPermissions.Create)]
    [OpLog("销售订单下推生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> CreateFromSalesOrder(
        [FromBody] CreateWorkOrderFromSalesOrderRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.CreateFromSalesOrderAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission(MesWorkOrderPermissions.Update)]
    [OpLog("编辑生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> UpdateWorkOrder(
        long id,
        [FromBody] UpdateWorkOrderRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.UpdateWorkOrderAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission(MesWorkOrderPermissions.Delete)]
    [OpLog("删除生产工单", "生产制造")]
    public async Task<ApiResult> DeleteWorkOrder(long id, CancellationToken ct)
    {
        await service.DeleteWorkOrderAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{id:long}/release")]
    [Permission(MesWorkOrderPermissions.Release)]
    [OpLog("下达生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> Release(long id, CancellationToken ct)
        => ApiResult.Ok(await service.ReleaseAsync(id, ct));

    [HttpPost("{id:long}/pause")]
    [Permission(MesWorkOrderPermissions.Update)]
    [OpLog("暂停生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> Pause(long id, CancellationToken ct)
        => ApiResult.Ok(await service.PauseAsync(id, ct));

    [HttpPost("{id:long}/resume")]
    [Permission(MesWorkOrderPermissions.Update)]
    [OpLog("恢复生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> Resume(long id, CancellationToken ct)
        => ApiResult.Ok(await service.ResumeAsync(id, ct));

    [HttpPost("{id:long}/close")]
    [Permission(MesWorkOrderPermissions.Close)]
    [OpLog("关闭生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> Close(long id, CancellationToken ct)
        => ApiResult.Ok(await service.CloseAsync(id, ct));

    /// <summary>重开已关闭的生产工单；权限复用关闭工单权限（mes:work_order:close），兼容存量角色授权。</summary>
    [HttpPost("{id:long}/reopen")]
    [Permission(MesWorkOrderPermissions.Close)]
    [OpLog("重开生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> Reopen(long id, CancellationToken ct)
        => ApiResult.Ok(await service.ReopenAsync(id, ct));

    [HttpPost("{id:long}/cancel")]
    [Permission(MesWorkOrderPermissions.Update)]
    [OpLog("取消生产工单", "生产制造")]
    public async Task<ApiResult<WorkOrderDetailDto>> Cancel(long id, CancellationToken ct)
        => ApiResult.Ok(await service.CancelAsync(id, ct));

    [HttpGet("{id:long}/kit-check")]
    [Permission(MesWorkOrderPermissions.Select)]
    public async Task<ApiResult<WorkOrderKitCheckDto>> CheckKit(
        long id,
        [FromQuery] long? warehouseId,
        CancellationToken ct)
        => ApiResult.Ok(await service.CheckKitAsync(id, warehouseId, ct));
}
