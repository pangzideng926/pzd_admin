using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Inventory.Entities;

/// <summary>
/// 现存量实体（<c>inv_balance</c>，Spec §11.3）。
/// 唯一索引：<c>uq_inv_balance_dim(tenant_id, material_id, warehouse_id, location_id, lot_no) WHERE is_deleted = 0</c>。
/// 列名 <c>tenant_id / is_deleted / material_id / on_hand / locked</c> 兼容 <c>DefaultMaterialControlTypeChangeGuard</c>。
/// </summary>
[SugarTable("inv_balance")]
public class InvBalance : EntityBase
{
    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    /// <summary>批号（非批号物料规范为空串 ""，不可 null 以保证唯一索引生效）。</summary>
    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "on_hand", Length = 18, DecimalDigits = 6)]
    public decimal OnHand { get; set; }

    [SugarColumn(ColumnName = "locked", Length = 18, DecimalDigits = 6)]
    public decimal Locked { get; set; }

    [SugarColumn(ColumnName = "reserved", Length = 18, DecimalDigits = 6, DefaultValue = "0")]
    public decimal Reserved { get; set; }

    [SugarColumn(ColumnName = "needs_check")]
    public bool NeedsCheck { get; set; }

    [SugarColumn(ColumnName = "first_in_date", IsNullable = true)]
    public DateTime? FirstInDate { get; set; }

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    /// <summary>可用量计算属性：在库 − 锁定 − 预留。</summary>
    [SugarColumn(IsIgnore = true)]
    public decimal Available => OnHand - Locked - Reserved;
}

/// <summary>
/// 库存流水实体（<c>inv_ledger</c>，Spec §11.4）。只追加，严禁更新或删除。
/// </summary>
[SugarTable("inv_ledger")]
public class InvLedger : EntityBase
{
    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "change_type", Length = 64)]
    public string ChangeType { get; set; } = string.Empty;

    /// <summary>方向：in / out。</summary>
    [SugarColumn(ColumnName = "direction", Length = 16)]
    public string Direction { get; set; } = InventoryDirections.In;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "balance_after", Length = 18, DecimalDigits = 6)]
    public decimal BalanceAfter { get; set; }

    [SugarColumn(ColumnName = "locked_after", Length = 18, DecimalDigits = 6)]
    public decimal LockedAfter { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "posting_id")]
    public long PostingId { get; set; }

    [SugarColumn(ColumnName = "reversal_of_id", IsNullable = true)]
    public long? ReversalOfId { get; set; }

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
/// 库存流水条码明细实体（<c>inv_ledger_barcode</c>，Spec §11.4）。
/// </summary>
[SugarTable("inv_ledger_barcode")]
public class InvLedgerBarcode : EntityBase
{
    [SugarColumn(ColumnName = "ledger_id")]
    public long LedgerId { get; set; }

    [SugarColumn(ColumnName = "barcode_id")]
    public long BarcodeId { get; set; }

    [SugarColumn(ColumnName = "barcode_code", Length = 64)]
    public string BarcodeCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "container_id", IsNullable = true)]
    public long? ContainerId { get; set; }
}

/// <summary>
/// 仓间调拨在途记录实体（<c>inv_in_transit</c>，Spec §11.2 / §11.7）。
/// </summary>
[SugarTable("inv_in_transit")]
public class InvInTransit : EntityBase
{
    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "from_warehouse_id")]
    public long FromWarehouseId { get; set; }

    [SugarColumn(ColumnName = "from_location_id")]
    public long FromLocationId { get; set; }

    [SugarColumn(ColumnName = "to_warehouse_id")]
    public long ToWarehouseId { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "confirmed_qty", Length = 18, DecimalDigits = 6)]
    public decimal ConfirmedQty { get; set; }

    [SugarColumn(ColumnName = "barcode_ids_json", ColumnDataType = "text", IsNullable = true)]
    public string? BarcodeIdsJson { get; set; }

    /// <summary>在途状态：open / partial / closed / reversed。</summary>
    [SugarColumn(ColumnName = "status", Length = 16)]
    public string Status { get; set; } = InventoryInTransitStatuses.Open;

    [SugarColumn(ColumnName = "dispatched_at")]
    public DateTime DispatchedAt { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }
}

