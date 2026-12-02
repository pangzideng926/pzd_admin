namespace Admin.Server.Features.Quality.Entities;

public static class NonconformingReviewStatuses
{
    public const string Pending = "pending";
    public const string Disposed = "disposed";
    public const string Cancelled = "cancelled";
}

public static class NonconformingDispositions
{
    public const string Return = "return";
    public const string Concession = "concession";
    public const string Scrap = "scrap";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Return,
        Concession,
        Scrap
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

public static class QualityPermissions
{
    public const string ReviewSelect = "qm:review:select";
    public const string ReviewDispose = "qm:review:dispose";
}

public static class QualityNumberRules
{
    public const string NonconformingReview = "qm_mrb_review_no";
    public const string DefaultPattern = "MRB-{yyyyMMdd}-{seq:4}";
}
