using Admin.Framework.Web;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

// ==================== ABC 分类 ====================

public sealed class CycleCountAbcQuery : PageQuery
{
    public long? WarehouseId { get; set; }
    public string? AbcClass { get; set; }
    public bool DueOnly { get; set; }
    public string? Keyword { get; set; }
}

public sealed class MaterialAbcDto
{
    public long Id { get; init; }
    public long? WarehouseId { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string AbcClass { get; init; } = CycleCountAbcClasses.C;
    public int CycleDays { get; init; }
    public decimal VarianceThresholdQty { get; init; }
    public decimal VarianceThresholdPct { get; init; }
    public DateTime? LastCountedAt { get; init; }
    public DateTime? NextCountDate { get; init; }
    public bool IsDue { get; init; }
    public bool AutoClassified { get; init; }
    public string? Remark { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class UpsertMaterialAbcRequest
{
    public long MaterialId { get; set; }
    public long? WarehouseId { get; set; }
    public string AbcClass { get; set; } = CycleCountAbcClasses.C;
    public int? CycleDays { get; set; }
    public decimal? VarianceThresholdQty { get; set; }
    public decimal? VarianceThresholdPct { get; set; }
    public DateTime? NextCountDate { get; set; }
    public string? Remark { get; set; }
}

public sealed class RecalculateAbcRequest
{
    public long? WarehouseId { get; set; }
    public int LookbackDays { get; set; } = 90;
    public string Metric { get; set; } = "qty"; // "qty" | "frequency"
    public decimal ClassAThresholdPct { get; set; } = 0.70m;
    public decimal ClassBThresholdPct { get; set; } = 0.90m;
    public bool OverwriteManual { get; set; }
}

public sealed class RecalculateAbcResultDto
{
    public int TotalEvaluated { get; init; }
    public int ClassACount { get; init; }
    public int ClassBCount { get; init; }
    public int ClassCCount { get; init; }
    public int SkippedManualCount { get; init; }
    public DateTime CalculatedAt { get; init; }
}

// ==================== 循环盘点策略规则 ====================

public sealed class CycleCountRuleDto
{
    public long Id { get; init; }
    public string RuleName { get; init; } = string.Empty;
    public long? WarehouseId { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public string AbcClass { get; init; } = CycleCountAbcClasses.A;
    public int CycleDays { get; init; }
    public int MaxItemsPerPlan { get; init; }
    public decimal VarianceThresholdQty { get; init; }
    public decimal VarianceThresholdPct { get; init; }
    public bool Enabled { get; init; }
    public DateTime? LastRunAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class SaveCycleCountRuleRequest
{
    public long? Id { get; set; }
    public string RuleName { get; set; } = string.Empty;
    public long? WarehouseId { get; set; }
    public string AbcClass { get; set; } = CycleCountAbcClasses.A;
    public int CycleDays { get; set; } = 7;
    public int MaxItemsPerPlan { get; set; } = 50;
    public decimal VarianceThresholdQty { get; set; }
    public decimal VarianceThresholdPct { get; set; } = 0.05m;
    public bool Enabled { get; set; } = true;
}

// ==================== 到期生单与运行日志 ====================

public sealed class GenerateDueCycleCountRequest
{
    public long? WarehouseId { get; set; }
    public string? AbcClass { get; set; }
    public long? RuleId { get; set; }
    public DateTime? AsOfDate { get; set; }
    public int? MaxItemsPerPlan { get; set; }
    public bool FreezeEnabled { get; set; }
    public bool AutoAudit { get; set; }
}

public sealed class GeneratedCyclePlanInfoDto
{
    public long WarehouseId { get; init; }
    public string WarehouseName { get; init; } = string.Empty;
    public long PlanId { get; init; }
    public string PlanNo { get; init; } = string.Empty;
    public string? AbcClass { get; init; }
    public int ItemCount { get; init; }
    public bool AlreadyGeneratedToday { get; init; }
}

public sealed class GenerateDueCycleCountResultDto
{
    public DateTime RunDate { get; init; }
    public int GeneratedCount { get; init; }
    public int SkippedIdempotentCount { get; init; }
    public int TotalItemCount { get; init; }
    public IReadOnlyList<GeneratedCyclePlanInfoDto> Plans { get; init; } = [];
}

public sealed class CycleCountRunLogQuery : PageQuery
{
    public long? WarehouseId { get; set; }
    public string? AbcClass { get; set; }
}

public sealed class CycleCountRunLogDto
{
    public long Id { get; init; }
    public long? RuleId { get; init; }
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public string? AbcClass { get; init; }
    public long GeneratedPlanId { get; init; }
    public string GeneratedPlanNo { get; init; } = string.Empty;
    public int ItemCount { get; init; }
    public DateTime RunAt { get; init; }
    public string RunDate { get; init; } = string.Empty;
    public long TriggeredBy { get; init; }
    public string? TriggeredByName { get; init; }
    public string? Remark { get; init; }
}

// ==================== 差异阈值复盘评估 ====================

public sealed class EvaluateVarianceRequest
{
    public long? AssigneeUserId { get; set; }
}

public sealed class CycleCountVarianceLineEvalDto
{
    public long LineId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long? LocationId { get; init; }
    public string? LocationCode { get; init; }
    public string LotNo { get; init; } = string.Empty;
    public string AbcClass { get; init; } = CycleCountAbcClasses.C;
    public decimal BookQty { get; init; }
    public decimal CountedQty { get; init; }
    public decimal DiffQty { get; init; }
    public decimal DiffPct { get; init; }
    public decimal VarianceThresholdQty { get; init; }
    public decimal VarianceThresholdPct { get; init; }
    public bool NeedsRecount { get; init; }
    public string? Reason { get; init; }
}

public sealed class CycleCountVarianceEvalResultDto
{
    public long PlanId { get; init; }
    public string PlanNo { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public int TotalLines { get; init; }
    public int ExceededCount { get; init; }
    public bool RecountRequired { get; init; }
    public long? CreatedTaskId { get; init; }
    public IReadOnlyList<CycleCountVarianceLineEvalDto> Lines { get; init; } = [];
}
