using Admin.Framework.Web;

namespace Admin.Server.Features.Quality;

public sealed class NonconformingReviewPageQuery : PageQuery
{
    public string? Status { get; set; }
    public string? Disposition { get; set; }
    public string? Keyword { get; set; }
}

public sealed class NonconformingReviewDto
{
    public long Id { get; set; }
    public string ReviewNo { get; set; } = string.Empty;
    public long IqcId { get; set; }
    public long IqcLineId { get; set; }
    public string IqcDocNo { get; set; } = string.Empty;
    public long? PartnerId { get; set; }
    public string? PartnerName { get; set; }
    public long MaterialId { get; set; }
    public string MaterialCode { get; set; } = string.Empty;
    public string MaterialName { get; set; } = string.Empty;
    public long? UomId { get; set; }
    public string? UomName { get; set; }
    public long WarehouseId { get; set; }
    public string WarehouseName { get; set; } = string.Empty;
    public long LocationId { get; set; }
    public string LocationName { get; set; } = string.Empty;
    public string LotNo { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public long FreezePostingId { get; set; }
    public long? LockId { get; set; }
    public string? DefectDesc { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Disposition { get; set; }
    public string? DispositionReason { get; set; }
    public string? ResultDocType { get; set; }
    public string? ResultDocTypeName { get; set; }
    public long? ResultDocId { get; set; }
    public string? ResultDocNo { get; set; }
    public string? ResultDocPath { get; set; }
    public long? TaskId { get; set; }
    public long? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class NonconformingReviewPageDto
{
    public IReadOnlyList<NonconformingReviewDto> Items { get; set; } = [];
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int PendingCount { get; set; }
    public int DisposedCount { get; set; }
}

public sealed class DisposeNonconformingRequest
{
    public string Disposition { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public long? TargetWarehouseId { get; set; }
    public long? TargetLocationId { get; set; }
}
