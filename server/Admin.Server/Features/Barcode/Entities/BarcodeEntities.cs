using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Entities;

/// <summary>
/// 条码生成批次实体（<c>bc_generate_batch</c>，Spec §10.2）。
/// 唯一索引：<c>(tenant_id, batch_no)</c>（未软删）。
/// </summary>
[SugarTable("bc_generate_batch")]
public class BcGenerateBatch : EntityBase
{
    [SugarColumn(ColumnName = "batch_no", Length = 64)]
    public string BatchNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    /// <summary>条码类型：unit / lot。</summary>
    [SugarColumn(ColumnName = "kind", Length = 16)]
    public string Kind { get; set; } = BarcodeKinds.Lot;

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "total_qty", Length = 18, DecimalDigits = 6)]
    public decimal TotalQty { get; set; }

    [SugarColumn(ColumnName = "per_pack_qty", Length = 18, DecimalDigits = 6)]
    public decimal PerPackQty { get; set; }

    [SugarColumn(ColumnName = "pack_count")]
    public int PackCount { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "produce_date", IsNullable = true)]
    public DateTime? ProduceDate { get; set; }

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "generated_by")]
    public long GeneratedBy { get; set; }

    [SugarColumn(ColumnName = "generated_at")]
    public DateTime GeneratedAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 条码主实体（<c>bc_barcode</c>，Spec §10.1）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("bc_barcode")]
public class BcBarcode : EntityBase
{
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    /// <summary>条码类型：unit / lot / container。</summary>
    [SugarColumn(ColumnName = "kind", Length = 16)]
    public string Kind { get; set; } = BarcodeKinds.Lot;

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "uom_id", IsNullable = true)]
    public long? UomId { get; set; }

    /// <summary>流转状态：created / received / in_stock / in_transit / issued。</summary>
    [SugarColumn(ColumnName = "flow_status", Length = 16)]
    public string FlowStatus { get; set; } = BarcodeFlowStatuses.Created;

    /// <summary>生效状态：normal / void。</summary>
    [SugarColumn(ColumnName = "valid_status", Length = 16)]
    public string ValidStatus { get; set; } = BarcodeValidStatuses.Normal;

    /// <summary>质量状态：uninspected / qualified / unqualified / scrapped。</summary>
    [SugarColumn(ColumnName = "quality_status", Length = 16)]
    public string QualityStatus { get; set; } = BarcodeQualityStatuses.Uninspected;

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    [SugarColumn(ColumnName = "container_id", IsNullable = true)]
    public long? ContainerId { get; set; }

    [SugarColumn(ColumnName = "produce_date", IsNullable = true)]
    public DateTime? ProduceDate { get; set; }

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }

    [SugarColumn(ColumnName = "in_date", IsNullable = true)]
    public DateTime? InDate { get; set; }

    [SugarColumn(ColumnName = "generate_batch_id", IsNullable = true)]
    public long? GenerateBatchId { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "print_count")]
    public int PrintCount { get; set; }

    [SugarColumn(ColumnName = "last_printed_at", IsNullable = true)]
    public DateTime? LastPrintedAt { get; set; }
}

/// <summary>
/// 条码履历实体（<c>bc_barcode_log</c>，Spec §10.1）。
/// </summary>
[SugarTable("bc_barcode_log")]
public class BcBarcodeLog : EntityBase
{
    [SugarColumn(ColumnName = "barcode_id")]
    public long BarcodeId { get; set; }

