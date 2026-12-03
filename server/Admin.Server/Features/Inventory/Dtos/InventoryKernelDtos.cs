using Admin.Server.Features.Barcode.Services;
using Admin.Server.Features.Inventory.Entities;

namespace Admin.Server.Features.Inventory.Dtos;

/// <summary>
/// 库存记账维度键（物料 + 仓库 + 库位 + 批号，Spec §11.3）。
/// </summary>
public sealed record InventoryDimensionKey(
    long MaterialId,
    long WarehouseId,
    long LocationId,
    string? LotNo = null) : IComparable<InventoryDimensionKey>
{
    public string NormalizedLotNo => InventoryLotHelper.NormalizeLotNo(LotNo);

    public InventoryDimensionKey Normalize()
        => new(MaterialId, WarehouseId, LocationId, NormalizedLotNo);

    public int CompareTo(InventoryDimensionKey? other)
    {
        if (other is null) return 1;
        var cmp = MaterialId.CompareTo(other.MaterialId);
        if (cmp != 0) return cmp;
        cmp = WarehouseId.CompareTo(other.WarehouseId);
        if (cmp != 0) return cmp;
        cmp = LocationId.CompareTo(other.LocationId);
        if (cmp != 0) return cmp;
        return string.Compare(
            InventoryLotHelper.NormalizeLotNo(LotNo),
            InventoryLotHelper.NormalizeLotNo(other.LotNo),
            StringComparison.Ordinal);
    }
}

/// <summary>
/// 过账指令携带的条码明细规格（Qty 为空时表示使用条码整码数量）。
/// </summary>
public sealed record BarcodePostingSpec(
    long BarcodeId,
    decimal? Qty = null);

/// <summary>
/// 单条过账内核指令（Spec §11.7）。
/// </summary>
public sealed class PostingCommand
{
    public string CommandType { get; set; } = string.Empty;
    public InventoryDimensionKey? Key { get; set; }
    public InventoryDimensionKey? ToKey { get; set; }
    public decimal Qty { get; set; }
    public string? ChangeType { get; set; }
    public string? TargetChangeType { get; set; }
    public string? LockReason { get; set; }
    public string? DetailReason { get; set; }
    public List<string>? FromLockReasons { get; set; }
    public long? LockId { get; set; }
    public long? ToWarehouseId { get; set; }
    public long? InTransitId { get; set; }
    public long? OriginalPostingId { get; set; }
    public long? SourceLineId { get; set; }
    public string? QualityStatus { get; set; }
    public bool IsScrap { get; set; }
    public List<BarcodePostingSpec>? Barcodes { get; set; }
    public List<long>? BarcodeIds { get; set; }
    public DateTime? ExpireDate { get; set; }
    public long? ConsumeReservationId { get; set; }
    public string? ConsumeReservationSourcePage { get; set; }
    public long? ConsumeReservationSourceId { get; set; }
    public long? ConsumeReservationSourceLineId { get; set; }
    public string? Remark { get; set; }

    public IReadOnlyList<BarcodePostingSpec> GetEffectiveBarcodes()
    {
        if (Barcodes is { Count: > 0 })
        {
            return Barcodes;
        }

        if (BarcodeIds is { Count: > 0 })
        {
            return BarcodeIds.Select(id => new BarcodePostingSpec(id)).ToList();
        }

        return [];
    }

    public static PostingCommand In(
        InventoryDimensionKey key,
        decimal qty,
        string changeType,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        string? lockReason = null,
        string? detailReason = null,
        long? sourceLineId = null,
        string? qualityStatus = null,
        string? remark = null,
        DateTime? expireDate = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.In,
            Key = key,
            Qty = qty,
            ChangeType = changeType,
            Barcodes = barcodes?.ToList(),
            LockReason = lockReason,
            DetailReason = detailReason,
            SourceLineId = sourceLineId,
            QualityStatus = qualityStatus,
            ExpireDate = expireDate,
            Remark = remark
        };

    public static PostingCommand Out(
        InventoryDimensionKey key,
        decimal qty,
        string changeType,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        IReadOnlyList<string>? fromLockReasons = null,
        long? sourceLineId = null,
        bool isScrap = false,
        string? remark = null,
        long? consumeReservationId = null,
        string? consumeReservationSourcePage = null,
        long? consumeReservationSourceId = null,
        long? consumeReservationSourceLineId = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.Out,
            Key = key,
            Qty = qty,
            ChangeType = changeType,
            Barcodes = barcodes?.ToList(),
            FromLockReasons = fromLockReasons?.ToList(),
            SourceLineId = sourceLineId,
            IsScrap = isScrap,
            ConsumeReservationId = consumeReservationId,
            ConsumeReservationSourcePage = consumeReservationSourcePage,
            ConsumeReservationSourceId = consumeReservationSourceId,
            ConsumeReservationSourceLineId = consumeReservationSourceLineId,
            Remark = remark
        };

    public static PostingCommand Move(
        InventoryDimensionKey fromKey,
        InventoryDimensionKey toKey,
        decimal qty,
        string? changeType = null,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        string? targetChangeType = null,
        long? sourceLineId = null,
        string? remark = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.Move,
            Key = fromKey,
            ToKey = toKey,
            Qty = qty,
            ChangeType = changeType,
            TargetChangeType = targetChangeType,
            Barcodes = barcodes?.ToList(),
            SourceLineId = sourceLineId,
            Remark = remark
        };

