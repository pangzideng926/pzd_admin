using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Materials.Services;

// ==================== 生产领料 / 补料 DTO ====================

public sealed class ProdIssueQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? IssueType { get; set; }
    public int? DocStatus { get; set; }
    public long? WorkOrderId { get; set; }
    public long? WarehouseId { get; set; }
}

public sealed class SaveProdIssueLineRequest
{
    public long? WoMaterialId { get; set; }
    public long MaterialId { get; set; }
    public long? UomId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public long? ReservationId { get; set; }
    public string? Remark { get; set; }
}

public class CreateProdIssueRequest
{
    public string? IssueNo { get; set; }
    public string IssueType { get; set; } = "issue";
    public long WorkOrderId { get; set; }
    public long WarehouseId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public bool IsOverIssue { get; set; }
    public long? OverIssueAuthorizedBy { get; set; }
    public string? OverIssueReason { get; set; }
    public bool ReserveOnCreate { get; set; }
    public string? Remark { get; set; }
    public List<SaveProdIssueLineRequest> Lines { get; set; } = [];
}

public sealed class CreateAndAuditProdIssueRequest : CreateProdIssueRequest
{
}

public sealed class UpdateProdIssueRequest
{
    public long WarehouseId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public bool IsOverIssue { get; set; }
    public long? OverIssueAuthorizedBy { get; set; }
    public string? OverIssueReason { get; set; }
    public string? Remark { get; set; }
    public List<SaveProdIssueLineRequest> Lines { get; set; } = [];
}

public sealed class AuditProdIssueRequest
{
    public long? OverIssueAuthorizedBy { get; set; }
    public string? OverIssueReason { get; set; }
    public string? Remark { get; set; }
}

public sealed class ProdIssueLineDto
{
    public long Id { get; init; }
    public long IssueId { get; init; }
    public int LineNo { get; init; }
    public long? WoMaterialId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long UomId { get; init; }
    public string UomCode { get; init; } = string.Empty;
    public string UomName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public decimal RequiredQty { get; init; }
    public decimal AlreadyIssuedNetQty { get; init; }
    public long? ReservationId { get; init; }
    public string? Remark { get; init; }
}

