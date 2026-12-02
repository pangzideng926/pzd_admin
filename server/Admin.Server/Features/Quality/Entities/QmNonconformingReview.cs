using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Quality.Entities;

/// <summary>
/// 来料检验不合格品评审单（MRB）：承载质量冻结区关联、待办及三选一处置结果。
/// </summary>
[SugarTable("qm_nonconforming_review")]
public class QmNonconformingReview : EntityBase
{
    [SugarColumn(ColumnName = "review_no", Length = 64)]
    public string ReviewNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "iqc_id")]
    public long IqcId { get; set; }

    [SugarColumn(ColumnName = "iqc_line_id")]
    public long IqcLineId { get; set; }

    [SugarColumn(ColumnName = "iqc_doc_no", Length = 64)]
    public string IqcDocNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id", IsNullable = true)]
    public long? UomId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "freeze_posting_id")]
    public long FreezePostingId { get; set; }

    [SugarColumn(ColumnName = "lock_id", IsNullable = true)]
    public long? LockId { get; set; }

    [SugarColumn(ColumnName = "defect_desc", Length = 500, IsNullable = true)]
    public string? DefectDesc { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = NonconformingReviewStatuses.Pending;

    [SugarColumn(ColumnName = "disposition", Length = 32, IsNullable = true)]
    public string? Disposition { get; set; }

    [SugarColumn(ColumnName = "disposition_reason", Length = 500, IsNullable = true)]
    public string? DispositionReason { get; set; }

    [SugarColumn(ColumnName = "result_doc_type", Length = 64, IsNullable = true)]
    public string? ResultDocType { get; set; }

    [SugarColumn(ColumnName = "result_doc_id", IsNullable = true)]
    public long? ResultDocId { get; set; }

    [SugarColumn(ColumnName = "result_doc_no", Length = 64, IsNullable = true)]
    public string? ResultDocNo { get; set; }

    [SugarColumn(ColumnName = "release_posting_id", IsNullable = true)]
    public long? ReleasePostingId { get; set; }

    [SugarColumn(ColumnName = "task_id", IsNullable = true)]
    public long? TaskId { get; set; }

    [SugarColumn(ColumnName = "reviewed_by", IsNullable = true)]
    public long? ReviewedBy { get; set; }

    [SugarColumn(ColumnName = "reviewed_at", IsNullable = true)]
    public DateTime? ReviewedAt { get; set; }
}
