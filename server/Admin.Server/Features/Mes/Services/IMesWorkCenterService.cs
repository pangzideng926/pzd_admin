using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Services;

public sealed class WorkCenterQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? CenterType { get; set; }
    public int? Status { get; set; }
    public long? WarehouseId { get; set; }
}

public sealed class WorkCenterOperationBindItem
{
    public long OperationId { get; set; }
    public bool IsPrimary { get; set; }
    public int Priority { get; set; } = 10;
    public string? Remark { get; set; }
}

public sealed class SaveWorkCenterRequest
{
    public long? OrgId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CenterType { get; set; } = "line";
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public decimal DailyCapacityHours { get; set; } = 8m;
    public decimal? HourlyRate { get; set; }
    public long? EquipmentId { get; set; }
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
    public List<WorkCenterOperationBindItem>? Operations { get; set; }
}

public sealed class SetWorkCenterOperationsRequest
{
    public List<WorkCenterOperationBindItem> Operations { get; set; } = [];
}

public sealed class WorkCenterOperationDto
{
    public long Id { get; set; }
    public long WorkCenterId { get; set; }
    public long OperationId { get; set; }
    public string OperationCode { get; set; } = string.Empty;
    public string OperationName { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
    public int Priority { get; set; }
    public string? Remark { get; set; }
}

public sealed class WorkCenterDto
{
    public long Id { get; set; }
    public long OrgId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CenterType { get; set; } = string.Empty;
    public long? WarehouseId { get; set; }
    public string? WarehouseCode { get; set; }
    public string? WarehouseName { get; set; }
    public long? LocationId { get; set; }
    public string? LocationCode { get; set; }
    public string? LocationName { get; set; }
    public decimal DailyCapacityHours { get; set; }
    public decimal? HourlyRate { get; set; }
    public long? EquipmentId { get; set; }
    public int Status { get; set; }
    public string? Remark { get; set; }
    public IReadOnlyList<WorkCenterOperationDto> Operations { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class WorkCenterOptionDto
{
    public long Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CenterType { get; set; } = string.Empty;
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public long? EquipmentId { get; set; }
}

public sealed class ShiftCalendarQuery : PageQuery
{
    public string? Keyword { get; set; }
    public long? WorkCenterId { get; set; }
    public bool? GlobalOnly { get; set; }
    public int? Status { get; set; }
}

public sealed class SaveShiftCalendarRequest
{
    public long? WorkCenterId { get; set; }
    public string ShiftCode { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "17:00";
    public int? WorkMinutes { get; set; }
    public string? WorkDays { get; set; }
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
}

public sealed class ShiftCalendarDto
{
    public long Id { get; set; }
    public long? WorkCenterId { get; set; }
    public string? WorkCenterCode { get; set; }
    public string? WorkCenterName { get; set; }
    public string ShiftCode { get; set; } = string.Empty;
    public string ShiftName { get; set; } = string.Empty;
    public string StartTime { get; set; } = string.Empty;
    public string EndTime { get; set; } = string.Empty;
    public int WorkMinutes { get; set; }
    public string WorkDays { get; set; } = string.Empty;
    public int Status { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// MES 工作中心与简化班次日历应用服务契约。
/// </summary>
public interface IMesWorkCenterService
{
    Task<PagedResult<WorkCenterDto>> GetWorkCentersAsync(WorkCenterQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<WorkCenterOptionDto>> GetWorkCenterOptionsAsync(CancellationToken ct = default);
    Task<WorkCenterDto> GetWorkCenterByIdAsync(long id, CancellationToken ct = default);
    Task<WorkCenterDto> CreateWorkCenterAsync(SaveWorkCenterRequest request, CancellationToken ct = default);
    Task<WorkCenterDto> UpdateWorkCenterAsync(long id, SaveWorkCenterRequest request, CancellationToken ct = default);
    Task DeleteWorkCenterAsync(long id, CancellationToken ct = default);

    Task<IReadOnlyList<WorkCenterOperationDto>> GetWorkCenterOperationsAsync(long workCenterId, CancellationToken ct = default);
    Task<IReadOnlyList<WorkCenterOperationDto>> SetWorkCenterOperationsAsync(long workCenterId, SetWorkCenterOperationsRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<WorkCenterOperationDto>> BindWorkCenterOperationAsync(long workCenterId, WorkCenterOperationBindItem item, CancellationToken ct = default);
    Task<IReadOnlyList<WorkCenterOperationDto>> UnbindWorkCenterOperationAsync(long workCenterId, long operationId, CancellationToken ct = default);

    Task<PagedResult<ShiftCalendarDto>> GetShiftsAsync(ShiftCalendarQuery query, CancellationToken ct = default);
    Task<ShiftCalendarDto> GetShiftByIdAsync(long id, CancellationToken ct = default);
    Task<ShiftCalendarDto> CreateShiftAsync(SaveShiftCalendarRequest request, CancellationToken ct = default);
    Task<ShiftCalendarDto> UpdateShiftAsync(long id, SaveShiftCalendarRequest request, CancellationToken ct = default);
    Task DeleteShiftAsync(long id, CancellationToken ct = default);
}
