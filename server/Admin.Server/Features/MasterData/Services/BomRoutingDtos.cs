namespace Admin.Server.Features.MasterData.Services;

/// <summary>BOM 替代料 DTO。</summary>
public sealed record BomSubstituteDto(
    long Id,
    long BomId,
    long BomLineId,
    long ChildMaterialId,
    string ChildMaterialCode,
    string ChildMaterialName,
    long SubstituteMaterialId,
    string SubstituteMaterialCode,
    string SubstituteMaterialName,
    int Priority,
    decimal Ratio,
    DateTime? EffectiveFrom,
    DateTime? EffectiveTo,
    int Status,
    string? Remark);

/// <summary>BOM 子件明细 DTO（含关联替代料列表）。</summary>
public sealed record BomLineWithSubstitutesDto(
    long LineId,
    int Sort,
    long ChildMaterialId,
    string ChildMaterialCode,
    string ChildMaterialName,
    decimal Qty,
    long UomId,
    string UomCode,
    string UomName,
    decimal ScrapRate,
    string IssueMode,
    string? Remark,
    IReadOnlyList<BomSubstituteDto> Substitutes);

/// <summary>BOM 详情 DTO（供接口响应与 S3-B 工单快照调用）。</summary>
public sealed record BomDetailDto(
    long Id,
    long ParentMaterialId,
    string ParentMaterialCode,
    string ParentMaterialName,
    string BomVersion,
    int DocStatus,
    DateTime EffectiveDate,
    DateTime? EffectiveTo,
    bool IsDefault,
    int Status,
    long? AuditedBy,
    DateTime? AuditedAt,
    string? Remark,
    int Version,
    IReadOnlyList<BomLineWithSubstitutesDto> Lines);

/// <summary>创建 BOM 新版本请求。</summary>
public sealed class CreateBomNewVersionRequest
{
    public string? NewVersion { get; set; }
    public DateTime? EffectiveDate { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public bool? IsDefault { get; set; }
    public string? Remark { get; set; }
}

/// <summary>新增/更新 BOM 替代料请求。</summary>
public sealed class SaveBomSubstituteRequest
{
    public long BomLineId { get; set; }
    public long SubstituteMaterialId { get; set; }
    public int Priority { get; set; } = 1;
    public decimal Ratio { get; set; } = 1m;
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public int Status { get; set; } = 1;
    public string? Remark { get; set; }
}

/// <summary>多级 BOM 展开替代料项。</summary>
public sealed record BomExplodeSubstituteDto(
    long Id,
    long SubstituteMaterialId,
    string SubstituteMaterialCode,
    string SubstituteMaterialName,
    int Priority,
    decimal Ratio,
    decimal SubstituteQty,
    DateTime? EffectiveFrom,
    DateTime? EffectiveTo);

/// <summary>多级 BOM 展开明细行。</summary>
public sealed record BomExplodeItemDto(
    int Level,
    string Path,
    long BomId,
    long LineId,
    long ParentMaterialId,
    string ParentMaterialCode,
    string ParentMaterialName,
    long ChildMaterialId,
    string ChildMaterialCode,
    string ChildMaterialName,
    long UomId,
    string UomCode,
    string UomName,
    decimal UnitQty,
    decimal ScrapRate,
    string IssueMode,
    decimal NetQty,
    decimal GrossQty,
    bool HasChildBom,
    long? ChildBomId,
    IReadOnlyList<BomExplodeSubstituteDto> Substitutes);

/// <summary>多级 BOM 展开汇总需求（按末级/子件物料汇总）。</summary>
public sealed record BomExplodeSummaryDto(
    long MaterialId,
    string MaterialCode,
    string MaterialName,
    long UomId,
    string UomCode,
    string UomName,
    decimal TotalNetQty,
    decimal TotalGrossQty);

/// <summary>多级 BOM 展开结果 DTO。</summary>
public sealed record BomExplodeResultDto(
    long BomId,
    string BomVersion,
    int DocStatus,
    long ParentMaterialId,
    string ParentMaterialCode,
    string ParentMaterialName,
    decimal RequestQty,
    DateTime AsOfDate,
    IReadOnlyList<BomExplodeItemDto> Items,
    IReadOnlyList<BomExplodeSummaryDto> Summary);

/// <summary>BOM 反查（Where-Used）结果项。</summary>
public sealed record BomWhereUsedItemDto(
    int Level,
    long BomId,
    string BomVersion,
    int DocStatus,
    int Status,
    long ParentMaterialId,
    string ParentMaterialCode,
    string ParentMaterialName,
    long BomLineId,
    string UsageType,
    long ChildMaterialId,
    string ChildMaterialCode,
    string ChildMaterialName,
    decimal Qty,
    decimal ScrapRate,
    string IssueMode,
    int? SubstitutePriority,
    decimal? SubstituteRatio);

/// <summary>工艺路线工序校验输入模型。</summary>
public sealed record RoutingStepGraphInput(
    int Seq,
    long OperationId,
    long? WorkCenterId,
    string? QcCheckpointType,
    int? PredecessorStepSeq,
    int? SuccessorStepSeq,
    decimal StdMinutes,
    decimal SetupMinutes,
    decimal RunMinutes);

/// <summary>工艺路线工序明细 DTO。</summary>
public sealed record RoutingStepDto(
    long Id,
    int Sort,
    int Seq,
    long OperationId,
    string OperationCode,
    string OperationName,
    long? WorkCenterId,
    string QcCheckpointType,
    int? PredecessorStepSeq,
    int? SuccessorStepSeq,
    bool IsReport,
    bool IsInspect,
    decimal StdMinutes,
    decimal SetupMinutes,
    decimal RunMinutes,
    string? Remark);

/// <summary>工艺路线详情 DTO（供接口响应与 S3-B 工单快照调用）。</summary>
public sealed record RoutingDetailDto(
    long Id,
    string Code,
    string Name,
    long? MaterialId,
    string? MaterialCode,
    string? MaterialName,
    string RoutingVersion,
    int DocStatus,
    DateTime? EffectiveFrom,
    DateTime? EffectiveTo,
    bool IsDefault,
    int Status,
    long? AuditedBy,
    DateTime? AuditedAt,
    string? Remark,
    int Version,
    IReadOnlyList<RoutingStepDto> Steps);

/// <summary>创建工艺路线新版本请求。</summary>
public sealed class CreateRoutingNewVersionRequest
{
    public string? Code { get; set; }
    public string? NewVersion { get; set; }
    public DateTime? EffectiveFrom { get; set; }
    public DateTime? EffectiveTo { get; set; }
    public bool? IsDefault { get; set; }
    public string? Remark { get; set; }
}
