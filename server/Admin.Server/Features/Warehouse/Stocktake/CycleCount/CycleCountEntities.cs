using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 物料 ABC 分类与循环盘点周期实体（<c>wms_material_abc</c>，B2-03）。
/// <c>WarehouseId</c> 为空表示租户级全局默认配置，非空表示按仓覆盖配置。
/// </summary>
[SugarTable(CycleCountTables.MaterialAbc)]
public class WmsMaterialAbc : EntityBase
{
    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "abc_class", Length = 8)]
    public string AbcClass { get; set; } = CycleCountAbcClasses.C;

    [SugarColumn(ColumnName = "cycle_days")]
    public int CycleDays { get; set; } = 90;

    [SugarColumn(ColumnName = "variance_threshold_qty", Length = 18, DecimalDigits = 6)]
    public decimal VarianceThresholdQty { get; set; }

    [SugarColumn(ColumnName = "variance_threshold_pct", Length = 18, DecimalDigits = 6)]
    public decimal VarianceThresholdPct { get; set; } = 0.05m;

    [SugarColumn(ColumnName = "last_counted_at", IsNullable = true)]
    public DateTime? LastCountedAt { get; set; }

    [SugarColumn(ColumnName = "next_count_date", IsNullable = true)]
    public DateTime? NextCountDate { get; set; }

    [SugarColumn(ColumnName = "auto_classified")]
    public bool AutoClassified { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 循环盘点策略配置实体（<c>wms_cycle_count_rule</c>，B2-03）。
/// </summary>
[SugarTable(CycleCountTables.CycleCountRule)]
public class WmsCycleCountRule : EntityBase
{
    [SugarColumn(ColumnName = "rule_name", Length = 120)]
    public string RuleName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "abc_class", Length = 8)]
    public string AbcClass { get; set; } = CycleCountAbcClasses.A;

    [SugarColumn(ColumnName = "cycle_days")]
    public int CycleDays { get; set; } = 7;

    [SugarColumn(ColumnName = "max_items_per_plan")]
    public int MaxItemsPerPlan { get; set; } = 50;

    [SugarColumn(ColumnName = "variance_threshold_qty", Length = 18, DecimalDigits = 6)]
    public decimal VarianceThresholdQty { get; set; }

    [SugarColumn(ColumnName = "variance_threshold_pct", Length = 18, DecimalDigits = 6)]
    public decimal VarianceThresholdPct { get; set; } = 0.05m;

    [SugarColumn(ColumnName = "enabled")]
    public bool Enabled { get; set; } = true;

    [SugarColumn(ColumnName = "last_run_at", IsNullable = true)]
    public DateTime? LastRunAt { get; set; }
}

/// <summary>
/// 循环盘点自动生单与复盘记录实体（<c>wms_cycle_count_run_log</c>，B2-03）。
/// </summary>
[SugarTable(CycleCountTables.CycleCountRunLog)]
public class WmsCycleCountRunLog : EntityBase
{
    [SugarColumn(ColumnName = "rule_id", IsNullable = true)]
    public long? RuleId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "abc_class", Length = 8, IsNullable = true)]
    public string? AbcClass { get; set; }

    [SugarColumn(ColumnName = "generated_plan_id")]
    public long GeneratedPlanId { get; set; }

    [SugarColumn(ColumnName = "generated_plan_no", Length = 64)]
    public string GeneratedPlanNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "item_count")]
    public int ItemCount { get; set; }

    [SugarColumn(ColumnName = "run_at")]
    public DateTime RunAt { get; set; }

    [SugarColumn(ColumnName = "run_date", Length = 16)]
    public string RunDate { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "triggered_by")]
    public long TriggeredBy { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
