using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Picking.Entities;

/// <summary>
/// 拣货单实体（<c>wms_pick_list</c>，S1 B1-03）。
/// </summary>
[SugarTable(PickingTables.PickList)]
public class WmsPickList : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "pick_no", Length = 64)]
    public string PickNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "wave_id", IsNullable = true)]
    public long? WaveId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = PickListStatuses.Draft;

    [SugarColumn(ColumnName = "assignee_user_id", IsNullable = true)]
    public long? AssigneeUserId { get; set; }

    [SugarColumn(ColumnName = "total_plan_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalPlanQty { get; set; }

    [SugarColumn(ColumnName = "total_picked_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalPickedQty { get; set; }

    [SugarColumn(ColumnName = "total_short_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalShortQty { get; set; }

    [SugarColumn(ColumnName = "released_at", IsNullable = true)]
    public DateTime? ReleasedAt { get; set; }

    [SugarColumn(ColumnName = "picked_at", IsNullable = true)]
    public DateTime? PickedAt { get; set; }

    [SugarColumn(ColumnName = "packed_at", IsNullable = true)]
    public DateTime? PackedAt { get; set; }

    [SugarColumn(ColumnName = "cancelled_at", IsNullable = true)]
    public DateTime? CancelledAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 拣货单明细行实体（<c>wms_pick_list_line</c>，S1 B1-03）。
/// </summary>
[SugarTable(PickingTables.PickListLine)]
public class WmsPickListLine : EntityBase
{
    [SugarColumn(ColumnName = "pick_list_id")]
    public long PickListId { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id", IsNullable = true)]
    public long? UomId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "location_code", Length = 64)]
    public string LocationCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }

    [SugarColumn(ColumnName = "plan_qty", Length = 18, DecimalDigits = 6)]
    public decimal PlanQty { get; set; }

    [SugarColumn(ColumnName = "picked_qty", Length = 18, DecimalDigits = 6)]
    public decimal PickedQty { get; set; }

    [SugarColumn(ColumnName = "short_qty", Length = 18, DecimalDigits = 6)]
    public decimal ShortQty { get; set; }

    [SugarColumn(ColumnName = "reservation_id", IsNullable = true)]
    public long? ReservationId { get; set; }

    [SugarColumn(ColumnName = "reservation_owned_by_pick")]
    public bool ReservationOwnedByPick { get; set; }

    [SugarColumn(ColumnName = "pick_seq")]
    public int PickSeq { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = PickListLineStatuses.Pending;

    [SugarColumn(ColumnName = "picked_barcodes_json", ColumnDataType = "text", IsNullable = true)]
    public string? PickedBarcodesJson { get; set; }
}

/// <summary>
/// 拣货缺货记录实体（<c>wms_pick_shortage</c>，S1 B1-03）。
/// </summary>
[SugarTable(PickingTables.PickShortage)]
public class WmsPickShortage : EntityBase
{
    [SugarColumn(ColumnName = "pick_list_id")]
    public long PickListId { get; set; }

    [SugarColumn(ColumnName = "pick_list_line_id")]
    public long PickListLineId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "short_qty", Length = 18, DecimalDigits = 6)]
    public decimal ShortQty { get; set; }

    [SugarColumn(ColumnName = "reason", Length = 500)]
    public string Reason { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = PickShortageStatuses.Open;

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "reported_by")]
    public long ReportedBy { get; set; }

    [SugarColumn(ColumnName = "reported_at")]
    public DateTime ReportedAt { get; set; }
}

/// <summary>
/// 复核打包记录实体（<c>wms_pack_record</c>，S1 B1-03）。
/// </summary>
[SugarTable(PickingTables.PackRecord)]
public class WmsPackRecord : EntityBase
{
    [SugarColumn(ColumnName = "pick_list_id")]
    public long PickListId { get; set; }

    [SugarColumn(ColumnName = "package_no", Length = 64)]
    public string PackageNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "carrier", Length = 64, IsNullable = true)]
    public string? Carrier { get; set; }

    [SugarColumn(ColumnName = "tracking_no", Length = 64, IsNullable = true)]
    public string? TrackingNo { get; set; }

    [SugarColumn(ColumnName = "weight_kg", Length = 18, DecimalDigits = 4, IsNullable = true)]
    public decimal? WeightKg { get; set; }

    [SugarColumn(ColumnName = "box_count")]
    public int BoxCount { get; set; } = 1;

    [SugarColumn(ColumnName = "packed_items_json", ColumnDataType = "text")]
    public string PackedItemsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "packed_by")]
    public long PackedBy { get; set; }

    [SugarColumn(ColumnName = "packed_at")]
    public DateTime PackedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 波次管理实体（<c>wms_wave</c>，S1 B1-04）。
/// </summary>
[SugarTable(PickingTables.Wave)]
public class WmsWave : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "wave_no", Length = 64)]
    public string WaveNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "group_by", Length = 32)]
    public string GroupBy { get; set; } = WaveGroupByModes.Manual;

    [SugarColumn(ColumnName = "route_code", Length = 64, IsNullable = true)]
    public string? RouteCode { get; set; }

    [SugarColumn(ColumnName = "carrier", Length = 64, IsNullable = true)]
    public string? Carrier { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = WaveStatuses.Draft;

    [SugarColumn(ColumnName = "order_count")]
    public int OrderCount { get; set; }

    [SugarColumn(ColumnName = "total_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalQty { get; set; }

    [SugarColumn(ColumnName = "pick_strategy", Length = 32)]
    public string PickStrategy { get; set; } = WavePickStrategies.Merge;

    [SugarColumn(ColumnName = "released_at", IsNullable = true)]
    public DateTime? ReleasedAt { get; set; }

    [SugarColumn(ColumnName = "completed_at", IsNullable = true)]
    public DateTime? CompletedAt { get; set; }

    [SugarColumn(ColumnName = "cancelled_at", IsNullable = true)]
    public DateTime? CancelledAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 波次关联来源单据明细（<c>wms_wave_order</c>，S1 B1-04）。
/// </summary>
[SugarTable(PickingTables.WaveOrder)]
public class WmsWaveOrder : EntityBase
{
    [SugarColumn(ColumnName = "wave_id")]
    public long WaveId { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64)]
    public string SourceNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "route_code", Length = 64, IsNullable = true)]
    public string? RouteCode { get; set; }

    [SugarColumn(ColumnName = "carrier", Length = 64, IsNullable = true)]
    public string? Carrier { get; set; }

    [SugarColumn(ColumnName = "total_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalQty { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = WaveOrderStatuses.Active;
}
