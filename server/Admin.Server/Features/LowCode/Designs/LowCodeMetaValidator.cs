using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Server.Features.LowCode.Entities;
using FluentValidation;
using FluentValidation.Results;

namespace Admin.Server.Features.LowCode.Designs;

public sealed record CompiledColumnMeta(
    string Code,
    string Name,
    string DataType,
    int? Length,
    int? Precision,
    int? Scale,
    bool Required,
    bool Unique,
    string? DefaultValue,
    string? DictCode,
    int Sort);

public sealed record CompiledTableMeta(
    int Role,
    string Code,
    string PhysicalName,
    string Name,
    int Sort,
    IReadOnlyList<CompiledColumnMeta> Columns);

public sealed record CompiledFormMeta(
    string FormCode,
    CompiledTableMeta MainTable,
    IReadOnlyList<CompiledTableMeta> DetailTables)
{
    public IReadOnlyList<CompiledTableMeta> AllTables => [MainTable, .. DetailTables];
}

public static partial class LowCodeMetaValidator
{
    public const string CodePattern = "^[a-z][a-z0-9_]{0,29}$";

    private static readonly JsonSerializerOptions DesignJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> SupportedDataTypes = new(StringComparer.Ordinal)
    {
        "string", "text", "int", "decimal", "date", "datetime", "bool", "dict"
    };

