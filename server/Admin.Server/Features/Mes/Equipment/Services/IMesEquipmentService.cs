using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Equipment.Services;

/// <summary>
/// S9 B9-01 设备台账与 B9-02 点检保养计划/任务服务契约。
/// </summary>
public interface IMesEquipmentService
{
    Task<PagedResult<MesEquipmentDto>> GetEquipmentsAsync(EquipmentQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<EquipmentOptionDto>> GetEquipmentOptionsAsync(CancellationToken ct = default);
    Task<MesEquipmentDto> GetEquipmentByIdAsync(long id, CancellationToken ct = default);
    Task<MesEquipmentDto> CreateEquipmentAsync(SaveEquipmentRequest request, CancellationToken ct = default);
    Task<MesEquipmentDto> UpdateEquipmentAsync(long id, SaveEquipmentRequest request, CancellationToken ct = default);
    Task DeleteEquipmentAsync(long id, CancellationToken ct = default);
    Task<MesEquipmentDto> BindWorkCenterAsync(long id, long? workCenterId, CancellationToken ct = default);
    Task<MesEquipmentDto> ChangeStatusAsync(long id, ChangeEquipmentStatusRequest request, CancellationToken ct = default);

    Task<PagedResult<MesDowntimeLogDto>> GetDowntimeLogsAsync(DowntimeLogQuery query, CancellationToken ct = default);
    Task<MesDowntimeLogDto> CreateDowntimeLogAsync(CreateDowntimeLogRequest request, CancellationToken ct = default);

    Task<PagedResult<MesMaintenancePlanDto>> GetMaintenancePlansAsync(MaintenancePlanQuery query, CancellationToken ct = default);
    Task<MesMaintenancePlanDto> GetMaintenancePlanByIdAsync(long id, CancellationToken ct = default);
    Task<MesMaintenancePlanDto> CreateMaintenancePlanAsync(SaveMaintenancePlanRequest request, CancellationToken ct = default);
    Task<MesMaintenancePlanDto> UpdateMaintenancePlanAsync(long id, SaveMaintenancePlanRequest request, CancellationToken ct = default);
    Task DeleteMaintenancePlanAsync(long id, CancellationToken ct = default);
    Task<GenerateDueMaintenanceResultDto> GenerateDueMaintenanceAsync(GenerateDueMaintenanceRequest? request = null, CancellationToken ct = default);

    Task<PagedResult<MesMaintenanceRecordDto>> GetMaintenanceRecordsAsync(MaintenanceRecordQuery query, CancellationToken ct = default);
    Task<MesMaintenanceRecordDto> CompleteMaintenanceRecordAsync(long id, CompleteMaintenanceRecordRequest request, CancellationToken ct = default);
}
