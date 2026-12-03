using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.StageInspections;

public sealed class StageInspectionPageQuery : PageQuery
{
    public string? Stage { get; set; }
    public string? SubType { get; set; }
    public string? Result { get; set; }
    public bool? IsWipFrozen { get; set; }
    public long? WorkOrderId { get; set; }
    public long? WoOperationId { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public string? Keyword { get; set; }
}

public sealed class StageInspectionPreviewRequest
{
    public string Stage { get; set; } = "FQC";
    public long MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public decimal LotQty { get; set; } = 1m;
}

public sealed class StageInspectionPreviewDto
{
    public long? PlanId { get; set; }
    public string? PlanCode { get; set; }
    public string? PlanName { get; set; }
    public string? SamplingMode { get; set; }
    public int SampleQty { get; set; }
    public int? Ac { get; set; }
    public int? Re { get; set; }
    public string? CodeLetter { get; set; }
    public string Severity { get; set; } = "Normal";
    public string Description { get; set; } = string.Empty;
    public IReadOnlyList<StageInspectionItemDraftDto> Items { get; set; } = [];
}

public sealed class StageInspectionItemDraftDto
{
    public int Seq { get; set; }
    public long? PlanItemId { get; set; }
    public long? InspectItemId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string InspectType { get; set; } = string.Empty;
    public string? TargetValue { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public string? Unit { get; set; }
    public string DefectLevel { get; set; } = "major";
    public bool IsMandatory { get; set; } = true;
}

public sealed class CreateStageInspectionItemRequest
{
    public int Seq { get; set; }
    public long? PlanItemId { get; set; }
    public long? InspectItemId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string? InspectType { get; set; }
    public string? TargetValue { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public string? Unit { get; set; }
    public string? DefectLevel { get; set; }
    public bool IsMandatory { get; set; } = true;
}

public sealed class CreateStageInspectionRequest
{
    public string Stage { get; set; } = "IPQC";
    public string? SubType { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public string? SourceNo { get; set; }
    public long? WorkOrderId { get; set; }
    public long? WoOperationId { get; set; }
    public long? ReportId { get; set; }
    public long? MaterialId { get; set; }
    public long? PartnerId { get; set; }
    public string? LotNo { get; set; }
    public long? PlanId { get; set; }
    public decimal? LotQty { get; set; }
    public string? Remark { get; set; }
    public List<CreateStageInspectionItemRequest>? Items { get; set; }
}

public sealed class JudgeStageInspectionItemRequest
{
    public long? ItemId { get; set; }
    public int? Seq { get; set; }
    public string? MeasuredValue { get; set; }
    public decimal DefectQty { get; set; }
    public string? ItemResult { get; set; }
    public string? Remark { get; set; }
}

public sealed class JudgeStageInspectionRequest
{
    /// <summary>判定结果：pass / fail。</summary>
    public string Result { get; set; } = string.Empty;
    public decimal? QualifiedQty { get; set; }
    public decimal? UnqualifiedQty { get; set; }
    public string? DefectCode { get; set; }
    public string? DefectName { get; set; }
    public string? DefectDescription { get; set; }
    public string? Severity { get; set; }
    public long? OwnerUserId { get; set; }
    public string? Remark { get; set; }
    public List<JudgeStageInspectionItemRequest>? Items { get; set; }
}

public sealed class ReleaseWipFreezeRequest
{
    public string? Disposition { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public sealed class StageInspectionItemDto
{
    public long Id { get; set; }
    public long InspectionId { get; set; }
    public int Seq { get; set; }
    public long? PlanItemId { get; set; }
    public long? InspectItemId { get; set; }
    public string ItemCode { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string InspectType { get; set; } = string.Empty;
    public string? TargetValue { get; set; }
    public decimal? LowerLimit { get; set; }
    public decimal? UpperLimit { get; set; }
    public string? Unit { get; set; }
    public string DefectLevel { get; set; } = string.Empty;
    public bool IsMandatory { get; set; }
    public decimal SampleQty { get; set; }
    public string? MeasuredValue { get; set; }
    public decimal DefectQty { get; set; }
    public string ItemResult { get; set; } = string.Empty;
    public string? Remark { get; set; }
}

public sealed class StageInspectionDto
{
    public long Id { get; set; }
    public string InspectNo { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public string SubType { get; set; } = string.Empty;
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public string? SourceNo { get; set; }
    public long? WorkOrderId { get; set; }
    public string? WoNo { get; set; }
    public long? WoOperationId { get; set; }
    public int? StepSeq { get; set; }
    public string? OperationName { get; set; }
    public long? ReportId { get; set; }
    public long MaterialId { get; set; }
    public string? MaterialCode { get; set; }
    public string? MaterialName { get; set; }
    public long? PartnerId { get; set; }
    public string? PartnerName { get; set; }
    public string? LotNo { get; set; }
    public long? PlanId { get; set; }
    public string? PlanCode { get; set; }
    public string? PlanName { get; set; }
    public decimal LotQty { get; set; }
    public decimal SampleQty { get; set; }
    public int? Ac { get; set; }
    public int? Re { get; set; }
    public string? CodeLetter { get; set; }
    public string Severity { get; set; } = string.Empty;
    public decimal QualifiedQty { get; set; }
    public decimal UnqualifiedQty { get; set; }
    public string Result { get; set; } = string.Empty;
    public bool IsWipFrozen { get; set; }
    public bool WipFreezeReleased { get; set; }
    public long? WipReleasedBy { get; set; }
    public string? WipReleasedByName { get; set; }
    public DateTime? WipReleasedAt { get; set; }
    public string? WipReleaseNote { get; set; }
    public long? NcId { get; set; }
    public string? NcNo { get; set; }
    public long? ReviewId { get; set; }
    public long? TaskId { get; set; }
    public long? InspectorId { get; set; }
    public string? InspectorName { get; set; }
    public DateTime? InspectedAt { get; set; }
    public string? Remark { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public IReadOnlyList<StageInspectionItemDto> Items { get; set; } = [];
}
