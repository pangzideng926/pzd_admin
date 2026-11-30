using FluentValidation;

namespace Admin.Server.Features.System.Files;

public sealed class FileDto
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Ext { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string StorageKey { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long UploadedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? FieldCode { get; set; }
}

public sealed class FileBindDto
{
    public long Id { get; set; }
    public long FileId { get; set; }
    public string BizType { get; set; } = string.Empty;
    public long BizId { get; set; }
    public string? FieldCode { get; set; }
}

public sealed class FileBindRequest
{
    public long? FileId { get; set; }
    public List<long>? FileIds { get; set; }
    public string BizType { get; set; } = string.Empty;
    public long BizId { get; set; }
    public string? FieldCode { get; set; }
}

public sealed class FileDownloadResult
{
    public required Stream Content { get; init; }
    public required string ContentType { get; init; }
    public required string FileName { get; init; }
}

public sealed class FileBindRequestValidator : AbstractValidator<FileBindRequest>
{
    public FileBindRequestValidator()
    {
        RuleFor(x => x.BizType)
            .NotEmpty().WithMessage("业务类型不能为空")
            .MaximumLength(64).WithMessage("业务类型长度不能超过64");

        RuleFor(x => x.BizId)
            .GreaterThan(0).WithMessage("业务记录 ID 无效");

        RuleFor(x => x.FieldCode)
            .MaximumLength(64).WithMessage("字段编码长度不能超过64");

        RuleFor(x => x)
            .Must(x => (x.FileId.HasValue && x.FileId.Value > 0)
                       || (x.FileIds is { Count: > 0 } && x.FileIds.Any(id => id > 0)))
            .WithMessage("请至少提供一个有效的文件 ID");
    }
}
