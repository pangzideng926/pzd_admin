using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Entities;
using Admin.Server.Features.Mes.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Controllers;

/// <summary>
/// MES 工作中心主数据与简化班次日历接口（全部接口受租户 MES 开关保护）。
/// </summary>
[ApiController]
[Route("api/v1/mes")]
public sealed class MesWorkCentersController(IMesWorkCenterService service) : ControllerBase
{
    // ==================== 工作中心 ====================

    [HttpGet("work-centers")]
    [Permission(MesPermissions.WorkCenterSelect)]
    public async Task<ApiResult<PagedResult<WorkCenterDto>>> GetWorkCenters(
        [FromQuery] WorkCenterQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await service.GetWorkCentersAsync(query, ct));

    [HttpGet("work-centers/options")]
    [Permission(MesPermissions.WorkCenterSelect)]
    public async Task<ApiResult<IReadOnlyList<WorkCenterOptionDto>>> GetWorkCenterOptions(CancellationToken ct)
        => ApiResult.Ok(await service.GetWorkCenterOptionsAsync(ct));

    [HttpGet("work-centers/{id:long}")]
    [Permission(MesPermissions.WorkCenterSelect)]
    public async Task<ApiResult<WorkCenterDto>> GetWorkCenterById(long id, CancellationToken ct)
        => ApiResult.Ok(await service.GetWorkCenterByIdAsync(id, ct));

    [HttpPost("work-centers")]
    [Permission(MesPermissions.WorkCenterCreate)]
    [OpLog("新增工作中心", "生产制造")]
    public async Task<ApiResult<WorkCenterDto>> CreateWorkCenter(
        [FromBody] SaveWorkCenterRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.CreateWorkCenterAsync(request, ct));

    [HttpPut("work-centers/{id:long}")]
    [Permission(MesPermissions.WorkCenterUpdate)]
    [OpLog("编辑工作中心", "生产制造")]
    public async Task<ApiResult<WorkCenterDto>> UpdateWorkCenter(
        long id,
        [FromBody] SaveWorkCenterRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.UpdateWorkCenterAsync(id, request, ct));

    [HttpDelete("work-centers/{id:long}")]
    [Permission(MesPermissions.WorkCenterDelete)]
    [OpLog("删除工作中心", "生产制造")]
    public async Task<ApiResult> DeleteWorkCenter(long id, CancellationToken ct)
    {
        await service.DeleteWorkCenterAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpGet("work-centers/{id:long}/operations")]
    [Permission(MesPermissions.WorkCenterSelect)]
    public async Task<ApiResult<IReadOnlyList<WorkCenterOperationDto>>> GetWorkCenterOperations(
        long id,
        CancellationToken ct)
        => ApiResult.Ok(await service.GetWorkCenterOperationsAsync(id, ct));

    [HttpPut("work-centers/{id:long}/operations")]
    [Permission(MesPermissions.WorkCenterUpdate)]
    [OpLog("设置工作中心工序", "生产制造")]
    public async Task<ApiResult<IReadOnlyList<WorkCenterOperationDto>>> SetWorkCenterOperations(
        long id,
        [FromBody] SetWorkCenterOperationsRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.SetWorkCenterOperationsAsync(id, request, ct));

    [HttpPost("work-centers/{id:long}/operations")]
    [Permission(MesPermissions.WorkCenterUpdate)]
    [OpLog("绑定工作中心工序", "生产制造")]
    public async Task<ApiResult<IReadOnlyList<WorkCenterOperationDto>>> BindWorkCenterOperation(
        long id,
        [FromBody] WorkCenterOperationBindItem item,
        CancellationToken ct)
        => ApiResult.Ok(await service.BindWorkCenterOperationAsync(id, item, ct));

    [HttpDelete("work-centers/{id:long}/operations/{operationId:long}")]
    [Permission(MesPermissions.WorkCenterUpdate)]
    [OpLog("解绑工作中心工序", "生产制造")]
    public async Task<ApiResult<IReadOnlyList<WorkCenterOperationDto>>> UnbindWorkCenterOperation(
        long id,
        long operationId,
        CancellationToken ct)
        => ApiResult.Ok(await service.UnbindWorkCenterOperationAsync(id, operationId, ct));

    // ==================== 班次日历 ====================

    [HttpGet("shifts")]
    [Permission(MesPermissions.ShiftSelect)]
    public async Task<ApiResult<PagedResult<ShiftCalendarDto>>> GetShifts(
        [FromQuery] ShiftCalendarQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await service.GetShiftsAsync(query, ct));

    [HttpGet("shifts/{id:long}")]
    [Permission(MesPermissions.ShiftSelect)]
    public async Task<ApiResult<ShiftCalendarDto>> GetShiftById(long id, CancellationToken ct)
        => ApiResult.Ok(await service.GetShiftByIdAsync(id, ct));

    [HttpPost("shifts")]
    [Permission(MesPermissions.ShiftCreate)]
    [OpLog("新增班次日历", "生产制造")]
    public async Task<ApiResult<ShiftCalendarDto>> CreateShift(
        [FromBody] SaveShiftCalendarRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.CreateShiftAsync(request, ct));

    [HttpPut("shifts/{id:long}")]
    [Permission(MesPermissions.ShiftUpdate)]
    [OpLog("编辑班次日历", "生产制造")]
    public async Task<ApiResult<ShiftCalendarDto>> UpdateShift(
        long id,
        [FromBody] SaveShiftCalendarRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await service.UpdateShiftAsync(id, request, ct));

    [HttpDelete("shifts/{id:long}")]
    [Permission(MesPermissions.ShiftDelete)]
    [OpLog("删除班次日历", "生产制造")]
    public async Task<ApiResult> DeleteShift(long id, CancellationToken ct)
    {
        await service.DeleteShiftAsync(id, ct);
        return ApiResult.Ok();
    }
}