/// <summary>
/// 库存锁定实体（<c>inv_lock</c>，Spec §11.6）。
/// </summary>
[SugarTable("inv_lock")]
public class InvLock : EntityBase
{
    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "released_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReleasedQty { get; set; }

    /// <summary>锁定原因：qc_pending / qc_unqualified / admin_freeze / other。</summary>
    [SugarColumn(ColumnName = "reason", Length = 32)]
    public string Reason { get; set; } = InventoryLockReasons.Other;

    [SugarColumn(ColumnName = "detail_reason", Length = 500, IsNullable = true)]
    public string? DetailReason { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "locked_by")]
    public long LockedBy { get; set; }

    [SugarColumn(ColumnName = "locked_at")]
    public DateTime LockedAt { get; set; }

    [SugarColumn(ColumnName = "released_by", IsNullable = true)]
    public long? ReleasedBy { get; set; }

    [SugarColumn(ColumnName = "released_at", IsNullable = true)]
    public DateTime? ReleasedAt { get; set; }

    /// <summary>锁定状态：active / partial / released。</summary>
    [SugarColumn(ColumnName = "status", Length = 16)]
    public string Status { get; set; } = InventoryLockStatuses.Active;
}

/// <summary>
/// 过账幂等记录实体（<c>inv_posting</c>，Spec §11.7）。
/// 唯一索引：<c>(tenant_id, idempotency_key) WHERE is_deleted = 0</c>。
/// </summary>
[SugarTable("inv_posting")]
public class InvPosting : EntityBase
{
    [SugarColumn(ColumnName = "idempotency_key", Length = 128)]
    public string IdempotencyKey { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "action", Length = 64)]
    public string Action { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "seq_no")]
    public int SeqNo { get; set; } = 1;

    [SugarColumn(ColumnName = "commands_json", ColumnDataType = "text")]
    public string CommandsJson { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "result_json", ColumnDataType = "text")]
    public string ResultJson { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_reversed")]
    public bool IsReversed { get; set; }

    [SugarColumn(ColumnName = "reversed_by_posting_id", IsNullable = true)]
    public long? ReversedByPostingId { get; set; }

    [SugarColumn(ColumnName = "posted_at")]
    public DateTime PostedAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }
}

/// <summary>
/// 盘点冻结实体（<c>inv_freeze</c>，Spec §11.9）。
/// 列名严格兼容 <c>DefaultLocationFreezeChecker</c> 查询 <c>tenant_id / is_deleted / status / warehouse_id / location_id</c>。
/// </summary>
[SugarTable("inv_freeze")]
public class InvFreeze : EntityBase
{
    [SugarColumn(ColumnName = "stocktake_id")]
    public long StocktakeId { get; set; }

    [SugarColumn(ColumnName = "stocktake_no", Length = 64)]
    public string StocktakeNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    /// <summary>库位 ID（整仓冻结时为空，抽盘冻结到库位）。</summary>
    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    /// <summary>状态：1=冻结 / 0=解冻。</summary>
    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = InventoryFreezeStatuses.Frozen;

    [SugarColumn(ColumnName = "frozen_by")]
    public long FrozenBy { get; set; }

    [SugarColumn(ColumnName = "frozen_at")]
    public DateTime FrozenAt { get; set; }

    [SugarColumn(ColumnName = "unfrozen_by", IsNullable = true)]
    public long? UnfrozenBy { get; set; }