public sealed class ProdIssueDto
{
    public long Id { get; init; }
    public long OrgId { get; init; }
    public string IssueNo { get; init; } = string.Empty;
    public string IssueType { get; init; } = "issue";
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long? LineSideWarehouseId { get; init; }
    public string? LineSideWarehouseCode { get; init; }
    public string? LineSideWarehouseName { get; init; }
    public int DocStatus { get; init; }
    public bool IsOverIssue { get; init; }
    public long? OverIssueAuthorizedBy { get; init; }
    public string? OverIssueReason { get; init; }
    public long? PostingId { get; init; }
    public long? ReversedPostingId { get; init; }
    public long? AuditedBy { get; init; }
    public DateTime? AuditedAt { get; init; }
    public string? Remark { get; init; }
    public int Version { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public IReadOnlyList<ProdIssueLineDto> Lines { get; init; } = [];
}

public sealed class IssuePullCandidateLineDto
{
    public long WoMaterialId { get; init; }
    public int LineNo { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long UomId { get; init; }
    public string UomName { get; init; } = string.Empty;
    public string IssueMode { get; init; } = "pick";
    public decimal RequiredQty { get; init; }
    public decimal IssuedQty { get; init; }
    public decimal ReturnedQty { get; init; }
    public decimal BackflushQty { get; init; }
    public decimal StillRequiredQty { get; init; }
    public decimal NetIssuedQty { get; init; }
    public long? DefaultWarehouseId { get; init; }
    public long? DefaultLocationId { get; init; }
}

// ==================== 生产退料 DTO ====================

public sealed class ProdReturnQuery : PageQuery
{
    public string? Keyword { get; set; }
    public int? DocStatus { get; set; }
    public long? WorkOrderId { get; set; }
    public long? WarehouseId { get; set; }
    public bool? NeedInspect { get; set; }
}

public sealed class SaveProdReturnLineRequest
{
    public long? WoMaterialId { get; set; }
    public long MaterialId { get; set; }
    public long? UomId { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public string? Remark { get; set; }
}

public class CreateProdReturnRequest
{
    public string? ReturnNo { get; set; }
    public long WorkOrderId { get; set; }
    public long WarehouseId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public bool NeedInspect { get; set; }
    public string? Remark { get; set; }
    public List<SaveProdReturnLineRequest> Lines { get; set; } = [];
}

public sealed class CreateAndAuditProdReturnRequest : CreateProdReturnRequest
{
    public bool AutoPassInspect { get; set; } = true;
}

public sealed class UpdateProdReturnRequest
{
    public long WarehouseId { get; set; }
    public long? LineSideWarehouseId { get; set; }
    public bool NeedInspect { get; set; }
    public string? Remark { get; set; }
    public List<SaveProdReturnLineRequest> Lines { get; set; } = [];
}

public sealed class InspectProdReturnRequest
{
    public bool Passed { get; set; }
    public string? Remark { get; set; }
}

public sealed class ProdReturnLineDto
{
    public long Id { get; init; }
    public long ReturnId { get; init; }
    public int LineNo { get; init; }
    public long? WoMaterialId { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long UomId { get; init; }
    public string UomCode { get; init; } = string.Empty;
    public string UomName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public string? Remark { get; init; }
}

public sealed class ProdReturnDto
{
    public long Id { get; init; }
    public long OrgId { get; init; }
    public string ReturnNo { get; init; } = string.Empty;
    public long WorkOrderId { get; init; }
    public string WoNo { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long? LineSideWarehouseId { get; init; }
    public string? LineSideWarehouseCode { get; init; }
    public string? LineSideWarehouseName { get; init; }
    public bool NeedInspect { get; init; }
    public bool? InspectPassed { get; init; }
    public long? InspectedBy { get; init; }
    public DateTime? InspectedAt { get; init; }
    public string? InspectRemark { get; init; }
    public int DocStatus { get; init; }
    public long? PostingId { get; init; }
    public long? ReversedPostingId { get; init; }
    public long? AuditedBy { get; init; }
    public DateTime? AuditedAt { get; init; }
    public string? Remark { get; init; }
    public int Version { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public IReadOnlyList<ProdReturnLineDto> Lines { get; init; } = [];
}

/// <summary>
/// 生产领料单、补料单与退料单应用服务契约（B4-01 / B4-02）。
/// </summary>
public interface IMesMaterialService
{
    Task<PagedResult<ProdIssueDto>> GetIssuesAsync(ProdIssueQuery query, CancellationToken ct = default);
    Task<ProdIssueDto> GetIssueByIdAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<IssuePullCandidateLineDto>> GetIssuePullCandidatesAsync(long workOrderId, CancellationToken ct = default);
    Task<ProdIssueDto> CreateIssueAsync(CreateProdIssueRequest request, CancellationToken ct = default);
    Task<ProdIssueDto> CreateAndAuditIssueAsync(CreateAndAuditProdIssueRequest request, CancellationToken ct = default);
    Task<ProdIssueDto> UpdateIssueAsync(long id, UpdateProdIssueRequest request, CancellationToken ct = default);
    Task DeleteIssueAsync(long id, CancellationToken ct = default);
    Task<ProdIssueDto> ReserveIssueAsync(long id, CancellationToken ct = default);
    Task<ProdIssueDto> AuditIssueAsync(long id, AuditProdIssueRequest? request = null, CancellationToken ct = default);
    Task<ProdIssueDto> UnauditIssueAsync(long id, CancellationToken ct = default);
    Task<ProdIssueDto> CancelIssueAsync(long id, CancellationToken ct = default);

    Task<PagedResult<ProdReturnDto>> GetReturnsAsync(ProdReturnQuery query, CancellationToken ct = default);
    Task<ProdReturnDto> GetReturnByIdAsync(long id, CancellationToken ct = default);
    Task<ProdReturnDto> CreateReturnAsync(CreateProdReturnRequest request, CancellationToken ct = default);
    Task<ProdReturnDto> CreateAndAuditReturnAsync(CreateAndAuditProdReturnRequest request, CancellationToken ct = default);
    Task<ProdReturnDto> UpdateReturnAsync(long id, UpdateProdReturnRequest request, CancellationToken ct = default);
    Task DeleteReturnAsync(long id, CancellationToken ct = default);
    Task<ProdReturnDto> InspectReturnAsync(long id, InspectProdReturnRequest request, CancellationToken ct = default);
    Task<ProdReturnDto> AuditReturnAsync(long id, CancellationToken ct = default);
    Task<ProdReturnDto> UnauditReturnAsync(long id, CancellationToken ct = default);
    Task<ProdReturnDto> CancelReturnAsync(long id, CancellationToken ct = default);
}
