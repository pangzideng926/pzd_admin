using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Entities;

namespace Admin.Server.Features.Inventory.Dtos;

// ==================== 现存量 & 下钻 ====================

/// <summary>现存量分页查询参数（Spec §11.10）。</summary>
public sealed class InventoryBalancePageQuery : PageQuery
{
    public long? MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public bool BelowSafetyOnly { get; set; }
    public bool NeedsCheckOnly { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>现存量列表 DTO。</summary>
public sealed class InvBalanceDto
{
    public long Id { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string ControlType { get; init; } = string.Empty;
    public long UomId { get; init; }
    public string? UomName { get; init; }
    public decimal SafetyStock { get; init; }
    public bool IsBelowSafety { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal OnHand { get; init; }
    public decimal Locked { get; init; }
    public decimal Reserved { get; init; }
    public decimal Available { get; init; }
    public decimal InTransitQty { get; init; }
    public bool NeedsCheck { get; init; }
    public DateTime? FirstInDate { get; init; }
    public DateTime? ExpireDate { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>现存量下钻明细 DTO（关联条码、有效锁定与有效预留）。</summary>
public sealed class InvBalanceDrilldownDto
{
    public InvBalanceDto Balance { get; init; } = new();
    public IReadOnlyList<BcBarcodeDto> Barcodes { get; init; } = [];
    public IReadOnlyList<InvLockDto> Locks { get; init; } = [];
    public IReadOnlyList<InvReservationDto> Reservations { get; init; } = [];
}

// ==================== 库存流水 ====================

/// <summary>库存流水分页查询参数（Spec §11.4 / §11.10）。</summary>
public sealed class InventoryLedgerPageQuery : PageQuery
{
    public long? MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public string? ChangeType { get; set; }
    public string? Direction { get; set; }
    public string? SourcePage { get; set; }
    public string? SourceNo { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>库存流水条码明细 DTO。</summary>
public sealed class InvLedgerBarcodeDto
{
    public long Id { get; init; }
    public long BarcodeId { get; init; }
    public string BarcodeCode { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public long? ContainerId { get; init; }
    public string? ContainerCode { get; init; }
}

/// <summary>库存流水 DTO。</summary>
public sealed class InvLedgerDto
{
    public long Id { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public string ChangeType { get; init; } = string.Empty;
    public string ChangeTypeName { get; init; } = string.Empty;
    public string Direction { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public decimal BalanceAfter { get; init; }
    public decimal LockedAfter { get; init; }
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public string? SourceNo { get; init; }
    public long PostingId { get; init; }
    public long? ReversalOfId { get; init; }
    public IReadOnlyList<long> ReversedByLedgerIds { get; init; } = [];
    public long OperatorId { get; init; }
    public string? OperatorName { get; init; }
    public DateTime OccurredAt { get; init; }
    public string? TraceId { get; init; }
    public string? Remark { get; init; }
    public IReadOnlyList<InvLedgerBarcodeDto> Barcodes { get; init; } = [];
}

// ==================== 锁定管理 ====================

/// <summary>库存锁定分页查询参数（Spec §11.6）。</summary>
public sealed class InventoryLockPageQuery : PageQuery
{
    public long? MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public string? Status { get; set; }
    public string? Reason { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>库存锁定 DTO。</summary>
public sealed class InvLockDto
{
    public long Id { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public decimal ReleasedQty { get; init; }
    public decimal RemainingQty { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string? DetailReason { get; init; }
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public string? SourceNo { get; init; }
    public string? LockedByName { get; init; }
    public DateTime LockedAt { get; init; }
    public string? ReleasedByName { get; init; }
    public DateTime? ReleasedAt { get; init; }
    public string Status { get; init; } = string.Empty;
}

/// <summary>手动加锁请求。</summary>
public sealed class CreateInventoryLockRequest
{
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public string Reason { get; set; } = InventoryLockReasons.AdminFreeze;
    public string? DetailReason { get; set; }
    public string? IdempotencyKey { get; set; }
}

/// <summary>手动解锁请求。</summary>
public sealed class UnlockInventoryRequest
{
    public decimal Qty { get; set; }
    public string? Reason { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
}

// ==================== FIFO 推荐 & 越序记录 ====================

/// <summary>FIFO 推荐查询参数（Spec §11.8）。</summary>
public sealed class FifoRecommendQuery
{
    public long MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public decimal? RequiredQty { get; set; }
    public bool IncludeBarcodes { get; set; } = true;
    public long? IncludeReservationId { get; set; }
    public string? IncludeReservationSourcePage { get; set; }
    public long? IncludeReservationSourceId { get; set; }
    public long? IncludeReservationSourceLineId { get; set; }
}

/// <summary>FIFO 推荐条码候选项。</summary>
public sealed class FifoCandidateBarcodeDto
{
    public long BarcodeId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Kind { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public long? ContainerId { get; init; }
    public string? ContainerCode { get; init; }
    public DateTime? InDate { get; init; }
    public DateTime? ProduceDate { get; init; }
    public DateTime? ExpireDate { get; init; }
    public string QualityStatus { get; init; } = string.Empty;
}

/// <summary>FIFO 推荐维度候选项。</summary>
public sealed class FifoCandidateDto
{
    public long BalanceId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal OnHand { get; init; }
    public decimal Locked { get; init; }
    public decimal Reserved { get; init; }
    public decimal Available { get; init; }
    public DateTime? FirstInDate { get; init; }
    public DateTime? ProduceDate { get; init; }
    public DateTime? ExpireDate { get; init; }
    public decimal RecommendedQty { get; init; }
    public IReadOnlyList<FifoCandidateBarcodeDto> Barcodes { get; init; } = [];
}

/// <summary>FIFO 推荐响应。</summary>
public sealed class FifoRecommendResultDto
{
    public long MaterialId { get; init; }
    public string FifoLevel { get; init; } = InventoryFifoLevels.None;
    public string FifoOrder { get; init; } = "in_date";
    public decimal TotalAvailable { get; init; }
    public IReadOnlyList<FifoCandidateDto> Candidates { get; init; } = [];
}

/// <summary>FIFO 被跳过批次快照。</summary>
public sealed class FifoSkippedLotDto
{
    public string LotNo { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public decimal Available { get; init; }
    public DateTime? FirstInDate { get; init; }
    public DateTime? ProduceDate { get; init; }
    public DateTime? ExpireDate { get; init; }
}

/// <summary>FIFO 越序校验请求。</summary>
public sealed class FifoValidationRequest
{
    public string DocPage { get; set; } = string.Empty;
    public long DocId { get; set; }
    public string? DocNo { get; set; }
    public long? DocLineId { get; set; }
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public string? ActualLotNo { get; set; }
    public decimal ActualQty { get; set; }
    public bool AllowFifoOverride { get; set; }
    public string? OverrideReason { get; set; }
    public long? AuthorizedByUserId { get; set; }
    public long? IncludeReservationId { get; set; }
    public string? IncludeReservationSourcePage { get; set; }
    public long? IncludeReservationSourceId { get; set; }
    public long? IncludeReservationSourceLineId { get; set; }
}

/// <summary>FIFO 越序校验结果。</summary>
public sealed class FifoValidationResultDto
{
    public bool Passed { get; init; }
    public string FifoLevel { get; init; } = InventoryFifoLevels.None;
    public string FifoOrder { get; init; } = "in_date";
    public bool HasViolation { get; init; }
    public long? ViolationId { get; init; }
    public IReadOnlyList<FifoSkippedLotDto> SkippedLots { get; init; } = [];
    public string? Message { get; init; }
}

/// <summary>FIFO 越序记录分页查询参数。</summary>
public sealed class InventoryFifoViolationPageQuery : PageQuery
{
    public long? MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public string? DocPage { get; set; }
    public string? DocNo { get; set; }
    public string? FifoLevel { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>FIFO 越序记录 DTO。</summary>
public sealed class InvFifoViolationDto
{
    public long Id { get; init; }
    public string DocPage { get; init; } = string.Empty;
    public long DocId { get; init; }
    public string? DocNo { get; init; }
    public long? DocLineId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string SkippedLotsJson { get; init; } = "[]";
    public string ActualLotNo { get; init; } = string.Empty;
    public decimal ActualQty { get; init; }
    public string FifoLevel { get; init; } = string.Empty;
    public string? Reason { get; init; }
    public long OperatorId { get; init; }
    public string? OperatorName { get; init; }
    public long? AuthorizedBy { get; init; }
    public string? AuthorizedByName { get; init; }
    public DateTime OccurredAt { get; init; }
    public string? TraceId { get; init; }
}

// ==================== 一致性核对 ====================

/// <summary>一致性核对记录分页查询参数（Spec §11.3）。</summary>
public sealed class InventoryCheckPageQuery : PageQuery
{
    public string? RunId { get; set; }
    public string? RuleCode { get; set; }
    public string? Status { get; set; }
    public long? MaterialId { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>一致性核对结果 DTO。</summary>
public sealed class InvCheckResultDto
{
    public long Id { get; init; }
    public string RunId { get; init; } = string.Empty;
    public DateTime CheckDate { get; init; }
    public string RuleCode { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public long? MaterialId { get; init; }
    public string? MaterialCode { get; init; }
    public string? MaterialName { get; init; }
    public long? WarehouseId { get; init; }
    public string? WarehouseName { get; init; }
    public long? LocationId { get; init; }
    public string? LocationCode { get; init; }
    public string? LotNo { get; init; }
    public decimal BalanceQty { get; init; }
    public decimal ActualQty { get; init; }
    public decimal DiffQty { get; init; }
    /// <summary>差异类型：matched / balance_over / balance_short / invariant_violation / transit_over / transit_short / transit_invalid。</summary>
    public string? DiffType { get; init; }
    public bool MarkedNeedsCheck { get; init; }
    public DateTime CheckedAt { get; init; }
    public string? TraceId { get; init; }
    public string? DetailMessage { get; init; }
}

/// <summary>执行一次全量一致性核对摘要响应。</summary>
public sealed class InvCheckRunSummaryDto
{
    public string RunId { get; init; } = string.Empty;
    public DateTime CheckedAt { get; init; }
    public int TotalChecked { get; init; }
    public int MismatchCount { get; init; }
    public int NeedsCheckMarkedCount { get; init; }
    public IReadOnlyList<InvCheckResultDto> Results { get; init; } = [];
}

// ==================== 库存追溯 ====================

/// <summary>库存追溯查询参数（Spec §11.10）。</summary>
public sealed class InventoryTraceQuery
{
    public string Direction { get; set; } = "backward";
    public long? MaterialId { get; set; }
    public string? LotNo { get; set; }
    public string? BarcodeCode { get; set; }
    public string? DocPage { get; set; }
    public string? DocNo { get; set; }
}

/// <summary>追溯链路节点 DTO。</summary>
public sealed class InvTraceNodeDto
{
    public string NodeId { get; init; } = string.Empty;
    public string NodeType { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string? DocPage { get; init; }
    public long? DocId { get; init; }
    public string? DocNo { get; init; }
    public string? Status { get; init; }
    public DateTime? Timestamp { get; init; }
    public string? TraceId { get; init; }
    public string? BrokenReason { get; init; }
}

/// <summary>追溯链路边 DTO。</summary>
public sealed class InvTraceEdgeDto
{
    public string FromNodeId { get; init; } = string.Empty;
    public string ToNodeId { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
}

/// <summary>库存追溯图结果 DTO。</summary>
public sealed class InvTraceResultDto
{
    public string Direction { get; init; } = "backward";
    public bool HasBrokenLink { get; init; }
    public string? BrokenSummary { get; init; }
    public IReadOnlyList<InvTraceNodeDto> Nodes { get; init; } = [];
    public IReadOnlyList<InvTraceEdgeDto> Edges { get; init; } = [];
}

// ==================== 通用出入移执行（IStockExecution） ====================

/// <summary>移库/调拨执行模式。</summary>
public static class StockMoveKinds
{
    public const string Move = "move";
    public const string TransitOut = "transit_out";
    public const string TransitIn = "transit_in";
}

/// <summary>通用入库执行行。</summary>
public sealed class StockInboundLine
{
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public decimal Qty { get; set; }
    public long? UomId { get; set; }
    public string? LotNo { get; set; }
    public string? LockReason { get; set; }
    public string? DetailReason { get; set; }
    public string? QualityStatus { get; set; }
    public List<long>? BarcodeIds { get; set; }
    public List<string>? BarcodeCodes { get; set; }
    public List<string>? ContainerCodes { get; set; }
    public List<BarcodePostingSpec>? Barcodes { get; set; }
    public long? SourceLineId { get; set; }
    public DateTime? ProduceDate { get; set; }
    public DateTime? ExpireDate { get; set; }
    public string? Remark { get; set; }
}

/// <summary>通用入库执行请求（Spec §11.5）。</summary>
public sealed class StockInboundRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public string? SourceNo { get; set; }
    public string Action { get; set; } = "inbound";
    public string ChangeType { get; set; } = InventoryChangeTypes.PurchaseInbound;
    public long? AllowedStocktakeId { get; set; }
    public DateTime? OccurredAt { get; set; }
    public string? Remark { get; set; }
    public List<StockInboundLine> Lines { get; set; } = [];
}

/// <summary>通用出库执行行。</summary>
public sealed class StockOutboundLine
{
    public long MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public decimal Qty { get; set; }
    public long? UomId { get; set; }
    public string? LotNo { get; set; }
    public List<string>? FromLockReasons { get; set; }
    public bool IsScrap { get; set; }
    public List<long>? BarcodeIds { get; set; }
    public List<string>? BarcodeCodes { get; set; }
    public List<string>? ContainerCodes { get; set; }
    public List<BarcodePostingSpec>? Barcodes { get; set; }
    public long? SourceLineId { get; set; }
    public bool AllowFifoOverride { get; set; }
    public string? OverrideReason { get; set; }
    public long? AuthorizedByUserId { get; set; }
    public long? ConsumeReservationId { get; set; }
    public string? ConsumeReservationSourcePage { get; set; }
    public long? ConsumeReservationSourceId { get; set; }
    public long? ConsumeReservationSourceLineId { get; set; }
    public string? Remark { get; set; }
}

/// <summary>通用出库执行请求（Spec §11.5）。</summary>
public sealed class StockOutboundRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public string? SourceNo { get; set; }
    public string Action { get; set; } = "outbound";
    public string ChangeType { get; set; } = InventoryChangeTypes.SalesOutbound;
    public long? AllowedStocktakeId { get; set; }
    public DateTime? OccurredAt { get; set; }
    public string? Remark { get; set; }
    public List<StockOutboundLine> Lines { get; set; } = [];
}

/// <summary>通用移库/调拨执行行。</summary>
public sealed class StockMoveLine
{
    public long MaterialId { get; set; }
    public long FromWarehouseId { get; set; }
    public long FromLocationId { get; set; }
    public long ToWarehouseId { get; set; }
    public long? ToLocationId { get; set; }
    public decimal Qty { get; set; }
    public long? UomId { get; set; }
    public string? LotNo { get; set; }
    public long? InTransitId { get; set; }
    public string? QualityStatus { get; set; }
    public List<long>? BarcodeIds { get; set; }
    public List<string>? BarcodeCodes { get; set; }
    public List<string>? ContainerCodes { get; set; }
    public List<BarcodePostingSpec>? Barcodes { get; set; }
    public long? SourceLineId { get; set; }
    public DateTime? ProduceDate { get; set; }
    public DateTime? ExpireDate { get; set; }
    public string? Remark { get; set; }
}

/// <summary>通用移库/调拨执行请求（Spec §11.5）。</summary>
public sealed class StockMoveRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public string? SourceNo { get; set; }
    public string Action { get; set; } = "move";
    public string MoveKind { get; set; } = StockMoveKinds.Move;
    public string? ChangeType { get; set; }
    public string? TargetChangeType { get; set; }
    public long? AllowedStocktakeId { get; set; }
    public DateTime? OccurredAt { get; set; }
    public string? Remark { get; set; }
    public List<StockMoveLine> Lines { get; set; } = [];
}

/// <summary>通用执行逐行返回结果。</summary>
public sealed class StockExecutionLineResult
{
    public int LineIndex { get; init; }
    public long? SourceLineId { get; init; }
    public long MaterialId { get; init; }
    public long WarehouseId { get; init; }
    public long LocationId { get; init; }
    public long? ToWarehouseId { get; init; }
    public long? ToLocationId { get; init; }
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public IReadOnlyList<long> LedgerIds { get; init; } = [];
    public long? LockId { get; init; }
    public long? InTransitId { get; init; }
    public IReadOnlyList<BarcodePostingResult> Barcodes { get; init; } = [];
}

/// <summary>通用入库/出库/移库执行返回结果。</summary>
public sealed class StockExecutionResult
{
    public long PostingId { get; init; }
    public string IdempotencyKey { get; init; } = string.Empty;
    public bool Duplicated { get; init; }
    public DateTime PostedAt { get; init; }
    public string? TraceId { get; init; }
    public IReadOnlyList<StockExecutionLineResult> Lines { get; init; } = [];
}

// ==================== 库存预留（S1 B1-01） ====================

/// <summary>建立库存预留请求。</summary>
public sealed class ReserveStockRequest
{
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public string? SourceNo { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? Remark { get; set; }
}

/// <summary>消耗库存预留请求。</summary>
public sealed class ConsumeReservationRequest
{
    public long? ReservationId { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
}

/// <summary>库存预留分页查询参数。</summary>
public sealed class InventoryReservationPageQuery : PageQuery
{
    public long? MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public string? Status { get; set; }
    public string? SourcePage { get; set; }
    public string? SourceNo { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>库存预留 DTO。</summary>
public sealed class InvReservationDto
{
    public long Id { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal ReservedQty { get; init; }
    public decimal ConsumedQty { get; init; }
    public decimal ReleasedQty { get; init; }
    public decimal RemainingQty { get; init; }
    public string Status { get; init; } = string.Empty;
    public string SourcePage { get; init; } = string.Empty;
    public long SourceId { get; init; }
    public long? SourceLineId { get; init; }
    public string? SourceNo { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public string? ReservedByName { get; init; }
    public DateTime ReservedAt { get; init; }
    public string? ReleasedByName { get; init; }
    public DateTime? ReleasedAt { get; init; }
    public string? Remark { get; init; }
}

/// <summary>手动释放库存预留请求。</summary>
public sealed class ReleaseInventoryReservationRequest
{
    public decimal? Qty { get; set; }
    public string? Remark { get; set; }
}

/// <summary>清理过期预留响应。</summary>
public sealed class ExpireInventoryReservationsResultDto
{
    public int ExpiredCount { get; init; }
}
