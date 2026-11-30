using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Print.Entities;

public static class PrintTemplateStatus
{
    public const int Disabled = 0;
    public const int Enabled = 1;
}

[SugarTable("print_template")]
public class PrintTemplate : EntityBase
{
    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 100)]
    public string Name { get; set; } = string.Empty;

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

    [SugarColumn(ColumnName = "low_code_form_id", IsNullable = true)]
    public long? LowCodeFormId { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = PrintTemplateStatus.Enabled;
}
