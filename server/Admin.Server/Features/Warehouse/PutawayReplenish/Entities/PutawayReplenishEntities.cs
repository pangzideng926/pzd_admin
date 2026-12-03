using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Entities;

/// <summary>
/// 上架策略规则实体（<c>wms_putaway_rule</c>，S2 B2-01）。
/// </summary>
[SugarTable(PutawayReplenishTables.PutawayRule)]
public class WmsPutawayRule : EntityBase
{
    [SugarColumn(ColumnName = "rule_code", Length = 64)]
    public string RuleCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "rule_name", Length = 120)]
    public string RuleName { get; set; } = string.Empty;

    /// <summary>优先级（升序优先，数值越小越先匹配）。</summary>
    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; } = 10;

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "material_category_id", IsNullable = true)]
    public long? MaterialCategoryId { get; set; }

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "container_type_id", IsNullable = true)]
    public long? ContainerTypeId { get; set; }

    /// <summary>目标库区前缀或库区码（如 A / PICK / BULK）。</summary>
    [SugarColumn(ColumnName = "target_zone", Length = 64, IsNullable = true)]
    public string? TargetZone { get; set; }

    [SugarColumn(ColumnName = "target_location_id", IsNullable = true)]
    public long? TargetLocationId { get; set; }

    /// <summary>是否允许同库位混放不同物料，默认 false。</summary>
    [SugarColumn(ColumnName = "allow_mixed_material")]
    public bool AllowMixedMaterial { get; set; }

    /// <summary>是否允许同库位混放不同批号，默认 false。</summary>
    [SugarColumn(ColumnName = "allow_mixed_lot")]
    public bool AllowMixedLot { get; set; }

    /// <summary>目标库位最大容量上限（按库存数量口径，可空表示不限）。</summary>
    [SugarColumn(ColumnName = "max_capacity_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? MaxCapacityQty { get; set; }

    [SugarColumn(ColumnName = "enabled")]
    public bool Enabled { get; set; } = true;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 上架推荐与实际覆盖留痕实体（<c>wms_putaway_log</c>，S2 B2-01）。
/// </summary>
[SugarTable(PutawayReplenishTables.PutawayLog)]
public class WmsPutawayLog : EntityBase
{
    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "matched_rule_id", IsNullable = true)]
    public long? MatchedRuleId { get; set; }

    [SugarColumn(ColumnName = "recommended_location_id", IsNullable = true)]
    public long? RecommendedLocationId { get; set; }

    [SugarColumn(ColumnName = "recommended_location_code", Length = 64, IsNullable = true)]
    public string? RecommendedLocationCode { get; set; }

    [SugarColumn(ColumnName = "actual_location_id")]
    public long ActualLocationId { get; set; }

    [SugarColumn(ColumnName = "actual_location_code", Length = 64)]
    public string ActualLocationCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_overridden")]
    public bool IsOverridden { get; set; }

    [SugarColumn(ColumnName = "override_reason", Length = 500, IsNullable = true)]
    public string? OverrideReason { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }
}

/// <summary>
/// 最小最大补货规则实体（<c>wms_replenish_rule</c>，S2 B2-02）。
/// </summary>
[SugarTable(PutawayReplenishTables.ReplenishRule)]
public class WmsReplenishRule : EntityBase
{
    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    /// <summary>拣货位 ID。</summary>
    [SugarColumn(ColumnName = "pick_location_id")]
    public long PickLocationId { get; set; }

    /// <summary>指定存储位 ID（为空则从同仓其他非拣货存储位按 FIFO/FEFO 选取）。</summary>
    [SugarColumn(ColumnName = "source_location_id", IsNullable = true)]
    public long? SourceLocationId { get; set; }

    /// <summary>触发下限。</summary>
    [SugarColumn(ColumnName = "min_qty", Length = 18, DecimalDigits = 6)]
    public decimal MinQty { get; set; }

    /// <summary>补满上限。</summary>
    [SugarColumn(ColumnName = "max_qty", Length = 18, DecimalDigits = 6)]
    public decimal MaxQty { get; set; }

    /// <summary>可选补货倍数。</summary>
    [SugarColumn(ColumnName = "replenish_unit_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? ReplenishUnitQty { get; set; }

    [SugarColumn(ColumnName = "enabled")]
    public bool Enabled { get; set; } = true;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 补货任务单实体（<c>wms_replenish_task</c>，S2 B2-02）。
/// </summary>
[SugarTable(PutawayReplenishTables.ReplenishTask)]
public class WmsReplenishTask : EntityBase
{
    [SugarColumn(ColumnName = "task_no", Length = 64)]
    public string TaskNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "rule_id")]
    public long RuleId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    /// <summary>源存储位 ID。</summary>
    [SugarColumn(ColumnName = "from_location_id")]
    public long FromLocationId { get; set; }

    /// <summary>目标拣货位 ID。</summary>
    [SugarColumn(ColumnName = "to_location_id")]
    public long ToLocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "plan_qty", Length = 18, DecimalDigits = 6)]
    public decimal PlanQty { get; set; }

    [SugarColumn(ColumnName = "actual_qty", Length = 18, DecimalDigits = 6)]
    public decimal ActualQty { get; set; }

    /// <summary>状态：Open / InProgress / Completed / Cancelled。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = ReplenishTaskStatuses.Open;

    [SugarColumn(ColumnName = "move_posting_id", IsNullable = true)]
    public long? MovePostingId { get; set; }

    [SugarColumn(ColumnName = "completed_by", IsNullable = true)]
    public long? CompletedBy { get; set; }

    [SugarColumn(ColumnName = "completed_at", IsNullable = true)]
    public DateTime? CompletedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
