using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Mes.Equipment.Entities;
using Admin.Server.Features.Mes.Equipment.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Mes.Equipment.Controllers;

/// <summary>
/// S9 B9-01/B9-02/B9-04 设备台账、停机日志、点检保养与简版 OEE 控制器。
/// 全部接口受 <see cref="System.Tenants.MesFeatureGuard"/> 保护，租户关闭 MES 返回 403。
/// </summary>
[ApiController]
[Route("api/v1/mes/equipment")]
public sealed class MesEquipmentController(
    IMesEquipmentService equipmentService,
    IMesOeeService oeeService) : ControllerBase
{
    // ==================== B9-01 设备台账与工作中心绑定 ====================

    [HttpGet]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<PagedResult<MesEquipmentDto>>> GetEquipments(
        [FromQuery] EquipmentQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetEquipmentsAsync(query, ct));

    [HttpGet("options")]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<IReadOnlyList<EquipmentOptionDto>>> GetEquipmentOptions(CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetEquipmentOptionsAsync(ct));

    [HttpGet("{id:long}")]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<MesEquipmentDto>> GetEquipmentById(long id, CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetEquipmentByIdAsync(id, ct));

    [HttpPost]
    [Permission(MesEquipmentPermissions.EquipmentCreate)]
    [OpLog("新增设备台账", "设备管理")]
    public async Task<ApiResult<MesEquipmentDto>> CreateEquipment(
        [FromBody] SaveEquipmentRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.CreateEquipmentAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("编辑设备台账", "设备管理")]
    public async Task<ApiResult<MesEquipmentDto>> UpdateEquipment(
        long id,
        [FromBody] SaveEquipmentRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.UpdateEquipmentAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission(MesEquipmentPermissions.EquipmentDelete)]
    [OpLog("删除设备台账", "设备管理")]
    public async Task<ApiResult> DeleteEquipment(long id, CancellationToken ct)
    {
        await equipmentService.DeleteEquipmentAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("{id:long}/bind-work-center")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("绑定工作中心设备", "设备管理")]
    public async Task<ApiResult<MesEquipmentDto>> BindWorkCenter(
        long id,
        [FromBody] BindEquipmentWorkCenterRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.BindWorkCenterAsync(id, request?.WorkCenterId, ct));

    [HttpPost("{id:long}/unbind-work-center")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("解绑工作中心设备", "设备管理")]
    public async Task<ApiResult<MesEquipmentDto>> UnbindWorkCenter(long id, CancellationToken ct)
        => ApiResult.Ok(await equipmentService.BindWorkCenterAsync(id, null, ct));

    [HttpPost("{id:long}/status")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("变更设备状态", "设备管理")]
    public async Task<ApiResult<MesEquipmentDto>> ChangeStatus(
        long id,
        [FromBody] ChangeEquipmentStatusRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.ChangeStatusAsync(id, request, ct));

    // ==================== 停机日志 ====================

    [HttpGet("downtimes")]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<PagedResult<MesDowntimeLogDto>>> GetDowntimeLogs(
        [FromQuery] DowntimeLogQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetDowntimeLogsAsync(query, ct));

    [HttpPost("downtimes")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("登记设备停机记录", "设备管理")]
    public async Task<ApiResult<MesDowntimeLogDto>> CreateDowntimeLog(
        [FromBody] CreateDowntimeLogRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.CreateDowntimeLogAsync(request, ct));

    // ==================== B9-02 点检与保养计划/任务 ====================

    [HttpGet("maintenance/plans")]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<PagedResult<MesMaintenancePlanDto>>> GetMaintenancePlans(
        [FromQuery] MaintenancePlanQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetMaintenancePlansAsync(query, ct));

    [HttpGet("maintenance/plans/{id:long}")]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<MesMaintenancePlanDto>> GetMaintenancePlanById(long id, CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetMaintenancePlanByIdAsync(id, ct));

    [HttpPost("maintenance/plans")]
    [Permission(MesEquipmentPermissions.EquipmentCreate)]
    [OpLog("新增点检保养计划", "设备管理")]
    public async Task<ApiResult<MesMaintenancePlanDto>> CreateMaintenancePlan(
        [FromBody] SaveMaintenancePlanRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.CreateMaintenancePlanAsync(request, ct));

    [HttpPut("maintenance/plans/{id:long}")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("编辑点检保养计划", "设备管理")]
    public async Task<ApiResult<MesMaintenancePlanDto>> UpdateMaintenancePlan(
        long id,
        [FromBody] SaveMaintenancePlanRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.UpdateMaintenancePlanAsync(id, request, ct));

    [HttpDelete("maintenance/plans/{id:long}")]
    [Permission(MesEquipmentPermissions.EquipmentDelete)]
    [OpLog("删除点检保养计划", "设备管理")]
    public async Task<ApiResult> DeleteMaintenancePlan(long id, CancellationToken ct)
    {
        await equipmentService.DeleteMaintenancePlanAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPost("maintenance/generate-due")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("扫描生成到期点检保养任务", "设备管理")]
    public async Task<ApiResult<GenerateDueMaintenanceResultDto>> GenerateDueMaintenance(
        [FromBody] GenerateDueMaintenanceRequest? request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GenerateDueMaintenanceAsync(request, ct));

    [HttpGet("maintenance/records")]
    [Permission(MesEquipmentPermissions.EquipmentSelect)]
    public async Task<ApiResult<PagedResult<MesMaintenanceRecordDto>>> GetMaintenanceRecords(
        [FromQuery] MaintenanceRecordQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.GetMaintenanceRecordsAsync(query, ct));

    [HttpPost("maintenance/records/{id:long}/complete")]
    [Permission(MesEquipmentPermissions.EquipmentUpdate)]
    [OpLog("执行完成点检保养任务", "设备管理")]
    public async Task<ApiResult<MesMaintenanceRecordDto>> CompleteMaintenanceRecord(
        long id,
        [FromBody] CompleteMaintenanceRecordRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await equipmentService.CompleteMaintenanceRecordAsync(id, request, ct));

    // ==================== B9-04 简版设备 OEE ====================

    [HttpGet("oee")]
    [Permission(MesEquipmentPermissions.OeeSelect)]
    public async Task<ApiResult<MesOeeOverviewDto>> GetOee(
        [FromQuery] MesOeeQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await oeeService.GetOeeAsync(query, ct));
}
