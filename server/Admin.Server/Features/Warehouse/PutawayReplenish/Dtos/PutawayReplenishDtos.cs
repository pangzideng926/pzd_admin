using Admin.Server.Features.Inventory.Dtos;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Dtos;

// ==================== B2-01 上架策略与推荐留痕 DTO ====================

public sealed class PutawayRulePageQuery
{
    public long? WarehouseId { get; set; }
    public bool? Enabled { get; set; }
    public string? Keyword { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class SavePutawayRuleRequest
{
    public long? Id { get; set; }
    public string RuleCode { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public int Priority { get; set; } = 10;
    public long WarehouseId { get; set; }
    public long? MaterialCategoryId { get; set; }
    public long? MaterialId { get; set; }
    public long? ContainerTypeId { get; set; }
    public string? TargetZone { get; set; }
    public long? TargetLocationId { get; set; }
    public bool AllowMixedMaterial { get; set; }
    public bool AllowMixedLot { get; set; }
    public decimal? MaxCapacityQty { get; set; }
    public bool Enabled { get; set; } = true;
    public string? Remark { get; set; }
}

public sealed class PutawayRuleDto
{
    public long Id { get; init; }
    public string RuleCode { get; init; } = string.Empty;
    public string RuleName { get; init; } = string.Empty;
    public int Priority { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long? MaterialCategoryId { get; init; }
    public string? MaterialCategoryName { get; init; }
    public long? MaterialId { get; init; }
    public string? MaterialCode { get; init; }
    public string? MaterialName { get; init; }
    public long? ContainerTypeId { get; init; }
    public string? ContainerTypeName { get; init; }
    public string? TargetZone { get; init; }
    public long? TargetLocationId { get; init; }
    public string? TargetLocationCode { get; init; }
    public string? TargetLocationName { get; init; }
    public bool AllowMixedMaterial { get; init; }
    public bool AllowMixedLot { get; init; }
    public decimal? MaxCapacityQty { get; init; }
    public bool Enabled { get; init; }
    public string? Remark { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class PutawayRecommendRequest
{
    public long WarehouseId { get; set; }
    public long MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal? Qty { get; set; }
    public long? ContainerTypeId { get; set; }
    public long? ExcludeLocationId { get; set; }
}

public sealed class PutawayCandidateLocationDto
{
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string? Zone { get; init; }
    public decimal CurrentQty { get; init; }
    public bool IsEmpty { get; init; }
}

public sealed class PutawayRecommendResultDto
{
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public long? MatchedRuleId { get; init; }
    public string? MatchedRuleCode { get; init; }
    public string? MatchedRuleName { get; init; }
    public string MatchType { get; init; } = "rule";
    public long RecommendedLocationId { get; init; }
    public string RecommendedLocationCode { get; init; } = string.Empty;
    public string RecommendedLocationName { get; init; } = string.Empty;
    public string? RecommendedZone { get; init; }
    public IReadOnlyList<PutawayCandidateLocationDto> Candidates { get; init; } = [];
}

public sealed class ConfirmPutawayRequest
{
    public long WarehouseId { get; set; }
    public long MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public long? FromLocationId { get; set; }
    public string? FromLocationCode { get; set; }
    public long? MatchedRuleId { get; set; }
    public long? RecommendedLocationId { get; set; }
    public string? RecommendedLocationCode { get; set; }
    public long? ActualLocationId { get; set; }
    public string? ActualLocationCode { get; set; }
    public string? OverrideReason { get; set; }
    public string? SourcePage { get; set; }
    public string? SourceNo { get; set; }
    public List<BarcodePostingSpec>? Barcodes { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Remark { get; set; }
}

public sealed class PutawayLogQuery
{
    public long? WarehouseId { get; set; }
    public long? MaterialId { get; set; }
    public bool? IsOverridden { get; set; }
    public string? Keyword { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class PutawayLogDto
{
    public long Id { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public long? MatchedRuleId { get; init; }
    public string? MatchedRuleCode { get; init; }
    public long? RecommendedLocationId { get; init; }
    public string? RecommendedLocationCode { get; init; }
    public long ActualLocationId { get; init; }
    public string ActualLocationCode { get; init; } = string.Empty;
    public string ActualLocationName { get; init; } = string.Empty;
    public bool IsOverridden { get; init; }
    public string? OverrideReason { get; init; }
    public string? SourcePage { get; init; }
    public string? SourceNo { get; init; }
    public long OperatorId { get; init; }
    public string? OperatorName { get; init; }
    public DateTime OccurredAt { get; init; }
}

public sealed class ConfirmPutawayResultDto
{
    public PutawayLogDto Log { get; init; } = default!;
    public long? PostingId { get; init; }
}

// ==================== B2-02 补货规则与补货任务 DTO ====================

public sealed class ReplenishRulePageQuery
{
    public long? WarehouseId { get; set; }
    public bool? Enabled { get; set; }
    public string? Keyword { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class SaveReplenishRuleRequest
{
    public long? Id { get; set; }
    public long WarehouseId { get; set; }
    public long MaterialId { get; set; }
    public long PickLocationId { get; set; }
    public long? SourceLocationId { get; set; }
    public decimal MinQty { get; set; }
    public decimal MaxQty { get; set; }
    public decimal? ReplenishUnitQty { get; set; }
    public bool Enabled { get; set; } = true;
    public string? Remark { get; set; }
}

public sealed class ReplenishRuleDto
{
    public long Id { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long PickLocationId { get; init; }
    public string PickLocationCode { get; init; } = string.Empty;
    public string PickLocationName { get; init; } = string.Empty;
    public long? SourceLocationId { get; init; }
    public string? SourceLocationCode { get; init; }
    public string? SourceLocationName { get; init; }
    public decimal MinQty { get; init; }
    public decimal MaxQty { get; init; }
    public decimal? ReplenishUnitQty { get; init; }
    public decimal CurrentPickAvailable { get; init; }
    public bool Enabled { get; init; }
    public string? Remark { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class ScanReplenishRequest
{
    public long? WarehouseId { get; set; }
    public long? RuleId { get; set; }
}

public sealed class ScanReplenishResultDto
{
    public int EvaluatedRules { get; init; }
    public int GeneratedCount { get; init; }
    public int SkippedExistingTaskCount { get; init; }
    public int SkippedSufficientStockCount { get; init; }
    public int SkippedNoSourceStockCount { get; init; }
    public IReadOnlyList<ReplenishTaskDto> Tasks { get; init; } = [];
}

public sealed class ReplenishTaskPageQuery
{
    public long? WarehouseId { get; set; }
    public string? Status { get; set; }
    public string? Keyword { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class ReplenishTaskDto
{
    public long Id { get; init; }
    public string TaskNo { get; init; } = string.Empty;
    public long RuleId { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long FromLocationId { get; init; }
    public string FromLocationCode { get; init; } = string.Empty;
    public string FromLocationName { get; init; } = string.Empty;
    public long ToLocationId { get; init; }
    public string ToLocationCode { get; init; } = string.Empty;
    public string ToLocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal PlanQty { get; init; }
    public decimal ActualQty { get; init; }
    public string Status { get; init; } = string.Empty;
    public long? MovePostingId { get; init; }
    public long? CompletedBy { get; init; }
    public string? CompletedByName { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string? Remark { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class ExecuteReplenishTaskRequest
{
    public long? FromLocationId { get; set; }
    public string? FromLocationCode { get; set; }
    public long? ToLocationId { get; set; }
    public string? ToLocationCode { get; set; }
    public decimal? Qty { get; set; }
    public string? LotNo { get; set; }
    public List<BarcodePostingSpec>? Barcodes { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Remark { get; set; }
}

public sealed class CancelReplenishTaskRequest
{
    public string? Reason { get; set; }
}
