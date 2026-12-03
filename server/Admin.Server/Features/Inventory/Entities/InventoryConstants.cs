namespace Admin.Server.Features.Inventory.Entities;

/// <summary>库存流水方向（Spec §11.4）。</summary>
public static class InventoryDirections
{
    public const string In = "in";
    public const string Out = "out";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        In,
        Out
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Opposite(string direction)
        => string.Equals(direction?.Trim(), In, StringComparison.OrdinalIgnoreCase) ? Out : In;
}

/// <summary>库存变动类型（Spec §11.4：对应字典 <c>inv_change_type</c>）。</summary>
public static class InventoryChangeTypes
{
    public const string PurchaseInbound = "purchase_inbound";
    public const string TempReceiveInbound = "temp_receive_inbound";
    public const string InspectInbound = "inspect_inbound";
    public const string PurchaseReturnOutbound = "purchase_return_outbound";
    public const string SalesOutbound = "sales_outbound";
    public const string SalesReturnInbound = "sales_return_inbound";
    public const string OtherInbound = "other_inbound";
    public const string OtherOutbound = "other_outbound";
    public const string ScrapOutbound = "scrap_outbound";
    public const string ScrapTransferIn = "scrap_transfer_in";
    public const string MoveOut = "move_out";
    public const string MoveIn = "move_in";
    public const string TransferOut = "transfer_out";
    public const string TransferIn = "transfer_in";
    public const string StocktakeGain = "stocktake_gain";
    public const string StocktakeLoss = "stocktake_loss";
    public const string OpeningInbound = "opening_inbound";
    public const string ProductionIssueOutbound = "production_issue_outbound";
    public const string ProductionReturnInbound = "production_return_inbound";
    public const string ProductionBackflushOutbound = "production_backflush_outbound";
    public const string ProductionCompletionInbound = "production_completion_inbound";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        PurchaseInbound,
        TempReceiveInbound,
        InspectInbound,
        PurchaseReturnOutbound,
        SalesOutbound,
        SalesReturnInbound,
        OtherInbound,
        OtherOutbound,
        ScrapOutbound,
        ScrapTransferIn,
        MoveOut,
        MoveIn,
        TransferOut,
        TransferIn,
        StocktakeGain,
        StocktakeLoss,
        OpeningInbound,
        ProductionIssueOutbound,
        ProductionReturnInbound,
        ProductionBackflushOutbound,
        ProductionCompletionInbound
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>库存锁定原因（Spec §11.6）。</summary>
public static class InventoryLockReasons
{
    public const string QcPending = "qc_pending";
    public const string QcUnqualified = "qc_unqualified";
    public const string AdminFreeze = "admin_freeze";
    public const string Other = "other";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        QcPending,
        QcUnqualified,
        AdminFreeze,
        Other
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Other
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();

    public static bool IsQualityLock(string? reason)
        => string.Equals(reason?.Trim(), QcPending, StringComparison.OrdinalIgnoreCase)
           || string.Equals(reason?.Trim(), QcUnqualified, StringComparison.OrdinalIgnoreCase);
}

/// <summary>库存锁定状态。</summary>
public static class InventoryLockStatuses
{
    public const string Active = "active";
    public const string Partial = "partial";
    public const string Released = "released";
}

/// <summary>库存预留状态（S1 B1-01）。</summary>
public static class InventoryReservationStatuses
{
    public const string Active = "active";
    public const string Consumed = "consumed";
    public const string Released = "released";
    public const string Expired = "expired";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Active,
        Consumed,
        Released,
        Expired
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Active
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>仓间调拨在途状态。</summary>
public static class InventoryInTransitStatuses
{
    public const string Open = "open";
    public const string Partial = "partial";
    public const string Closed = "closed";
    public const string Reversed = "reversed";
}

/// <summary>盘点冻结状态（严格对齐 <c>DefaultLocationFreezeChecker</c> 查询条件：1=冻结 / 0=解冻）。</summary>
public static class InventoryFreezeStatuses
{
    public const int Unfrozen = 0;
    public const int Frozen = 1;
}

/// <summary>过账内核指令类型（Spec §11.7）。</summary>
public static class InventoryPostingCommandTypes
{
    public const string In = "in";
    public const string Out = "out";
    public const string Move = "move";
    public const string TransitOut = "transit_out";
    public const string TransitIn = "transit_in";
    public const string Lock = "lock";
    public const string Unlock = "unlock";
    public const string Reverse = "reverse";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        In,
        Out,
        Move,
        TransitOut,
        TransitIn,
        Lock,
        Unlock,
        Reverse
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>先进先出管控级别（Spec §11.8）。</summary>
public static class InventoryFifoLevels
{
    public const string None = "none";
    public const string Warn = "warn";
    public const string Strict = "strict";
    public const string StrictByDay = "strict_by_day";
}

/// <summary>一致性核对规则编号与状态（Spec §11.3）。</summary>
public static class InventoryCheckRules
{
    public const string C01 = "C-01";
    public const string C02 = "C-02";
    public const string C03 = "C-03";
    public const string C04 = "C-04";
    public const string C05 = "C-05";
}

/// <summary>一致性核对状态。</summary>
public static class InventoryCheckStatuses
{
    public const string Pass = "pass";
    public const string Mismatch = "mismatch";
}

/// <summary>库存参数键常量。</summary>
public static class InventoryParamKeys
{
    public const string FifoLevel = "inv.fifo_level";
    public const string FifoOrder = "inv.fifo_order";
    public const string ExpiryWarnDays = "inv.expiry_warn_days";
    public const string EnableReservation = "inv.enable_reservation";
    public const string ScrapPdaRequireApproval = "inv.scrap.pda_require_approval";
}

/// <summary>批号规范化辅助（非批号物料规范为空串 "" 以保证唯一索引生效）。</summary>
public static class InventoryLotHelper
{
    public static string NormalizeLotNo(string? lotNo)
        => string.IsNullOrWhiteSpace(lotNo) ? string.Empty : lotNo.Trim();
}