    [SugarColumn(ColumnName = "unfrozen_at", IsNullable = true)]
    public DateTime? UnfrozenAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 先进先出越序记录实体（<c>inv_fifo_violation</c>，Spec §11.8）。
/// </summary>
[SugarTable("inv_fifo_violation")]
public class InvFifoViolation : EntityBase
{
    [SugarColumn(ColumnName = "doc_page", Length = 64)]
    public string DocPage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "doc_id")]
    public long DocId { get; set; }

    [SugarColumn(ColumnName = "doc_no", Length = 64, IsNullable = true)]
    public string? DocNo { get; set; }

    [SugarColumn(ColumnName = "doc_line_id", IsNullable = true)]
    public long? DocLineId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "skipped_lots_json", ColumnDataType = "text")]
    public string SkippedLotsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "actual_lot_no", Length = 64)]
    public string ActualLotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "actual_qty", Length = 18, DecimalDigits = 6)]
    public decimal ActualQty { get; set; }

    [SugarColumn(ColumnName = "fifo_level", Length = 32)]
    public string FifoLevel { get; set; } = InventoryFifoLevels.Warn;

    [SugarColumn(ColumnName = "reason", Length = 500, IsNullable = true)]
    public string? Reason { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    [SugarColumn(ColumnName = "authorized_by", IsNullable = true)]
    public long? AuthorizedBy { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }
}

/// <summary>
/// 一致性核对结果实体（<c>inv_check_result</c>，Spec §11.3）。
/// </summary>
[SugarTable("inv_check_result")]
public class InvCheckResult : EntityBase
{
    [SugarColumn(ColumnName = "run_id", Length = 64)]
    public string RunId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "check_date")]
    public DateTime CheckDate { get; set; }

    /// <summary>核对规则编号：C-01 .. C-04。</summary>
    [SugarColumn(ColumnName = "rule_code", Length = 16)]
    public string RuleCode { get; set; } = InventoryCheckRules.C01;

    /// <summary>核对结果状态：pass / mismatch。</summary>
    [SugarColumn(ColumnName = "status", Length = 16)]
    public string Status { get; set; } = InventoryCheckStatuses.Pass;

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id", IsNullable = true)]
    public long? WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64, IsNullable = true)]
    public string? LotNo { get; set; }

    [SugarColumn(ColumnName = "balance_qty", Length = 18, DecimalDigits = 6)]
    public decimal BalanceQty { get; set; }

    [SugarColumn(ColumnName = "actual_qty", Length = 18, DecimalDigits = 6)]
    public decimal ActualQty { get; set; }

    [SugarColumn(ColumnName = "diff_qty", Length = 18, DecimalDigits = 6)]
    public decimal DiffQty { get; set; }

    /// <summary>差异类型：matched / balance_over / balance_short / invariant_violation / transit_over / transit_short / transit_invalid。</summary>
    [SugarColumn(ColumnName = "diff_type", Length = 32, IsNullable = true)]
    public string? DiffType { get; set; }

    [SugarColumn(ColumnName = "marked_needs_check")]
    public bool MarkedNeedsCheck { get; set; }

    [SugarColumn(ColumnName = "checked_at")]
    public DateTime CheckedAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "detail_message", Length = 500, IsNullable = true)]
    public string? DetailMessage { get; set; }
}

/// <summary>
/// 库存预留实体（<c>inv_reservation</c>，S1 B1-01）。
/// </summary>
[SugarTable("inv_reservation")]
public class InvReservation : EntityBase
{
    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "reserved_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReservedQty { get; set; }

    [SugarColumn(ColumnName = "consumed_qty", Length = 18, DecimalDigits = 6)]
    public decimal ConsumedQty { get; set; }

    [SugarColumn(ColumnName = "released_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReleasedQty { get; set; }

    /// <summary>预留状态：active / consumed / released / expired。</summary>
    [SugarColumn(ColumnName = "status", Length = 16)]
    public string Status { get; set; } = InventoryReservationStatuses.Active;

    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "expires_at", IsNullable = true)]
    public DateTime? ExpiresAt { get; set; }

    [SugarColumn(ColumnName = "reserved_by")]
    public long ReservedBy { get; set; }

    [SugarColumn(ColumnName = "reserved_at")]
    public DateTime ReservedAt { get; set; }

    [SugarColumn(ColumnName = "released_by", IsNullable = true)]
    public long? ReleasedBy { get; set; }

    [SugarColumn(ColumnName = "released_at", IsNullable = true)]
    public DateTime? ReleasedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    /// <summary>当前未消耗且未释放的剩余数量。</summary>
    [SugarColumn(IsIgnore = true)]
    public decimal RemainingQty => Math.Max(0m, ReservedQty - ConsumedQty - ReleasedQty);
}
