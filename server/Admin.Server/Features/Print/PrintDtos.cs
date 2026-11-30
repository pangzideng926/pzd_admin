using Admin.Framework.Web;
using Admin.Server.Features.Print.Entities;
using FluentValidation;

namespace Admin.Server.Features.Print;

public sealed class PrintTemplatePageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? TemplateType { get; set; }
    public long? LowCodeFormId { get; set; }
    public int? Status { get; set; }
}

public sealed class PrintTemplateDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string TemplateType { get; init; } = PrintTemplateTypes.Document;
    public string PaperType { get; init; } = "A4";
    public decimal Width { get; init; }
    public decimal Height { get; init; }
    public string Orientation { get; init; } = "portrait";
    public string TemplateJson { get; init; } = "{}";
    public string? SampleDataJson { get; init; }
    public string? FieldsJson { get; init; }
    public List<string> RequiredFields { get; init; } = [];
    public long? LowCodeFormId { get; init; }
    public string? LowCodeFormName { get; init; }
    public int Status { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

public sealed class PrintTemplateSaveRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string TemplateType { get; set; } = PrintTemplateTypes.Document;
    public string PaperType { get; set; } = "A4";
    public decimal Width { get; set; } = 210m;
    public decimal Height { get; set; } = 297m;
    public string Orientation { get; set; } = "portrait";
    public string TemplateJson { get; set; } = "{}";
    public string? SampleDataJson { get; set; }
    public string? FieldsJson { get; set; }
    public List<string> RequiredFields { get; set; } = [];
    public long? LowCodeFormId { get; set; }
    public int Status { get; set; } = 1;
}

public sealed class PrintFormFieldsDto
{
    public long FormId { get; init; }
    public string FormCode { get; init; } = string.Empty;
    public string FormName { get; init; } = string.Empty;
    public List<PrintFieldItemDto> MainFields { get; init; } = [];
    public List<PrintDetailTableDto> DetailTables { get; init; } = [];
}

public sealed class PrintFieldItemDto
{
    public string Field { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public string? DictCode { get; init; }
}

public sealed class PrintDetailTableDto
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<PrintFieldItemDto> Columns { get; init; } = [];
}

public sealed class PrintTemplateSaveRequestValidator : AbstractValidator<PrintTemplateSaveRequest>
{
    public PrintTemplateSaveRequestValidator()
    {
        RuleFor(x => x.Code)
            .NotEmpty().WithMessage("模板编码不能为空")
            .MaximumLength(64).WithMessage("模板编码长度不能超过64个字符");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("模板名称不能为空")
            .MaximumLength(100).WithMessage("模板名称长度不能超过100个字符");

        RuleFor(x => x.TemplateType)
            .NotEmpty().WithMessage("模板类型不能为空")
            .Must(PrintTemplateTypes.IsValid)
            .WithMessage("模板类型必须为 Document、UnitLabel、LotLabel、ContainerLabel 或 ItemLabel");

        RuleFor(x => x.PaperType)
            .NotEmpty().WithMessage("纸张类型不能为空")
            .Must(IsValidPaperType).WithMessage("纸张类型必须为 A4、A5 或 Custom");

        RuleFor(x => x.Width)
            .GreaterThan(0).WithMessage("纸张宽度必须大于0");

        RuleFor(x => x.Height)
            .GreaterThan(0).WithMessage("纸张高度必须大于0");

        RuleFor(x => x.Orientation)
            .NotEmpty().WithMessage("纸张方向不能为空")
            .Must(IsValidOrientation).WithMessage("纸张方向必须为 portrait 或 landscape");

        RuleFor(x => x.TemplateJson)
            .NotEmpty().WithMessage("模板设计JSON不能为空");

        RuleFor(x => x.Status)
            .InclusiveBetween(0, 1).WithMessage("状态必须为0或1");
    }

    private static bool IsValidPaperType(string? value)
        => string.Equals(value, "A4", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "A5", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "Custom", StringComparison.OrdinalIgnoreCase);

