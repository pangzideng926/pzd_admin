using Admin.Framework.Persistence;
using Admin.Server.Features.Documents.Abstractions;
using SqlSugar;

namespace Admin.Server.Features.Documents.Entities;

/// <summary>
/// 仓储单据统一单头实体基类（兼容低代码系统字段与通用单据内核约定）。
/// </summary>
public abstract class WmsDocumentHeaderBase : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "doc_no", Length = 64)]
    public string DocNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "doc_type", Length = 64)]
    public string DocType { get; set; } = string.Empty;

    /// <summary>单据状态：0=待确认，1=已确认，2=已审核，3=已关闭。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = DocStatuses.Draft;

    /// <summary>执行进度：0=未执行，1=部分执行，2=已执行。</summary>
    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; } = DocProgresses.NotStarted;

    [SugarColumn(ColumnName = "no_source")]
    public bool NoSource { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "to_warehouse_id", IsNullable = true)]
    public long? ToWarehouseId { get; set; }

    [SugarColumn(ColumnName = "confirmed_by", IsNullable = true)]
    public long? ConfirmedBy { get; set; }

    [SugarColumn(ColumnName = "confirmed_at", IsNullable = true)]
    public DateTime? ConfirmedAt { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }

    [SugarColumn(ColumnName = "posting_id", IsNullable = true)]
    public long? PostingId { get; set; }

    [SugarColumn(ColumnName = "reversed_posting_id", IsNullable = true)]
    public long? ReversedPostingId { get; set; }

    [SugarColumn(ColumnName = "auto_audit")]
    public bool AutoAudit { get; set; }

    [SugarColumn(ColumnName = "source_doc_no", Length = 64, IsNullable = true)]
    public string? SourceDocNo { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 仓储单据统一明细行实体基类。
/// </summary>
public abstract class WmsDocumentLineBase : EntityBase
{
    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    /// <summary>行执行进度：0=未执行，1=部分执行，2=已执行。</summary>
    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; } = DocProgresses.NotStarted;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id", IsNullable = true)]
    public long? UomId { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "executed_qty", Length = 18, DecimalDigits = 6)]
    public decimal ExecutedQty { get; set; }

    [SugarColumn(ColumnName = "received_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReceivedQty { get; set; }

    [SugarColumn(ColumnName = "qualified_qty", Length = 18, DecimalDigits = 6)]
    public decimal QualifiedQty { get; set; }

    [SugarColumn(ColumnName = "unqualified_qty", Length = 18, DecimalDigits = 6)]
    public decimal UnqualifiedQty { get; set; }

    [SugarColumn(ColumnName = "returned_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReturnedQty { get; set; }

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    [SugarColumn(ColumnName = "to_warehouse_id", IsNullable = true)]
    public long? ToWarehouseId { get; set; }

    [SugarColumn(ColumnName = "to_location_id", IsNullable = true)]
    public long? ToLocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "in_transit_id", IsNullable = true)]
    public long? InTransitId { get; set; }

    [SugarColumn(ColumnName = "posting_id", IsNullable = true)]
    public long? PostingId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 仓储单据统一条码/容器扫码明细实体基类。
/// </summary>
public abstract class WmsDocumentBarcodeBase : EntityBase
{
    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "line_id", IsNullable = true)]
    public long? LineId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; } = DocProgresses.NotStarted;

    [SugarColumn(ColumnName = "barcode_id", IsNullable = true)]
    public long? BarcodeId { get; set; }

    [SugarColumn(ColumnName = "barcode_code", Length = 64)]
    public string BarcodeCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "container_id", IsNullable = true)]
    public long? ContainerId { get; set; }

    [SugarColumn(ColumnName = "container_code", Length = 64, IsNullable = true)]
    public string? ContainerCode { get; set; }

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    [SugarColumn(ColumnName = "result_barcode_id", IsNullable = true)]
    public long? ResultBarcodeId { get; set; }

    [SugarColumn(ColumnName = "result_barcode_code", Length = 64, IsNullable = true)]
    public string? ResultBarcodeCode { get; set; }

    [SugarColumn(ColumnName = "action", Length = 32, IsNullable = true)]
    public string? Action { get; set; }

    [SugarColumn(ColumnName = "is_reversed")]
    public bool IsReversed { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