    public static PostingCommand TransitOut(
        InventoryDimensionKey fromKey,
        long toWarehouseId,
        decimal qty,
        string? changeType = InventoryChangeTypes.TransferOut,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        long? sourceLineId = null,
        string? remark = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.TransitOut,
            Key = fromKey,
            ToWarehouseId = toWarehouseId,
            Qty = qty,
            ChangeType = changeType,
            Barcodes = barcodes?.ToList(),
            SourceLineId = sourceLineId,
            Remark = remark
        };

    public static PostingCommand TransitIn(
        InventoryDimensionKey toKey,
        decimal qty,
        long? inTransitId = null,
        string? changeType = InventoryChangeTypes.TransferIn,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        long? sourceLineId = null,
        string? qualityStatus = null,
        string? remark = null,
        DateTime? expireDate = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.TransitIn,
            Key = toKey,
            InTransitId = inTransitId,
            Qty = qty,
            ChangeType = changeType,
            Barcodes = barcodes?.ToList(),
            SourceLineId = sourceLineId,
            QualityStatus = qualityStatus,
            ExpireDate = expireDate,
            Remark = remark
        };

    public static PostingCommand Lock(
        InventoryDimensionKey key,
        decimal qty,
        string lockReason,
        string? detailReason = null,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        string? qualityStatus = null,
        string? remark = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.Lock,
            Key = key,
            Qty = qty,
            LockReason = lockReason,
            DetailReason = detailReason,
            Barcodes = barcodes?.ToList(),
            QualityStatus = qualityStatus,
            Remark = remark
        };

    public static PostingCommand Unlock(
        InventoryDimensionKey key,
        decimal qty,
        long? lockId = null,
        string? lockReason = null,
        string? detailReason = null,
        IReadOnlyList<BarcodePostingSpec>? barcodes = null,
        string? qualityStatus = null,
        string? remark = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.Unlock,
            Key = key,
            Qty = qty,
            LockId = lockId,
            LockReason = lockReason,
            DetailReason = detailReason,
            Barcodes = barcodes?.ToList(),
            QualityStatus = qualityStatus,
            Remark = remark
        };

    public static PostingCommand Reverse(
        long originalPostingId,
        string? remark = null)
        => new()
        {
            CommandType = InventoryPostingCommandTypes.Reverse,
            OriginalPostingId = originalPostingId,
            Remark = remark
        };
}

/// <summary>
/// 批量过账请求（Spec §11.7）。
/// </summary>
public sealed class PostingBatchRequest
{
    public string IdempotencyKey { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public long SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public string? SourceNo { get; set; }
    public string Action { get; set; } = string.Empty;
    public int SeqNo { get; set; } = 1;
    public long? AllowedStocktakeId { get; set; }
    public DateTime? OccurredAt { get; set; }
    public string? Remark { get; set; }
    public List<PostingCommand> Commands { get; set; } = [];
}

/// <summary>锁定消耗明细（用于冲销精确回滚）。</summary>
public sealed record PostingLockConsumption(long LockId, decimal Qty);

/// <summary>预留消耗明细（用于冲销精确恢复）。</summary>
public sealed record PostingReservationConsumption(long ReservationId, decimal Qty);

/// <summary>过账条码前后状态快照（用于冲销精确恢复条码状态）。</summary>
public sealed record PostingBarcodeSnapshot(
    long OriginalBarcodeId,
    long? SplitChildBarcodeId,
    decimal Qty,
    string BeforeFlowStatus,
    string BeforeQualityStatus,
    long? BeforeWarehouseId,
    long? BeforeLocationId,
    long? BeforeContainerId);

/// <summary>
/// 单条过账指令执行结果。
/// </summary>
public sealed class PostingCommandResult
{
    public int CommandIndex { get; init; }
    public string CommandType { get; init; } = string.Empty;
    public IReadOnlyList<long> LedgerIds { get; init; } = [];
    public long? LockId { get; init; }
    public IReadOnlyList<long> AffectedLockIds { get; init; } = [];
    public long? InTransitId { get; init; }
    public long? ReversedPostingId { get; init; }
    public decimal? BalanceAfter { get; init; }
    public decimal? LockedAfter { get; init; }
    public decimal? ReservedAfter { get; init; }
    public IReadOnlyList<BarcodePostingResult> BarcodeResults { get; init; } = [];
    public IReadOnlyList<PostingLockConsumption> ConsumedLocks { get; init; } = [];
    public IReadOnlyList<PostingReservationConsumption> ConsumedReservations { get; init; } = [];
    public IReadOnlyList<PostingBarcodeSnapshot> BarcodeSnapshots { get; init; } = [];
}

/// <summary>
/// 批量过账执行结果。
/// </summary>
public sealed class PostingBatchResult
{
    public long PostingId { get; init; }
    public string IdempotencyKey { get; init; } = string.Empty;
    public bool Duplicated { get; init; }
    public DateTime PostedAt { get; init; }
    public string? TraceId { get; init; }
    public IReadOnlyList<PostingCommandResult> CommandResults { get; init; } = [];

    public PostingBatchResult AsDuplicatedReplay()
        => new()
        {
            PostingId = PostingId,
            IdempotencyKey = IdempotencyKey,
            Duplicated = true,
            PostedAt = PostedAt,
            TraceId = TraceId,
            CommandResults = CommandResults
        };
}
