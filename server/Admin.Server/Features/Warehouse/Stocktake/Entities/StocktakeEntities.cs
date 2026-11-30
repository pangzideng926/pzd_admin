using Admin.Server.Features.Documents.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.Entities;

// ==================== 1. 盘点计划单 (stk_plan) ====================

[SugarTable(StocktakeTables.PlanHeader)]
public class WmsStkPlanHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "scope", Length = 16)]
    public string Scope { get; set; } = StocktakeScopes.Full;

    [SugarColumn(ColumnName = "freeze_enabled")]
    public bool FreezeEnabled { get; set; }

    [SugarColumn(ColumnName = "location_ids_json", ColumnDataType = "text", IsNullable = true)]
    public string? LocationIdsJson { get; set; }

    [SugarColumn(ColumnName = "plan_date", IsNullable = true)]
    public DateTime? PlanDate { get; set; }

    [SugarColumn(ColumnName = "snapshot_at", IsNullable = true)]
    public DateTime? SnapshotAt { get; set; }

    [SugarColumn(ColumnName = "diff_doc_id", IsNullable = true)]
    public long? DiffDocId { get; set; }

    [SugarColumn(ColumnName = "is_frozen")]
    public bool IsFrozen { get; set; }
}

[SugarTable(StocktakeTables.PlanLine)]
public class WmsStkPlanLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "book_qty", Length = 18, DecimalDigits = 6)]
    public decimal BookQty { get; set; }

    [SugarColumn(ColumnName = "first_count_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? FirstCountQty { get; set; }

    [SugarColumn(ColumnName = "recount_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? RecountQty { get; set; }

    [SugarColumn(ColumnName = "final_count_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? FinalCountQty { get; set; }

    [SugarColumn(ColumnName = "diff_qty", Length = 18, DecimalDigits = 6)]
    public decimal DiffQty { get; set; }
}

[SugarTable(StocktakeTables.PlanBarcode)]
public class WmsStkPlanBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 2. 盘点差异单 (stk_diff) ====================

[SugarTable(StocktakeTables.DiffHeader)]
public class WmsStkDiffHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "stocktake_id")]
    public long StocktakeId { get; set; }

    [SugarColumn(ColumnName = "stocktake_no", Length = 64, IsNullable = true)]
    public string? StocktakeNo { get; set; }

    [SugarColumn(ColumnName = "recount_threshold", Length = 18, DecimalDigits = 6)]
    public decimal RecountThreshold { get; set; }

    [SugarColumn(ColumnName = "has_recount_required")]
    public bool HasRecountRequired { get; set; }

    [SugarColumn(ColumnName = "adjust_doc_id", IsNullable = true)]
    public long? AdjustDocId { get; set; }
}

[SugarTable(StocktakeTables.DiffLine)]
public class WmsStkDiffLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "book_qty", Length = 18, DecimalDigits = 6)]
    public decimal BookQty { get; set; }

    [SugarColumn(ColumnName = "first_count_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? FirstCountQty { get; set; }

    [SugarColumn(ColumnName = "recount_qty", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? RecountQty { get; set; }

    [SugarColumn(ColumnName = "final_count_qty", Length = 18, DecimalDigits = 6)]
    public decimal FinalCountQty { get; set; }

    [SugarColumn(ColumnName = "diff_qty", Length = 18, DecimalDigits = 6)]
    public decimal DiffQty { get; set; }

    [SugarColumn(ColumnName = "diff_type", Length = 16)]
    public string DiffType { get; set; } = StocktakeDiffTypes.Match;

    [SugarColumn(ColumnName = "recount_required")]
    public bool RecountRequired { get; set; }

    [SugarColumn(ColumnName = "diff_reason", Length = 500, IsNullable = true)]
    public string? DiffReason { get; set; }
}

[SugarTable(StocktakeTables.DiffBarcode)]
public class WmsStkDiffBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 3. 盘点调整单 (stk_adjust) ====================

[SugarTable(StocktakeTables.AdjustHeader)]
public class WmsStkAdjustHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "stocktake_id")]
    public long StocktakeId { get; set; }

    [SugarColumn(ColumnName = "stocktake_no", Length = 64, IsNullable = true)]
    public string? StocktakeNo { get; set; }

    [SugarColumn(ColumnName = "diff_doc_id", IsNullable = true)]
    public long? DiffDocId { get; set; }

    [SugarColumn(ColumnName = "adjust_date", IsNullable = true)]
    public DateTime? AdjustDate { get; set; }
}

[SugarTable(StocktakeTables.AdjustLine)]
public class WmsStkAdjustLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "diff_type", Length = 16)]
    public string DiffType { get; set; } = StocktakeDiffTypes.Gain;

    [SugarColumn(ColumnName = "diff_reason", Length = 500, IsNullable = true)]
    public string? DiffReason { get; set; }
}

[SugarTable(StocktakeTables.AdjustBarcode)]
public class WmsStkAdjustBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
