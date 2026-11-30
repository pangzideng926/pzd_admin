using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Print.Entities;

public static class PrintTerminals
{
    public const string Browser = "Browser";
    public const string Pda = "Pda";
    public const string Service = "Service";

    public static readonly IReadOnlyList<string> All =
    [
        Browser,
        Pda,
        Service
    ];

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && All.Any(t => string.Equals(t, value.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Browser;

        var trimmed = value.Trim();
        return All.FirstOrDefault(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) ?? Browser;
    }
}

public static class PrintRequestStatuses
{
    public const string Submitted = "Submitted";
    public const string Printed = "Printed";
    public const string Failed = "Failed";

    public static readonly IReadOnlyList<string> All =
    [
        Submitted,
        Printed,
        Failed
    ];

    public static readonly IReadOnlyList<string> Updatable =
    [
        Printed,
        Failed
    ];

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && All.Any(s => string.Equals(s, value.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsValidUpdateStatus(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && Updatable.Any(s => string.Equals(s, value.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string? TryNormalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeUpdateStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Printed;

        var trimmed = value.Trim();
        return Updatable.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? Printed;
    }
}

[SugarTable("print_request")]
public class PrintRequest : EntityBase
{
    [SugarColumn(ColumnName = "request_id", Length = 128)]
    public string RequestId { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "template_code", Length = 64)]
    public string TemplateCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "biz_type", Length = 64)]
    public string BizType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "biz_ids_json", ColumnDataType = "text")]
    public string BizIdsJson { get; set; } = "[]";

    [SugarColumn(ColumnName = "copies")]
    public int Copies { get; set; } = 1;

    [SugarColumn(ColumnName = "terminal", Length = 16)]
    public string Terminal { get; set; } = PrintTerminals.Browser;

    [SugarColumn(ColumnName = "printer", Length = 128, IsNullable = true)]
    public string? Printer { get; set; }

    [SugarColumn(ColumnName = "is_reprint")]
    public bool IsReprint { get; set; }

    [SugarColumn(ColumnName = "status", Length = 16)]
    public string Status { get; set; } = PrintRequestStatuses.Submitted;

    [SugarColumn(ColumnName = "error_message", Length = 500, IsNullable = true)]
    public string? ErrorMessage { get; set; }

    [SugarColumn(ColumnName = "submitted_by")]
    public long SubmittedBy { get; set; }

    [SugarColumn(ColumnName = "submitted_at")]
    public DateTime SubmittedAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }
}
