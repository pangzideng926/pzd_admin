using Admin.Framework.Web;
using Admin.Server.Features.Warehouse.Picking.Entities;

namespace Admin.Server.Features.Warehouse.Picking.Dtos;

// ==================== 拣货单 DTO ====================

public sealed class PickListPageQuery : PageQuery
{
    public long? WarehouseId { get; set; }
    public long? WaveId { get; set; }
    public string? Status { get; set; }
    public string? SourcePage { get; set; }
    public string? Keyword { get; set; }
}

public sealed class PickedBarcodeItemDto
{
    public long? BarcodeId { get; set; }
    public string BarcodeCode { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public DateTime ScannedAt { get; set; }
}

public sealed class PickListLineDto
{
    public long Id { get; init; }
    public long PickListId { get; init; }
    public int PickSeq { get; init; }
    public string? SourcePage { get; init; }
    public long? SourceId { get; init; }
    public long? SourceLineId { get; init; }
    public string? SourceNo { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string ControlType { get; init; } = string.Empty;
    public long? UomId { get; init; }
    public string? UomName { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public DateTime? ExpireDate { get; init; }
    public decimal PlanQty { get; init; }
    public decimal PickedQty { get; init; }
    public decimal ShortQty { get; init; }
    public decimal RemainingQty { get; init; }
    public long? ReservationId { get; init; }
    public bool ReservationOwnedByPick { get; init; }
    public string Status { get; init; } = string.Empty;
    public IReadOnlyList<PickedBarcodeItemDto> PickedBarcodes { get; init; } = [];
}

public sealed class PickShortageDto
{
    public long Id { get; init; }
    public long PickListId { get; init; }
    public string? PickNo { get; init; }
    public long PickListLineId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public decimal ShortQty { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public long? TaskId { get; init; }
    public long ReportedBy { get; init; }
    public string? ReportedByName { get; init; }
    public DateTime ReportedAt { get; init; }
}

public sealed class PackedItemDto
{
    public long PickListLineId { get; set; }
    public long MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public decimal Qty { get; set; }
}

public sealed class PackRecordDto
{
    public long Id { get; init; }
    public long PickListId { get; init; }
    public string PackageNo { get; init; } = string.Empty;
    public string? Carrier { get; init; }
    public string? TrackingNo { get; init; }
    public decimal? WeightKg { get; init; }
    public int BoxCount { get; init; }
    public IReadOnlyList<PackedItemDto> PackedItems { get; init; } = [];
    public long PackedBy { get; init; }
    public string? PackedByName { get; init; }
    public DateTime PackedAt { get; init; }
    public string? Remark { get; init; }
}

public class PickListSummaryDto
{
    public long Id { get; init; }
    public string PickNo { get; init; } = string.Empty;
    public long? WaveId { get; init; }
    public string? WaveNo { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public string? SourcePage { get; init; }
    public long? SourceId { get; init; }
    public string? SourceNo { get; init; }
    public string Status { get; init; } = string.Empty;
    public long? AssigneeUserId { get; init; }
    public string? AssigneeUserName { get; init; }
    public decimal TotalPlanQty { get; init; }
    public decimal TotalPickedQty { get; init; }
    public decimal TotalShortQty { get; init; }
    public int LineCount { get; init; }
    public DateTime? ReleasedAt { get; init; }
    public DateTime? PickedAt { get; init; }
    public DateTime? PackedAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? Remark { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class PickListDetailDto : PickListSummaryDto
{
    public IReadOnlyList<PickListLineDto> Lines { get; init; } = [];
    public IReadOnlyList<PickShortageDto> Shortages { get; init; } = [];
    public IReadOnlyList<PackRecordDto> PackRecords { get; init; } = [];
}

public sealed class GeneratePickListRequest
{
    public string SourcePage { get; set; } = "sal_order";
    public long? SourceId { get; set; }
    public List<long>? ReservationIds { get; set; }
    public long? AssigneeUserId { get; set; }
    public bool AutoRelease { get; set; }
    public string? Remark { get; set; }
}

public sealed class ReleasePickListRequest
{
    public long? AssigneeUserId { get; set; }
    public string? Remark { get; set; }
}

public sealed class CancelPickListRequest
{
    public string? Reason { get; set; }
}

public sealed class PickLineRequest
{
    public long LineId { get; set; }
    public decimal Qty { get; set; }
    public long? LocationId { get; set; }
    public string? LocationCode { get; set; }
    public long? MaterialId { get; set; }
    public long? BarcodeId { get; set; }
    public string? BarcodeCode { get; set; }
    public string? LotNo { get; set; }
}

public sealed class ReportShortageRequest
{
    public long LineId { get; set; }
    public decimal ShortQty { get; set; }
    public string Reason { get; set; } = string.Empty;
    public bool CreateTask { get; set; } = true;
    public long? TaskAssigneeId { get; set; }
}

public sealed class PackPickListRequest
{
    public string? PackageNo { get; set; }
    public string? Carrier { get; set; }
    public string? TrackingNo { get; set; }
    public decimal? WeightKg { get; set; }
    public int BoxCount { get; set; } = 1;
    public List<PackedItemDto>? PackedItems { get; set; }
    public string? Remark { get; set; }
}

public sealed class PickableSourceDocDto
{
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public string SourceNo { get; init; } = string.Empty;
    public long? WarehouseId { get; init; }
    public string? WarehouseName { get; init; }
    public long? PartnerId { get; init; }
    public string? PartnerName { get; init; }
    public string? Carrier { get; init; }
    public decimal RemainingQty { get; init; }
    public int LineCount { get; init; }
    public DateTime CreatedAt { get; init; }
}

// ==================== 波次 DTO ====================

public sealed class WavePageQuery : PageQuery
{
    public long? WarehouseId { get; set; }
    public string? Status { get; set; }
    public string? GroupBy { get; set; }
    public string? Keyword { get; set; }
}

public sealed class WaveOrderDto
{
    public long Id { get; init; }
    public long WaveId { get; init; }
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public string SourceNo { get; init; } = string.Empty;
    public string? RouteCode { get; init; }
    public string? Carrier { get; init; }
    public decimal TotalQty { get; init; }
    public string Status { get; init; } = string.Empty;
}

public class WaveSummaryDto
{
    public long Id { get; init; }
    public string WaveNo { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public string GroupBy { get; init; } = WaveGroupByModes.Manual;
    public string? RouteCode { get; init; }
    public string? Carrier { get; init; }
    public string Status { get; init; } = string.Empty;
    public int OrderCount { get; init; }
    public decimal TotalQty { get; init; }
    public string PickStrategy { get; init; } = WavePickStrategies.Merge;
    public DateTime? ReleasedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? Remark { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class WaveDetailDto : WaveSummaryDto
{
    public IReadOnlyList<WaveOrderDto> Orders { get; init; } = [];
    public IReadOnlyList<PickListSummaryDto> PickLists { get; init; } = [];
}

public sealed class WaveSourceOrderInput
{
    public string SourcePage { get; set; } = "sal_order";
    public long SourceId { get; set; }
    public string? RouteCode { get; set; }
    public string? Carrier { get; set; }
}

public sealed class CreateWaveRequest
{
    public long? WarehouseId { get; set; }
    public string GroupBy { get; set; } = WaveGroupByModes.Manual;
    public string? RouteCode { get; set; }
    public string? Carrier { get; set; }
    public string PickStrategy { get; set; } = WavePickStrategies.Merge;
    public string? Remark { get; set; }
    public List<WaveSourceOrderInput> Orders { get; set; } = [];
}

public sealed class AutoGroupWaveRequest
{
    public long WarehouseId { get; set; }
    public string GroupBy { get; set; } = WaveGroupByModes.Route;
    public string PickStrategy { get; set; } = WavePickStrategies.Merge;
    public string? Remark { get; set; }
    public List<WaveSourceOrderInput> Orders { get; set; } = [];
}

public sealed class ReleaseWaveRequest
{
    public string? PickStrategy { get; set; }
    public long? AssigneeUserId { get; set; }
}

public sealed class SplitWaveRequest
{
    public List<long> OrderIds { get; set; } = [];
    public string? Remark { get; set; }
}

public sealed class RollbackWaveRequest
{
    public string TargetStatus { get; set; } = WaveStatuses.Draft;
    public string? Reason { get; set; }
}