    private static readonly HashSet<string> ReservedColumnNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "id",
        "tenant_id",
        "org_id",
        "created_by",
        "created_at",
        "updated_by",
        "updated_at",
        "is_deleted",
        "main_id",
        "sort"
    };

    [GeneratedRegex(CodePattern, RegexOptions.Compiled)]
    private static partial Regex CodeRegex();

    public static bool IsValidCode(string? code)
        => !string.IsNullOrWhiteSpace(code) && CodeRegex().IsMatch(code);

    public static bool IsReservedColumnName(string? code)
        => !string.IsNullOrWhiteSpace(code) && ReservedColumnNames.Contains(code);

    public static CompiledFormMeta ParseValidateAndCompile(string formCode, string designJson)
    {
        var failures = Validate(formCode, designJson, out var parsed);
        if (failures.Count > 0 || parsed is null)
        {
            throw new ValidationException(failures);
        }

        return CompileMeta(formCode, parsed);
    }

    public static IReadOnlyList<ValidationFailure> Validate(
        string? formCode,
        string designJson,
        out FormDesignModel? parsed)
    {
        var failures = new List<ValidationFailure>();
        parsed = null;

        if (formCode is not null && !IsValidCode(formCode))
        {
            failures.Add(new ValidationFailure("code", "表单编码必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
        }

        if (string.IsNullOrWhiteSpace(designJson))
        {
            failures.Add(new ValidationFailure("designJson", "设计模型不能为空"));
            return failures;
        }

        try
        {
            parsed = JsonSerializer.Deserialize<FormDesignModel>(designJson, DesignJsonOptions);
        }
        catch (JsonException ex)
        {
            failures.Add(new ValidationFailure("designJson", $"设计模型JSON格式无效: {ex.Message}"));
            return failures;
        }

        if (parsed is null)
        {
            failures.Add(new ValidationFailure("designJson", "设计模型不能为空"));
            return failures;
        }

        if (parsed.Layout is not null && parsed.Layout.Columns is < 1 or > 4)
        {
            failures.Add(new ValidationFailure("designJson.layout.columns", "表单列数必须为1到4"));
        }

        if (parsed.Main is null)
        {
            failures.Add(new ValidationFailure("designJson.main", "主表定义不能为空"));
            return failures;
        }

        var usedTableCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!IsValidCode(parsed.Main.Code))
        {
            failures.Add(new ValidationFailure("designJson.main.code", "主表编码必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
        }
        else
        {
            usedTableCodes.Add(parsed.Main.Code);
        }

        if (string.IsNullOrWhiteSpace(parsed.Main.Name))
        {
            failures.Add(new ValidationFailure("designJson.main.name", "主表名称不能为空"));
        }

        ValidateColumns("designJson.main.fields", parsed.Main.Fields ?? [], failures);

        var details = parsed.Details ?? [];
        for (var i = 0; i < details.Count; i++)
        {
            var detail = details[i];
            var prefix = $"designJson.details[{i}]";

            if (!IsValidCode(detail.Code))
            {
                failures.Add(new ValidationFailure($"{prefix}.code", $"子表编码 '{detail.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else if (!usedTableCodes.Add(detail.Code))
            {
                failures.Add(new ValidationFailure($"{prefix}.code", $"表编码 '{detail.Code}' 在当前表单中重复"));
            }

            if (string.IsNullOrWhiteSpace(detail.Name))
            {
                failures.Add(new ValidationFailure($"{prefix}.name", "子表名称不能为空"));
            }

            ValidateColumns($"{prefix}.columns", detail.Columns ?? [], failures);
        }

        return failures;
    }

    public static CompiledFormMeta CompileMeta(string formCode, FormDesignModel design)
    {
        ArgumentNullException.ThrowIfNull(design.Main);

        var mainTable = new CompiledTableMeta(
            Role: LcTableRole.Main,
            Code: design.Main.Code,
            PhysicalName: BuildPhysicalTableName(formCode, design.Main.Code),
            Name: design.Main.Name.Trim(),
            Sort: 0,
            Columns: CompileColumns(design.Main.Fields ?? []));

        var detailTables = (design.Details ?? [])
            .Select((detail, idx) => new CompiledTableMeta(
                Role: LcTableRole.Detail,
                Code: detail.Code,
                PhysicalName: BuildPhysicalTableName(formCode, detail.Code),
                Name: detail.Name.Trim(),
                Sort: idx + 1,
                Columns: CompileColumns(detail.Columns ?? [])))
            .ToArray();

        return new CompiledFormMeta(formCode, mainTable, detailTables);
    }

    public static string BuildPhysicalTableName(string formCode, string tableCode)
        => $"lc_{formCode}_{tableCode}";

    private static void ValidateColumns(
        string basePath,
        IReadOnlyList<FieldDesignModel> fields,
        List<ValidationFailure> failures)
    {
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var prefix = $"{basePath}[{i}]";

            if (!IsValidCode(field.Code))
            {
                failures.Add(new ValidationFailure($"{prefix}.code", $"字段编码 '{field.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else
            {
                if (IsReservedColumnName(field.Code))
                {
                    failures.Add(new ValidationFailure($"{prefix}.code", $"字段编码 '{field.Code}' 为系统保留字段名，不允许使用"));
                }

                if (!seenCodes.Add(field.Code))
                {
                    failures.Add(new ValidationFailure($"{prefix}.code", $"字段编码 '{field.Code}' 在当前表中重复"));
                }
            }

            if (string.IsNullOrWhiteSpace(field.Label))
            {
                failures.Add(new ValidationFailure($"{prefix}.label", "字段标签不能为空"));
            }

            if (string.IsNullOrWhiteSpace(field.DataType) || !SupportedDataTypes.Contains(field.DataType))
            {
                failures.Add(new ValidationFailure($"{prefix}.dataType", $"不支持的数据类型 '{field.DataType}'"));
                continue;
            }

            switch (field.DataType)
            {
                case "string":
                {
                    var len = field.Length ?? 200;
                    if (len is < 1 or > 4000)
                    {
                        failures.Add(new ValidationFailure($"{prefix}.length", "string类型字段长度必须在1到4000之间"));
                    }
                    break;
                }
                case "decimal":
                {
                    var precision = field.Precision ?? 18;
                    var scale = field.Scale ?? (field.Precision.HasValue ? 0 : 2);
                    if (precision is < 1 or > 38)
                    {
                        failures.Add(new ValidationFailure($"{prefix}.precision", "decimal类型精度(precision)必须在1到38之间"));
                    }
                    if (scale < 0 || scale > precision)
                    {
                        failures.Add(new ValidationFailure($"{prefix}.scale", "decimal类型小数位(scale)必须满足 0 <= scale <= precision"));
                    }
                    break;
                }
                case "dict":
                {
                    if (string.IsNullOrWhiteSpace(field.DictCode))
                    {
                        failures.Add(new ValidationFailure($"{prefix}.dictCode", "dict类型字段必须指定字典编码(dictCode)"));
                    }
                    break;
                }
            }
        }
    }

    private static IReadOnlyList<CompiledColumnMeta> CompileColumns(IReadOnlyList<FieldDesignModel> fields)
    {
        var result = new List<CompiledColumnMeta>(fields.Count);
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            int? length = f.DataType switch
            {
                "string" => f.Length ?? 200,
                "dict" => f.Length is >= 1 and <= 4000 ? f.Length : 64,
                _ => null
            };
            int? precision = f.DataType == "decimal" ? (f.Precision ?? 18) : null;
            int? scale = f.DataType == "decimal" ? (f.Scale ?? (f.Precision.HasValue ? 0 : 2)) : null;

            result.Add(new CompiledColumnMeta(
                Code: f.Code,
                Name: f.Label.Trim(),
                DataType: f.DataType,
                Length: length,
                Precision: precision,
                Scale: scale,
                Required: f.Required,
                Unique: f.Unique,
                DefaultValue: SerializeDefaultValue(f.DefaultValue),
                DictCode: f.DataType == "dict" ? f.DictCode?.Trim() : null,
                Sort: i + 1));
        }

        return result;
    }

    private static string? SerializeDefaultValue(JsonElement? defaultValue)
    {
        if (!defaultValue.HasValue)
            return null;

        var element = defaultValue.Value;
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => element.GetRawText(),
            _ => element.GetRawText()
        };
    }
}