    [SugarColumn(ColumnName = "action", Length = 32)]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "doc_page", Length = 64, IsNullable = true)]
    public string? DocPage { get; set; }

    [SugarColumn(ColumnName = "doc_id", IsNullable = true)]
    public long? DocId { get; set; }

    [SugarColumn(ColumnName = "doc_no", Length = 64, IsNullable = true)]
    public string? DocNo { get; set; }

    [SugarColumn(ColumnName = "qty_before", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? QtyBefore { get; set; }

    [SugarColumn(ColumnName = "qty_delta", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? QtyDelta { get; set; }

    [SugarColumn(ColumnName = "qty_after", Length = 18, DecimalDigits = 6, IsNullable = true)]
    public decimal? QtyAfter { get; set; }

    [SugarColumn(ColumnName = "from_warehouse_id", IsNullable = true)]
    public long? FromWarehouseId { get; set; }

    [SugarColumn(ColumnName = "from_location_id", IsNullable = true)]
    public long? FromLocationId { get; set; }

    [SugarColumn(ColumnName = "to_warehouse_id", IsNullable = true)]
    public long? ToWarehouseId { get; set; }

    [SugarColumn(ColumnName = "to_location_id", IsNullable = true)]
    public long? ToLocationId { get; set; }

    [SugarColumn(ColumnName = "from_container_id", IsNullable = true)]
    public long? FromContainerId { get; set; }

    [SugarColumn(ColumnName = "to_container_id", IsNullable = true)]
    public long? ToContainerId { get; set; }

    [SugarColumn(ColumnName = "from_quality_status", Length = 16, IsNullable = true)]
    public string? FromQualityStatus { get; set; }

    [SugarColumn(ColumnName = "to_quality_status", Length = 16, IsNullable = true)]
    public string? ToQualityStatus { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 条码溯源关系实体（<c>bc_barcode_relation</c>，Spec §10.1）。
/// </summary>
[SugarTable("bc_barcode_relation")]
public class BcBarcodeRelation : EntityBase
{
    [SugarColumn(ColumnName = "parent_id")]
    public long ParentId { get; set; }

    [SugarColumn(ColumnName = "child_id")]
    public long ChildId { get; set; }

    /// <summary>关系类型：split / merge / replace。</summary>
    [SugarColumn(ColumnName = "type", Length = 16)]
    public string Type { get; set; } = BarcodeRelationTypes.Split;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }
}

/// <summary>
/// 容器扩展档案实体（<c>bc_container</c>，Spec §10.5）。
/// 唯一索引：<c>(tenant_id, barcode_id)</c>、<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("bc_container")]
public class BcContainer : EntityBase
{
    [SugarColumn(ColumnName = "barcode_id")]
    public long BarcodeId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "container_type_id")]
    public long ContainerTypeId { get; set; }

    /// <summary>容器状态：empty / in_use / disabled。</summary>
    [SugarColumn(ColumnName = "status", Length = 16)]
    public string Status { get; set; } = ContainerStatuses.Empty;

    [SugarColumn(ColumnName = "parent_container_id", IsNullable = true)]
    public long? ParentContainerId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }
}

/// <summary>
/// 容器作业日志实体（<c>bc_container_log</c>，Spec §10.5）。
/// </summary>
[SugarTable("bc_container_log")]
public class BcContainerLog : EntityBase
{
    [SugarColumn(ColumnName = "container_id")]
    public long ContainerId { get; set; }

    /// <summary>动作：pack / unpack / transfer_out / transfer_in。</summary>
    [SugarColumn(ColumnName = "action", Length = 32)]
    public string Action { get; set; } = string.Empty;

    /// <summary>目标类型：barcode / container。</summary>
    [SugarColumn(ColumnName = "target_type", Length = 16)]
    public string TargetType { get; set; } = ContainerTargetTypes.Barcode;

    [SugarColumn(ColumnName = "target_id")]
    public long TargetId { get; set; }

    [SugarColumn(ColumnName = "target_code", Length = 64)]
    public string TargetCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "target_container_id", IsNullable = true)]
    public long? TargetContainerId { get; set; }

    [SugarColumn(ColumnName = "from_warehouse_id", IsNullable = true)]
    public long? FromWarehouseId { get; set; }

    [SugarColumn(ColumnName = "from_location_id", IsNullable = true)]
    public long? FromLocationId { get; set; }

    [SugarColumn(ColumnName = "to_warehouse_id", IsNullable = true)]
    public long? ToWarehouseId { get; set; }

    [SugarColumn(ColumnName = "to_location_id", IsNullable = true)]
    public long? ToLocationId { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
