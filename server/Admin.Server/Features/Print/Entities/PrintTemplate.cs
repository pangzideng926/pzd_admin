using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Print.Entities;

public static class PrintTemplateStatus
{
    public const int Disabled = 0;
    public const int Enabled = 1;
}

public static class PrintTemplateTypes
{
    public const string Document = "Document";
    public const string UnitLabel = "UnitLabel";
    public const string LotLabel = "LotLabel";
    public const string ContainerLabel = "ContainerLabel";
    public const string ItemLabel = "ItemLabel";

    public static readonly IReadOnlyList<string> All =
    [
        Document,
        UnitLabel,
        LotLabel,
        ContainerLabel,
        ItemLabel
    ];

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && All.Any(t => string.Equals(t, value.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Document;

        var trimmed = value.Trim();
        return All.FirstOrDefault(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) ?? Document;
    }
}

[SugarTable("print_template")]
public class PrintTemplate : EntityBase
{
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "template_type", Length = 32)]
    public string TemplateType { get; set; } = PrintTemplateTypes.Document;

    [SugarColumn(ColumnName = "paper_type", Length = 16)]
    public string PaperType { get; set; } = "A4";

    [SugarColumn(ColumnName = "width", Length = 10, DecimalDigits = 2)]
    public decimal Width { get; set; } = 210m;

    [SugarColumn(ColumnName = "height", Length = 10, DecimalDigits = 2)]
    public decimal Height { get; set; } = 297m;

    [SugarColumn(ColumnName = "orientation", Length = 16)]
    public string Orientation { get; set; } = "portrait";

    [SugarColumn(ColumnName = "template_json", ColumnDataType = "text")]
    public string TemplateJson { get; set; } = "{}";

    [SugarColumn(ColumnName = "sample_data_json", ColumnDataType = "text", IsNullable = true)]
    public string? SampleDataJson { get; set; }

    [SugarColumn(ColumnName = "fields_json", ColumnDataType = "text", IsNullable = true)]
    public string? FieldsJson { get; set; }

    [SugarColumn(ColumnName = "required_fields_json", ColumnDataType = "text", IsNullable = true)]
    public string? RequiredFieldsJson { get; set; }

    [SugarColumn(ColumnName = "low_code_form_id", IsNullable = true)]
    public long? LowCodeFormId { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = PrintTemplateStatus.Enabled;
}