    private static bool IsValidOrientation(string? value)
        => string.Equals(value, "portrait", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value, "landscape", StringComparison.OrdinalIgnoreCase);
}

public sealed class PrintRequestSubmitRequest
{
    public string RequestId { get; set; } = string.Empty;
    public string TemplateCode { get; set; } = string.Empty;
    public string BizType { get; set; } = string.Empty;
    public List<string> BizIds { get; set; } = [];
    public int Copies { get; set; } = 1;
    public string Terminal { get; set; } = PrintTerminals.Browser;
    public string? Printer { get; set; }
    public bool IsReprint { get; set; }
    public List<Dictionary<string, object?>>? Records { get; set; }
}

public sealed class PrintRequestSubmitRequestValidator : AbstractValidator<PrintRequestSubmitRequest>
{
    public PrintRequestSubmitRequestValidator()
    {
        RuleFor(x => x.RequestId)
            .NotEmpty().WithMessage("请求ID不能为空")
            .MaximumLength(128).WithMessage("请求ID长度不能超过128个字符");

        RuleFor(x => x.TemplateCode)
            .NotEmpty().WithMessage("模板编码不能为空")
            .MaximumLength(64).WithMessage("模板编码长度不能超过64个字符");

        RuleFor(x => x.BizType)
            .MaximumLength(64).WithMessage("业务类型长度不能超过64个字符");

        RuleFor(x => x.Copies)
            .GreaterThanOrEqualTo(1).WithMessage("打印份数不能小于1");

        RuleFor(x => x.Terminal)
            .NotEmpty().WithMessage("终端类型不能为空")
            .Must(PrintTerminals.IsValid).WithMessage("终端类型必须为 Browser、Pda 或 Service");

        RuleFor(x => x.Printer)
            .MaximumLength(128).WithMessage("打印机名称长度不能超过128个字符");
    }
}

public sealed class PrintRequestStatusUpdateRequest
{
    public string Status { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
}

public sealed class PrintRequestStatusUpdateRequestValidator : AbstractValidator<PrintRequestStatusUpdateRequest>
{
    public PrintRequestStatusUpdateRequestValidator()
    {
        RuleFor(x => x.Status)
            .NotEmpty().WithMessage("状态不能为空")
            .Must(PrintRequestStatuses.IsValidUpdateStatus)
            .WithMessage("状态必须为 Printed 或 Failed");

        RuleFor(x => x.ErrorMessage)
            .MaximumLength(500).WithMessage("错误信息长度不能超过500个字符");
    }
}

public sealed class PrintRequestPageQuery : PageQuery
{
    public string? Keyword { get; set; }
    public string? TemplateCode { get; set; }
    public string? BizType { get; set; }
    public string? BizId { get; set; }
    public long? SubmittedBy { get; set; }
    public bool? IsReprint { get; set; }
    public string? Status { get; set; }
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
}

public sealed class PrintRequestDto
{
    public long Id { get; init; }
    public string RequestId { get; init; } = string.Empty;
    public string TemplateCode { get; init; } = string.Empty;
    public string? TemplateName { get; init; }
    public string TemplateType { get; init; } = PrintTemplateTypes.Document;
    public string BizType { get; init; } = string.Empty;
    public List<string> BizIds { get; init; } = [];
    public int Copies { get; init; }
    public string Terminal { get; init; } = PrintTerminals.Browser;
    public string? Printer { get; init; }
    public bool IsReprint { get; init; }
    public string Status { get; init; } = PrintRequestStatuses.Submitted;
    public string? ErrorMessage { get; init; }
    public long SubmittedBy { get; init; }
    public string? SubmittedByName { get; init; }
    public DateTime SubmittedAt { get; init; }
    public string? TraceId { get; init; }
    public bool Duplicated { get; init; }
}

public sealed class PrintSummaryItemDto
{
    public string BizId { get; init; } = string.Empty;
    public int PrintCount { get; init; }
    public DateTime? LastPrintedAt { get; init; }
}
