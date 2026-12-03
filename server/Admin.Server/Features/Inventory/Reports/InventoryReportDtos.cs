using Admin.Framework.Web;

namespace Admin.Server.Features.Inventory.Reports;

// ==================== 1. 库龄分析报表 ====================

public sealed class InventoryAgingReportQuery : PageQuery
{
    public long? WarehouseId { get; set; }
    public long? MaterialId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public string? AgeBucket { get; set; }
    public DateTime? AsOfDate { get; set; }
    public string? Keyword { get; set; }
}

public sealed class InventoryAgingBucketDto
{
    public string BucketCode { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int ItemCount { get; init; }
    public decimal OnHandQty { get; init; }
    public decimal AvailableQty { get; init; }
    public decimal RatioPct { get; init; }
}

public sealed class InventoryAgingSummaryDto
{
    public decimal TotalOnHand { get; init; }
    public decimal TotalAvailable { get; init; }
    public IReadOnlyList<InventoryAgingBucketDto> Buckets { get; init; } = [];
}

public sealed class InventoryAgingItemDto
{
    public long BalanceId { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string? UomName { get; init; }
    public string LotNo { get; init; } = string.Empty;
    public decimal OnHand { get; init; }
    public decimal Locked { get; init; }
    public decimal Reserved { get; init; }
    public decimal Available { get; init; }
    public DateTime FirstInDate { get; init; }
    public int AgingDays { get; init; }
    public string BucketCode { get; init; } = string.Empty;
    public string BucketLabel { get; init; } = string.Empty;
    public DateTime? ExpireDate { get; init; }
    public int? RemainingShelfLifeDays { get; init; }
}

public sealed class InventoryAgingReportDto
{
    public DateTime AsOfDate { get; init; }
    public InventoryAgingSummaryDto Summary { get; init; } = new();
    public IReadOnlyList<InventoryAgingItemDto> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
}

// ==================== 2. 呆滞库存报表 ====================

public sealed class InventorySluggishReportQuery : PageQuery
{
    public int InactiveDays { get; set; } = 90;
    public long? WarehouseId { get; set; }
    public long? MaterialId { get; set; }
    public long? LocationId { get; set; }
    public DateTime? AsOfDate { get; set; }
    public string? Keyword { get; set; }
}

public sealed class InventorySluggishSummaryDto
{
    public int InactiveDays { get; init; }
    public int TotalItemCount { get; init; }
    public decimal TotalOnHand { get; init; }
    public decimal TotalAvailable { get; init; }
}

public sealed class InventorySluggishItemDto
{
    public long BalanceId { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string? UomName { get; init; }
    public string LotNo { get; init; } = string.Empty;
    public decimal OnHand { get; init; }
    public decimal Available { get; init; }
    public DateTime FirstInDate { get; init; }
    public DateTime? LastOutboundAt { get; init; }
    public int SluggishDays { get; init; }
}

public sealed class InventorySluggishReportDto
{
    public DateTime AsOfDate { get; init; }
    public InventorySluggishSummaryDto Summary { get; init; } = new();
    public IReadOnlyList<InventorySluggishItemDto> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
}

// ==================== 3. 收发存汇总报表 ====================

public sealed class InventoryInOutBalanceQuery : PageQuery
{
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public long? WarehouseId { get; set; }
    public long? MaterialId { get; set; }
    public bool IncludeZero { get; set; }
    public string? Keyword { get; set; }
}

public sealed class InventoryInOutBalanceSummaryDto
{
    public decimal TotalOpeningQty { get; init; }
    public decimal TotalInQty { get; init; }
    public decimal TotalOutQty { get; init; }
    public decimal TotalClosingQty { get; init; }
}

public sealed class InventoryInOutBalanceItemDto
{
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string? UomName { get; init; }
    public decimal OpeningQty { get; init; }
    public decimal InQty { get; init; }
    public decimal OutQty { get; init; }
    public decimal ClosingQty { get; init; }
}

public sealed class InventoryInOutBalanceReportDto
{
    public DateTime StartDate { get; init; }
    public DateTime EndDate { get; init; }
    public InventoryInOutBalanceSummaryDto Summary { get; init; } = new();
    public IReadOnlyList<InventoryInOutBalanceItemDto> Items { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
}
