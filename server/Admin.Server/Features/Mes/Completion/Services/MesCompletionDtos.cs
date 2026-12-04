using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Completion.Services;

// ==================== B7-01 完工入库单 DTO ====================

public sealed class CompletionReceiptQuery : PageQuery
{
    public int? DocStatus { get; set; }
    public long? WorkOrderId { get; set; }
    public long? MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public string? LotNo { get; set; }
    public string? Keyword { get; set; }
}

public class CreateCompletionReceiptRequest
{
    public string? ReceiptNo { get; set; }
    public long WorkOrderId { get; set; }
    public long WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public DateTime? ProduceDate { get; set; }
    public DateTime? ExpireDate { get; set; }
    public decimal Qty { get; set; }
    public bool AutoGenerateBarcodes { get; set; }
    public bool IsOverProduce { get; set; }
    public long? OverProduceAuthorizedBy { get; set; }
    public string? OverProduceReason { get; set; }
    public long? FqcInspectionId { get; set; }
    public string? FqcConclusion { get; set; }
    public string? Remark { get; set; }
}

public sealed class CreateAndAuditCompletionReceiptRequest : CreateCompletionReceiptRequest
{
    public bool? FqcPassed { get; set; }
}

public sealed class UpdateCompletionReceiptRequest
{
    public long WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public DateTime? ProduceDate { get; set; }
    public DateTime? ExpireDate { get; set; }
    public decimal Qty { get; set; }
    public bool AutoGenerateBarcodes { get; set; }
    public bool IsOverProduce { get; set; }
    public long? OverProduceAuthorizedBy { get; set; }
    public string? OverProduceReason { get; set; }
    public long? FqcInspectionId { get; set; }
    public string? FqcConclusion { get; set; }
    public string? Remark { get; set; }
}

public sealed class AuditCompletionReceiptRequest
{
    public long? FqcInspectionId { get; set; }
    public string? FqcConclusion { get; set; }
    public bool? FqcPassed { get; set; }
    public long? OverProduceAuthorizedBy { get; set; }
    public string? OverProduceReason { get; set; }
    public string? Remark { get; set; }
}

public sealed class GeneratedBarcodeInfoDto
{
    public long BarcodeId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
}

