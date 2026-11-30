using Admin.Framework.Web;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 导入预览表单绑定模型（兼容 Swagger multipart/form-data 描述）。
/// </summary>
public sealed class ImportPreviewFormRequest
{
    public IFormFile? File { get; set; }
}

/// <summary>
/// 执行导入表单绑定模型（兼容 Swagger multipart/form-data 描述）。
/// </summary>
public sealed class ImportExecuteFormRequest
{
    public IFormFile? File { get; set; }
    public string? Options { get; set; }
}

/// <summary>
/// 导入预览中的可映射字段描述（已剔除 Hidden / ReadOnly 与系统保留列）。
/// </summary>
public sealed class ImportFieldOptionDto
{
    public string Code { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string DataType { get; init; } = "string";
    public string Control { get; init; } = "input";
    public bool Required { get; init; }
    public bool Unique { get; init; }
    public bool IsSerial { get; init; }
}

/// <summary>
/// 导入预览中的明细表可映射字段集合。
/// </summary>
public sealed class ImportDetailSchemaDto
{
    public string Code { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public List<ImportFieldOptionDto> Fields { get; init; } = [];
}

/// <summary>
/// 导入字段映射结构（单头映射 + 可选主从明细映射与分组列）。
/// </summary>
public sealed class ImportMappingConfigDto
{
    /// <summary>单头字段映射（键为单头字段编码，值为导入文件列名）。</summary>
    public Dictionary<string, string> HeaderMapping { get; set; } = new(StringComparer.Ordinal);

    /// <summary>可选明细表编码。</summary>
    public string? DetailCode { get; set; }

    /// <summary>明细字段映射（键为明细字段编码，值为导入文件列名）。</summary>
    public Dictionary<string, string>? DetailMapping { get; set; }

    /// <summary>主从导入分组列名（按该列值合并同一单据的明细行）。</summary>
    public string? GroupByColumn { get; set; }
}

/// <summary>
/// 导入文件解析与自动映射预览响应。
/// </summary>
public sealed class ImportPreviewResponse
{
    public string FileName { get; init; } = string.Empty;
    public List<string> Columns { get; init; } = [];
    public List<Dictionary<string, object?>> SampleRows { get; init; } = [];
    public int TotalRows { get; init; }
    public List<ImportFieldOptionDto> HeaderFields { get; init; } = [];
    public List<ImportDetailSchemaDto> Details { get; init; } = [];
    public ImportMappingConfigDto SuggestedMapping { get; init; } = new();
}

/// <summary>
/// 执行导入请求参数（随 multipart/form-data 的 options JSON 字段传入）。
/// </summary>
public sealed class ImportExecuteOptions
{
    /// <summary>单头字段映射（键为单头字段编码，值为导入文件列名）。</summary>
    public Dictionary<string, string>? HeaderMapping { get; set; }

    /// <summary>可选明细表编码。</summary>
    public string? DetailCode { get; set; }

    /// <summary>明细字段映射（键为明细字段编码，值为导入文件列名）。</summary>
    public Dictionary<string, string>? DetailMapping { get; set; }

    /// <summary>主从导入分组列名。</summary>
    public string? GroupByColumn { get; set; }

    /// <summary>导入事务模式：partial（部分成功）或 rollback（全部回滚）。</summary>
    public string Mode { get; set; } = "partial";

    /// <summary>当前使用的映射方案名称（仅用于记录日志）。</summary>
    public string? MappingName { get; set; }

    /// <summary>若非空且映射合法，则同步保存或更新为该名称的映射方案。</summary>
    public string? SaveMappingAs { get; set; }
}

/// <summary>
/// 导入失败行明细 DTO。
/// </summary>
public sealed class ImportRowErrorDto
{
    public int RowNumber { get; init; }
    public string Reason { get; init; } = string.Empty;
    public Dictionary<string, object?> RawRow { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// 导入执行结果 DTO。
/// </summary>
public sealed class ImportExecuteResult
{
    public long LogId { get; init; }
    public string Status { get; init; } = "Succeeded";
    public string Mode { get; init; } = "partial";
    public int TotalRows { get; init; }
    public int SuccessRows { get; init; }
    public int FailedRows { get; init; }
    public List<ImportRowErrorDto> Errors { get; init; } = [];
}

/// <summary>
/// 导入字段映射方案响应 DTO。
/// </summary>
public sealed class ImportMappingDto
{
    public long Id { get; init; }
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public Dictionary<string, string> HeaderMapping { get; init; } = new(StringComparer.Ordinal);
    public string? DetailCode { get; init; }
    public Dictionary<string, string> DetailMapping { get; init; } = new(StringComparer.Ordinal);
    public string? GroupByColumn { get; init; }
    public string MappingJson { get; init; } = "{}";
    public bool IsDefault { get; init; }
    public long CreatedByUserId { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>
/// 新建或修改导入字段映射方案请求。
/// </summary>
public sealed class SaveImportMappingRequest
{
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, string>? HeaderMapping { get; set; }
    public string? DetailCode { get; set; }
    public Dictionary<string, string>? DetailMapping { get; set; }
    public string? GroupByColumn { get; set; }
    public string? MappingJson { get; set; }
    public bool IsDefault { get; set; }
}

/// <summary>
/// 保存导入映射方案请求校验器。
/// </summary>
public sealed class SaveImportMappingRequestValidator : AbstractValidator<SaveImportMappingRequest>
{
    public SaveImportMappingRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("映射方案名称不能为空")
            .MaximumLength(100).WithMessage("映射方案名称长度不能超过100个字符");
    }
}

/// <summary>
/// 导入历史日志分页查询参数。
/// </summary>
public sealed class ImportLogQueryRequest : PageQuery
{
    /// <summary>可选按状态过滤：Succeeded | Partial | Failed。</summary>
    public string? Status { get; set; }
}

/// <summary>
/// 导入历史记录列表项 DTO。
/// </summary>
public sealed class ImportLogListItemDto
{
    public long Id { get; init; }
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string? MappingName { get; init; }
    public string Mode { get; init; } = "partial";
    public int TotalRows { get; init; }
    public int SuccessRows { get; init; }
    public int FailedRows { get; init; }
    public string Status { get; init; } = "Succeeded";
    public long OperatorId { get; init; }
    public string OperatorAccount { get; init; } = string.Empty;
    public string OperatorName { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
}

/// <summary>
/// 导入历史记录详情 DTO（含失败行明细）。
/// </summary>
public sealed class ImportLogDetailDto
{
    public long Id { get; init; }
    public long PageId { get; init; }
    public string PageCode { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string? MappingName { get; init; }
    public string Mode { get; init; } = "partial";
    public int TotalRows { get; init; }
    public int SuccessRows { get; init; }
    public int FailedRows { get; init; }
    public string Status { get; init; } = "Succeeded";
    public string? ErrorsJson { get; init; }
    public List<ImportRowErrorDto> Errors { get; init; } = [];
    public long OperatorId { get; init; }
    public string OperatorAccount { get; init; } = string.Empty;
    public string OperatorName { get; init; } = string.Empty;
    public DateTime CreatedAt { get; init; }
}
