namespace Admin.Server.Features.Quality.Engine;

// ==================== B6-01 检验方案 DTO ====================

public sealed class InspectPlanQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Stage { get; set; }
    public int? DocStatus { get; set; }
    public long? MaterialId { get; set; }
    public long? MaterialCategoryId { get; set; }
    public long? PartnerId { get; set; }
    public string? Keyword { get; set; }
}

public sealed class InspectPlanItemDto
{
    public long Id { get; set; }
    public long PlanId { get; set; }
    public int Seq { get; set; }
    public long? InspectItemId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string InspectType { get; set; } = string.Empty;
    public string? TargetValue { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public string? Unit { get; set; }
    public string? SamplingMode { get; set; }
    public decimal? Aql { get; set; }
    public string DefectLevel { get; set; } = string.Empty;
    public bool IsMandatory { get; set; }
}

public sealed class InspectPlanDto
{
    public long Id { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public long? MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public long? MaterialCategoryId { get; set; }
    public string? MaterialCategoryName { get; set; }
    public long? PartnerId { get; set; }
    public string? PartnerCode { get; set; }
    public string? PartnerName { get; set; }
    public string Version { get; set; } = "V1.0";
    public int DocStatus { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public string SamplingMode { get; set; } = string.Empty;
    public string InspectionLevel { get; set; } = string.Empty;
    public decimal DefaultAql { get; set; }
    public decimal? FixedSampleQty { get; set; }
    public decimal? SamplePercent { get; set; }
    public string? Remark { get; set; }
    public long? AuditedBy { get; set; }
    public DateTime? AuditedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public IReadOnlyList<InspectPlanItemDto> Items { get; set; } = [];
}

public sealed class SaveInspectPlanItemRequest
{
    public int Seq { get; set; }
    public long? InspectItemId { get; set; }
    public string? ItemCode { get; set; }
    public string? ItemName { get; set; }
    public string? InspectType { get; set; }
    public string? TargetValue { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public string? Unit { get; set; }
    public string? SamplingMode { get; set; }
    public decimal? Aql { get; set; }
    public string? DefectLevel { get; set; }
    public bool IsMandatory { get; set; } = true;
}

public sealed class SaveInspectPlanRequest
{
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string Stage { get; set; } = "IQC";
    public long? MaterialId { get; set; }
    public long? MaterialCategoryId { get; set; }
    public long? PartnerId { get; set; }
    public string? Version { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public string SamplingMode { get; set; } = "aql";
    public string InspectionLevel { get; set; } = "II";
    public decimal DefaultAql { get; set; } = 1.0m;
    public decimal? FixedSampleQty { get; set; }
    public decimal? SamplePercent { get; set; }
    public string? Remark { get; set; }
    public List<SaveInspectPlanItemRequest> Items { get; set; } = [];
}

public sealed class CreateNewVersionRequest
{
    public string? Version { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public string? Remark { get; set; }
}

public sealed class ResolvedInspectPlanItemDto
{
    public long? PlanItemId { get; set; }
    public int Seq { get; set; }
    public long? InspectItemId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string InspectType { get; set; } = string.Empty;
    public string? TargetValue { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public string? Unit { get; set; }
    public string SamplingMode { get; set; } = string.Empty;
    public decimal? Aql { get; set; }
    public decimal? FixedSampleQty { get; set; }
    public decimal? SamplePercent { get; set; }
    public string DefectLevel { get; set; } = string.Empty;
    public bool IsMandatory { get; set; }
}

public sealed class ResolvedInspectPlanDto
{
    public long? PlanId { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string PlanName { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string MatchScope { get; set; } = string.Empty;
    public bool IsFallback { get; set; }
    public string? FallbackSource { get; set; }
    public string? LegacyInspectMode { get; set; }
    public bool InspectRequired { get; set; } = true;
    public string SamplingMode { get; set; } = string.Empty;
    public string InspectionLevel { get; set; } = string.Empty;
    public decimal DefaultAql { get; set; }
    public decimal? FixedSampleQty { get; set; }
    public decimal? SamplePercent { get; set; }
    public IReadOnlyList<ResolvedInspectPlanItemDto> Items { get; set; } = [];
}

// ==================== B6-02 GB/T 2828.1 抽样与严宽转移 DTO ====================

public sealed class SamplingCalculateRequest
{
    public string? SamplingMode { get; set; }
    public decimal LotSize { get; set; }
    public string? InspectionLevel { get; set; }
    public decimal? Aql { get; set; }
    public string? Severity { get; set; }
    public decimal? FixedSampleQty { get; set; }
    public decimal? SamplePercent { get; set; }
    public long? PlanId { get; set; }
    public string? Stage { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
}

public sealed class SamplingCalculateResult
{
    public string SamplingMode { get; set; } = string.Empty;
    public decimal LotSize { get; set; }
    public int SampleQty { get; set; }
    public bool IsFullInspection { get; set; }
    public string? CodeLetter { get; set; }
    public string? RedirectedCodeLetter { get; set; }
    public string? InspectionLevel { get; set; }
    public string? Severity { get; set; }
    public decimal? Aql { get; set; }
    public int? Ac { get; set; }
    public int? Re { get; set; }
    public string Description { get; set; } = string.Empty;
}

public sealed class AqlRecentResultItem
{
    public bool Accepted { get; set; }
    public string? DocNo { get; set; }
    public DateTime EvaluatedAt { get; set; }
}

public sealed class AqlSwitchRuleOptions
{
    public int? NormalToTightenedRejects { get; set; }
    public int? NormalToTightenedWindow { get; set; }
    public int? TightenedToNormalAccepts { get; set; }
    public int? NormalToReducedAccepts { get; set; }
    public int? TightenedDiscontinueRejects { get; set; }
}

public sealed class RecordInspectionResultRequest
{
    public string Stage { get; set; } = "IQC";
    public long MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public bool Accepted { get; set; }
    public string? DocNo { get; set; }
    public AqlSwitchRuleOptions? RuleOverrides { get; set; }
}

public sealed class AqlSwitchStateDto
{
    public long Id { get; set; }
    public string Stage { get; set; } = string.Empty;
    public long MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public long? PartnerId { get; set; }
    public string? PartnerCode { get; set; }
    public string? PartnerName { get; set; }
    public string CurrentSeverity { get; set; } = "Normal";
    public int ConsecutiveAccepted { get; set; }
    public int ConsecutiveTightenedRejected { get; set; }
    public bool DiscontinueSuggested { get; set; }
    public DateTime? LastEvaluatedAt { get; set; }
    public IReadOnlyList<AqlRecentResultItem> RecentResults { get; set; } = [];
}

public sealed class AqlSwitchTransitionResult
{
    public string PreviousSeverity { get; set; } = string.Empty;
    public string CurrentSeverity { get; set; } = string.Empty;
    public bool Switched { get; set; }
    public bool DiscontinueSuggested { get; set; }
    public string TransitionReason { get; set; } = string.Empty;
    public AqlSwitchStateDto State { get; set; } = new();
}

// ==================== B6-05 统一质量门禁与审计日志 DTO ====================

public sealed class QualityGateCheckRequest
{
    public string Stage { get; set; } = "IQC";
    public long MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public string? SourceNo { get; set; }
    public string? LotNo { get; set; }
    public long? InspectionId { get; set; }
    public string? InspectionConclusion { get; set; }
    public bool? InspectionPassed { get; set; }
    public bool RequirePlan { get; set; }
}

public sealed class QualityGateResult
{
    public bool Allowed { get; set; }
    public string Decision { get; set; } = string.Empty;
    public long? PlanId { get; set; }
    public long? InspectionId { get; set; }
    public long? LogId { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class GateOverrideQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Stage { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public int? Status { get; set; }
}

public sealed class GateOverrideDto
{
    public long Id { get; set; }
    public string Stage { get; set; } = string.Empty;
    public long? MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public long? PartnerId { get; set; }
    public string? PartnerCode { get; set; }
    public string? PartnerName { get; set; }
    public bool IsBypassed { get; set; }
    public string? Reason { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public int Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class SaveGateOverrideRequest
{
    public string Stage { get; set; } = "IQC";
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public bool IsBypassed { get; set; } = true;
    public string? Reason { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public int Status { get; set; } = 1;
}

public sealed class GateLogQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Stage { get; set; }
    public string? Decision { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public string? Keyword { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
}

public sealed class GateLogDto
{
    public long Id { get; set; }
    public string Stage { get; set; } = string.Empty;
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public string? SourceNo { get; set; }
    public long MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public long? PartnerId { get; set; }
    public string? PartnerCode { get; set; }
    public string? PartnerName { get; set; }
    public string Decision { get; set; } = string.Empty;
    public string? BypassReason { get; set; }
    public long? PlanId { get; set; }
    public string? PlanCode { get; set; }
    public long? InspectionId { get; set; }
    public long? OperatorId { get; set; }
    public string? OperatorName { get; set; }
    public DateTime EvaluatedAt { get; set; }
    public string? DetailMessage { get; set; }
}