public sealed class CompletionReceiptDto
{
    public long Id { get; init; }
    public long OrgId { get; init; }
    public string ReceiptNo { get; init; } = string.Empty;
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public decimal WorkOrderPlanQty { get; init; }
    public decimal WorkOrderCompletedQty { get; init; }
    public string WorkOrderStatus { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string MaterialControlType { get; init; } = string.Empty;
    public long UomId { get; init; }
    public string UomName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public DateTime? ProduceDate { get; init; }
    public DateTime? ExpireDate { get; init; }
    public decimal Qty { get; init; }
    public bool AutoGenerateBarcodes { get; init; }
    public string? GeneratedBarcodesJson { get; init; }
    public IReadOnlyList<GeneratedBarcodeInfoDto> GeneratedBarcodes { get; init; } = [];
    public bool IsOverProduce { get; init; }
    public long? OverProduceAuthorizedBy { get; init; }
    public string? OverProduceAuthorizedByName { get; init; }
    public string? OverProduceReason { get; init; }
    public long? FqcInspectionId { get; init; }
    public string? FqcConclusion { get; init; }
    public bool BackflushTriggered { get; init; }
    public int DocStatus { get; init; }
    public long? PostingId { get; init; }
    public long? ReversedPostingId { get; init; }
    public long? AuditedBy { get; init; }
    public DateTime? AuditedAt { get; init; }
    public string? Remark { get; init; }
    public int Version { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

// ==================== B7-02 / B7-03 生产谱系追溯与召回 DTO ====================

public sealed class GenealogyTraceQuery
{
    public long? MaterialId { get; set; }
    public string? LotNo { get; set; }
    public string? BarcodeCode { get; set; }
}

public sealed class GenealogyLinkDto
{
    public long Id { get; init; }
    public int Depth { get; init; }
    public long CompletionReceiptId { get; init; }
    public string? ReceiptNo { get; init; }
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long ParentMaterialId { get; init; }
    public string ParentMaterialCode { get; init; } = string.Empty;
    public string ParentMaterialName { get; init; } = string.Empty;
    public string ParentLotNo { get; init; } = string.Empty;
    public string? ParentBarcodeCode { get; init; }
    public decimal ParentQty { get; init; }
    public long ChildMaterialId { get; init; }
    public string ChildMaterialCode { get; init; } = string.Empty;
    public string ChildMaterialName { get; init; } = string.Empty;
    public string ChildLotNo { get; init; } = string.Empty;
    public string? ChildBarcodeCode { get; init; }
    public decimal ChildQty { get; init; }
    public string ConsumptionType { get; init; } = string.Empty;
    public string? ConsumptionDocNo { get; init; }
    public bool IsReversed { get; init; }
    public DateTime LinkedAt { get; init; }
}

public sealed class GenealogyInStockItemDto
{
    public long BalanceId { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal OnHand { get; init; }
    public decimal Locked { get; init; }
    public decimal Reserved { get; init; }
    public decimal Available { get; init; }
}

public sealed class GenealogyWipWorkOrderDto
{
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public decimal PlanQty { get; init; }
    public decimal CompletedQty { get; init; }
    public decimal WipQty { get; init; }
}

public sealed class GenealogyShippedDeliveryDto
{
    public long DeliveryId { get; init; }
    public string DeliveryNo { get; init; } = string.Empty;
    public DateTime? DeliveryDate { get; init; }
    public long? PartnerId { get; init; }
    public string? PartnerCode { get; init; }
    public string? PartnerName { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public string? BarcodeCode { get; init; }
    public decimal Qty { get; init; }
    public long? WarehouseId { get; init; }
    public string? WarehouseName { get; init; }
}

public sealed class GenealogyPurchaseSourceDto
{
    public string SourceDocType { get; init; } = string.Empty;
    public long HeaderId { get; init; }
    public string DocNo { get; init; } = string.Empty;
    public DateTime? ReceiptDate { get; init; }
    public long? SupplierId { get; init; }
    public string? SupplierCode { get; init; }
    public string? SupplierName { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public string? BarcodeCode { get; init; }
    public decimal Qty { get; init; }
}

public sealed class GenealogyBatchNodeDto
{
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public string? BarcodeCode { get; init; }
    public int Depth { get; init; }
}

public sealed class GenealogyForwardTraceResultDto
{
    public long? RootMaterialId { get; init; }
    public string? RootMaterialCode { get; init; }
    public string? RootMaterialName { get; init; }
    public string? RootLotNo { get; init; }
    public string? RootBarcodeCode { get; init; }
    public IReadOnlyList<GenealogyBatchNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<GenealogyLinkDto> Links { get; init; } = [];
    public IReadOnlyList<GenealogyInStockItemDto> InStockItems { get; init; } = [];
    public IReadOnlyList<GenealogyWipWorkOrderDto> WipWorkOrders { get; init; } = [];
    public IReadOnlyList<GenealogyShippedDeliveryDto> ShippedDeliveries { get; init; } = [];
}

public sealed class GenealogyBackwardTraceResultDto
{
    public long? TargetMaterialId { get; init; }
    public string? TargetMaterialCode { get; init; }
    public string? TargetMaterialName { get; init; }
    public string? TargetLotNo { get; init; }
    public string? TargetBarcodeCode { get; init; }
    public IReadOnlyList<GenealogyBatchNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<GenealogyLinkDto> Links { get; init; } = [];
    public IReadOnlyList<GenealogyPurchaseSourceDto> PurchaseSources { get; init; } = [];
}

public sealed class RecallReportDto
{
    public long? RootMaterialId { get; init; }
    public string? RootMaterialCode { get; init; }
    public string? RootMaterialName { get; init; }
    public string? RootLotNo { get; init; }
    public string? RootBarcodeCode { get; init; }
    public DateTime GeneratedAt { get; init; }
    public int AffectedLotCount { get; init; }
    public decimal TotalInStockOnHand { get; init; }
    public decimal TotalInStockLocked { get; init; }
    public decimal TotalInStockAvailable { get; init; }
    public decimal TotalWipQty { get; init; }
    public decimal TotalShippedQty { get; init; }
    public IReadOnlyList<GenealogyBatchNodeDto> AffectedNodes { get; init; } = [];
    public IReadOnlyList<GenealogyLinkDto> Links { get; init; } = [];
    public IReadOnlyList<GenealogyInStockItemDto> InStockItems { get; init; } = [];
    public IReadOnlyList<GenealogyWipWorkOrderDto> WipWorkOrders { get; init; } = [];
    public IReadOnlyList<GenealogyShippedDeliveryDto> ShippedDeliveries { get; init; } = [];
}

public sealed class RecallFreezeRequest
{
    public long? MaterialId { get; set; }
    public string? LotNo { get; set; }
    public string? BarcodeCode { get; set; }
    public string? Reason { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class RecallFreezeItemDto
{
    public long? LockId { get; init; }
    public long BalanceId { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal FrozenQty { get; init; }
}

public sealed class RecallFreezeResultDto
{
    public long? PostingId { get; init; }
    public bool Duplicated { get; init; }
    public int FrozenCount { get; init; }
    public decimal TotalFrozenQty { get; init; }
    public decimal AlreadyLockedQty { get; init; }
    public string Message { get; init; } = string.Empty;
    public IReadOnlyList<RecallFreezeItemDto> Items { get; init; } = [];
}
