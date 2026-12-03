using Admin.Framework.Web;
using Admin.Server.Features.Print;

namespace Admin.Server.Features.Barcode.Dtos;

/// <summary>条码生成/预览请求。</summary>
public sealed class BarcodeGenerateRequest
{
    public bool PreviewOnly { get; set; }
    public string Kind { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal TotalQty { get; set; }
    public decimal? PerPackQty { get; set; }
    public DateTime? ProduceDate { get; set; }
    public string? BatchNo { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>在库无码库存补码绑定请求。</summary>
public sealed class BarcodeBindInStockRequest
{
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public string? LotNo { get; set; }
    public string Kind { get; set; } = "lot";
    public decimal TotalQty { get; set; }
    public decimal? PerPackQty { get; set; }
    public DateTime? ProduceDate { get; set; }
    public string? Remark { get; set; }
}

/// <summary>条码生成/预览响应。</summary>
public sealed class BarcodeGenerateResultDto
{
    public BcGenerateBatchDto? Batch { get; init; }
    public IReadOnlyList<BcBarcodeDto> Barcodes { get; init; } = [];
    public IReadOnlyList<string> PreviewCodes { get; init; } = [];
    public string? LotNo { get; init; }
    public decimal PerPackQty { get; init; }
    public int PackCount { get; init; }
    public DateTime? ExpireDate { get; init; }
    public string QualityStatus { get; init; } = string.Empty;
    public bool Duplicated { get; init; }
}

/// <summary>生成批次分页查询参数。</summary>
public sealed class BarcodeBatchPageQuery : PageQuery
{
    public string? BatchNo { get; set; }
    public long? MaterialId { get; set; }
    public string? Kind { get; set; }
    public string? LotNo { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>条码生成批次 DTO。</summary>
public sealed class BcGenerateBatchDto
{
    public long Id { get; init; }
    public string BatchNo { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string? MaterialCode { get; init; }
    public string? MaterialName { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string? LotNo { get; init; }
    public decimal TotalQty { get; init; }
    public decimal PerPackQty { get; init; }
    public int PackCount { get; init; }
    public long UomId { get; init; }
    public string? UomCode { get; init; }
    public string? UomName { get; init; }
    public DateTime? ProduceDate { get; init; }
    public DateTime? ExpireDate { get; init; }
    public string? SourcePage { get; init; }
    public long? SourceId { get; init; }
    public long? SourceLineId { get; init; }
    public long GeneratedBy { get; init; }
    public string? GeneratedByName { get; init; }
    public DateTime GeneratedAt { get; init; }
    public int PrintedCount { get; init; }
    public string? TraceId { get; init; }
    public string? Remark { get; init; }
}

/// <summary>条码分页查询参数。</summary>
public sealed class BarcodePageQuery : PageQuery
{
    public string? Code { get; set; }
    public long? MaterialId { get; set; }
    public string? LotNo { get; set; }
    public string? Kind { get; set; }
    public string? FlowStatus { get; set; }
    public string? ValidStatus { get; set; }
    public string? QualityStatus { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public long? ContainerId { get; set; }
    public long? BatchId { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>条码主记录 DTO。</summary>
public sealed class BcBarcodeDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public long? MaterialId { get; init; }
    public string? MaterialCode { get; init; }
    public string? MaterialName { get; init; }
    public string? MaterialSpec { get; init; }
    public string? LotNo { get; init; }
    public decimal Qty { get; init; }
    public long? UomId { get; init; }
    public string? UomCode { get; init; }
    public string? UomName { get; init; }
    public string FlowStatus { get; init; } = string.Empty;
    public string ValidStatus { get; init; } = string.Empty;
    public string QualityStatus { get; init; } = string.Empty;
    public long? WarehouseId { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public long? LocationId { get; init; }
    public string? LocationCode { get; init; }
    public string? LocationName { get; init; }
    public long? ContainerId { get; init; }
    public string? ContainerCode { get; init; }
    public DateTime? ProduceDate { get; init; }
    public DateTime? ExpireDate { get; init; }
    public DateTime? InDate { get; init; }
    public long? GenerateBatchId { get; init; }
    public string? GenerateBatchNo { get; init; }
    public string? SourcePage { get; init; }
    public long? SourceId { get; init; }
    public long? SourceLineId { get; init; }
    public int PrintCount { get; init; }
    public DateTime? LastPrintedAt { get; init; }
    public bool IsHeld { get; init; }
    public string? HoldReason { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>条码详情 DTO（含履历、上下游溯源、挂起信息与关联单据）。</summary>
public sealed class BarcodeDetailDto
{
    public BcBarcodeDto Barcode { get; init; } = new();
    public IReadOnlyList<BcBarcodeLogDto> Logs { get; init; } = [];
    public IReadOnlyList<BcBarcodeRelationItemDto> Parents { get; init; } = [];
    public IReadOnlyList<BcBarcodeRelationItemDto> Children { get; init; } = [];
    public BarcodeHoldDto? Hold { get; init; }
    public IReadOnlyList<BarcodeDocLinkDto> DocLinks { get; init; } = [];
}

/// <summary>条码履历 DTO。</summary>
public sealed class BcBarcodeLogDto
{
    public long Id { get; init; }
    public long BarcodeId { get; init; }
    public string Action { get; init; } = string.Empty;
    public string? DocPage { get; init; }
    public long? DocId { get; init; }
    public string? DocNo { get; init; }
    public decimal? QtyBefore { get; init; }
    public decimal? QtyDelta { get; init; }
    public decimal? QtyAfter { get; init; }
    public long? FromWarehouseId { get; init; }
    public long? FromLocationId { get; init; }
    public long? ToWarehouseId { get; init; }
    public long? ToLocationId { get; init; }
    public long? FromContainerId { get; init; }
    public long? ToContainerId { get; init; }
    public string? FromQualityStatus { get; init; }
    public string? ToQualityStatus { get; init; }
    public long OperatorId { get; init; }
    public string? OperatorName { get; init; }
    public DateTime OccurredAt { get; init; }
    public string? TraceId { get; init; }
    public string? Remark { get; init; }
}

/// <summary>条码上下游来源关系 DTO。</summary>
public sealed class BcBarcodeRelationItemDto
{
    public long Id { get; init; }
    public long RelatedBarcodeId { get; init; }
    public string RelatedCode { get; init; } = string.Empty;
    public string RelatedKind { get; init; } = string.Empty;
    public string? RelatedLotNo { get; init; }
    public decimal RelatedQty { get; init; }
    public string RelatedFlowStatus { get; init; } = string.Empty;
    public string RelatedValidStatus { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public long OperatorId { get; init; }
    public DateTime OccurredAt { get; init; }
    public string? TraceId { get; init; }
}

/// <summary>条码挂起信息 DTO。</summary>
public sealed class BarcodeHoldDto
{
    public long Id { get; init; }
    public string Reason { get; init; } = string.Empty;
    public long HeldBy { get; init; }
    public string? HeldByName { get; init; }
    public DateTime HeldAt { get; init; }
}

/// <summary>条码关联单据追溯条目 DTO。</summary>
public sealed class BarcodeDocLinkDto
{
    public string DocPage { get; init; } = string.Empty;
    public long DocId { get; init; }
    public string? DocNo { get; init; }
    public string? Action { get; init; }
    public DateTime? OccurredAt { get; init; }
}

/// <summary>条码补打请求。</summary>
public sealed class BarcodeReprintRequest
{
    public string? TemplateCode { get; set; }
    public int Copies { get; set; } = 1;
    public string? Terminal { get; set; }
    public string? Printer { get; set; }
    public string? RequestId { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>批量打印计数登记请求（生成后打印标签时更新打印次数与时间）。</summary>
public sealed class BarcodeBatchPrintRecordRequest
{
    public List<long>? BarcodeIds { get; set; }
    public List<string>? Codes { get; set; }
    public int Copies { get; set; } = 1;
    public string? DocPage { get; set; }
    public long? DocId { get; set; }
    public string? DocNo { get; set; }
    public string? Remark { get; set; }
}

/// <summary>条码作废请求。</summary>
public sealed class BarcodeVoidRequest
{
    public string? Reason { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>条码拆分请求。</summary>
public sealed class BarcodeSplitRequest
{
    public decimal SplitQty { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>条码合并请求。</summary>
public sealed class BarcodeMergeRequest
{
    public List<string> Codes { get; set; } = [];
    public List<long>? BarcodeIds { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>条码换码请求。</summary>
public sealed class BarcodeReplaceRequest
{
    public string? TargetRuleCode { get; set; }
    public string? Reason { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>条码变更操作统一响应。</summary>
public sealed class BarcodeOperationResultDto
{
    public BcBarcodeDto Barcode { get; init; } = new();
    public IReadOnlyList<BcBarcodeDto> AffectedBarcodes { get; init; } = [];
    public PrintRequestDto? PrintRequest { get; init; }
    public bool Duplicated { get; init; }
}
