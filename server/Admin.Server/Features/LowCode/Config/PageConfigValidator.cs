using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using FluentValidation;
using FluentValidation.Results;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 标准化的页面配置校验错误项（与前端共享错误码）。
/// </summary>
public sealed record PageValidationError(string Code, string Path, string Message);

/// <summary>
/// 编译后的物理字段元数据。
/// </summary>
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

/// <summary>
/// 编译后的物理表元数据。
/// </summary>
public sealed record CompiledTableMeta(
    int Role,
    string Code,
    string PhysicalName,
    string Name,
    int Sort,
    bool HasAuditColumns,
    IReadOnlyList<CompiledColumnMeta> Columns);

/// <summary>
/// 编译后的页面物理结构总览。
/// </summary>
public sealed record CompiledPageMeta(
    string PageCode,
    bool HasAuditColumns,
    CompiledTableMeta HeaderTable,
    IReadOnlyList<CompiledTableMeta> DetailTables)
{
    /// <summary>包含单头表及全部单身表。</summary>
    public IReadOnlyList<CompiledTableMeta> AllTables => [HeaderTable, .. DetailTables];
}

/// <summary>
/// 低代码页面配置（<see cref="PageConfig"/>）校验与编译核心逻辑。
/// </summary>
public static partial class PageConfigValidator
{
    public const string CodePattern = "^[a-z][a-z0-9_]{0,29}$";

    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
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
        "row_version",
        "doc_status",
        "confirmed_by",
        "confirmed_at",
        "audited_by",
        "audited_at",
        "header_id",
        "sort"
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedControlsByDataType =
        new(StringComparer.Ordinal)
        {
            ["string"] = new(StringComparer.Ordinal)
            {
                "input", "textarea", "select", "multiSelect", "radio", "lookup", "serial", "currentUser", "currentOrg"
            },
            ["text"] = new(StringComparer.Ordinal)
            {
                "input", "textarea", "multiSelect"
            },
            ["int"] = new(StringComparer.Ordinal)
            {
                "int", "select", "radio", "lookup", "currentUser", "currentOrg"
            },
            ["decimal"] = new(StringComparer.Ordinal)
            {
                "decimal", "money"
            },
            ["date"] = new(StringComparer.Ordinal)
            {
                "date"
            },
            ["datetime"] = new(StringComparer.Ordinal)
            {
                "datetime"
            },
            ["bool"] = new(StringComparer.Ordinal)
            {
                "switch"
            }
        };

    private static readonly HashSet<string> SelectionControls = new(StringComparer.Ordinal)
    {
        "select", "multiSelect", "radio", "lookup"
    };

    private static readonly HashSet<string> SystemRuleAccessibleFields = new(StringComparer.Ordinal)
    {
        "id", "doc_status"
    };

    [GeneratedRegex(CodePattern, RegexOptions.Compiled)]
    private static partial Regex CodeRegex();

    /// <summary>校验编码格式是否满足 <c>^[a-z][a-z0-9_]{0,29}$</c>。</summary>
    public static bool IsValidCode(string? code)
        => !string.IsNullOrWhiteSpace(code) && CodeRegex().IsMatch(code);

    /// <summary>判断编码是否为系统保留字段名。</summary>
    public static bool IsReservedColumnName(string? code)
        => !string.IsNullOrWhiteSpace(code) && ReservedColumnNames.Contains(code);

    /// <summary>解析配置 JSON，执行完整校验并返回编译后的物理元数据；校验失败抛出 <see cref="ValidationException"/>。</summary>
    public static CompiledPageMeta ParseValidateAndCompile(string configJson, out PageConfig config)
    {
        var errors = ValidateJson(configJson, out var parsed);
        if (errors.Count > 0 || parsed is null)
        {
            throw ToValidationException(errors);
        }

        config = parsed;
        return CompileMeta(parsed);
    }

    /// <summary>校验强类型 <see cref="PageConfig"/> 并在失败时抛出 <see cref="ValidationException"/>。</summary>
    public static CompiledPageMeta ValidateAndCompile(PageConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = Validate(config);
        if (errors.Count > 0)
        {
            throw ToValidationException(errors);
        }

        return CompileMeta(config);
    }

    /// <summary>反序列化并校验配置 JSON。</summary>
    public static IReadOnlyList<PageValidationError> ValidateJson(string configJson, out PageConfig? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return [new PageValidationError("INVALID_JSON", "config", "页面配置不能为空")];
        }

        try
        {
            parsed = JsonSerializer.Deserialize<PageConfig>(configJson, JsonOptions);
        }
        catch (JsonException ex)
        {
            return [new PageValidationError("INVALID_JSON", "config", $"页面配置 JSON 格式无效: {ex.Message}")];
        }

        if (parsed is null)
        {
            return [new PageValidationError("INVALID_JSON", "config", "页面配置不能为空")];
        }

        return Validate(parsed);
    }

    /// <summary>校验 <see cref="PageConfig"/> 实例，返回全部错误项列表。</summary>
    public static IReadOnlyList<PageValidationError> Validate(PageConfig config)
    {
        var errors = new List<PageValidationError>();

        // 1. 基本信息校验
        var basic = config.Basic ?? new PageBasicConfig();
        if (!IsValidCode(basic.Code))
        {
            errors.Add(new PageValidationError(
                "INVALID_CODE",
                "basic.code",
                $"页面编码 '{basic.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
        }

        if (string.IsNullOrWhiteSpace(basic.Name))
        {
            errors.Add(new PageValidationError("REQUIRED_VALUE", "basic.name", "页面名称不能为空"));
        }

        if (basic.Layout is not ("single" or "masterDetail"))
        {
            errors.Add(new PageValidationError("INVALID_ENUM", "basic.layout", "页面布局必须为 single 或 masterDetail"));
        }

        if (basic.Audit is not ("none" or "confirmAudit"))
        {
            errors.Add(new PageValidationError("INVALID_ENUM", "basic.audit", "审核模式必须为 none 或 confirmAudit"));
        }

        if (basic.OpenMode is not ("drawer" or "tab"))
        {
            errors.Add(new PageValidationError("INVALID_ENUM", "basic.openMode", "打开方式必须为 drawer 或 tab"));
        }

        if (basic.Drawer is not null && (basic.Drawer.Size < 10 || basic.Drawer.Size > 100))
        {
            errors.Add(new PageValidationError("INVALID_DRAWER_SIZE", "basic.drawer.size", "抽屉尺寸必须在 10 到 100 之间"));
        }

        // 2. 单头配置与字段校验
        var header = config.Header ?? new PageHeaderConfig();
        if (header.Columns is < 1 or > 4)
        {
            errors.Add(new PageValidationError("INVALID_COLUMNS", "header.columns", "单头栅格列数必须为 1 到 4"));
        }

        var groupCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = header.Groups ?? [];
        for (var i = 0; i < groups.Count; i++)
        {
            var grp = groups[i];
            var path = $"header.groups[{i}]";
            if (!IsValidCode(grp.Code))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{path}.code",
                    $"分组编码 '{grp.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else if (!groupCodes.Add(grp.Code))
            {
                errors.Add(new PageValidationError(
                    "DUPLICATE_CODE",
                    $"{path}.code",
                    $"分组编码 '{grp.Code}' 重复"));
            }
        }

        var headerFieldCodes = ValidateFields("header.fields", header.Fields ?? [], errors);

        // 3. 单身明细表校验
        var details = config.Details ?? [];
        if (string.Equals(basic.Layout, "masterDetail", StringComparison.Ordinal) && details.Count == 0)
        {
            errors.Add(new PageValidationError("MISSING_DETAIL_TABLE", "details", "主从布局页面至少需要配置一张明细表"));
        }

        var detailCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var detailFieldsByCode = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < details.Count; i++)
        {
            var detail = details[i];
            var prefix = $"details[{i}]";

            if (!IsValidCode(detail.Code))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{prefix}.code",
                    $"明细表编码 '{detail.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else if (!detailCodes.Add(detail.Code))
            {
                errors.Add(new PageValidationError(
                    "DUPLICATE_CODE",
                    $"{prefix}.code",
                    $"明细表编码 '{detail.Code}' 重复"));
            }

            if (string.IsNullOrWhiteSpace(detail.Title))
            {
                errors.Add(new PageValidationError("REQUIRED_VALUE", $"{prefix}.title", "明细表标题不能为空"));
            }

            var detailFieldSet = ValidateFields($"{prefix}.fields", detail.Fields ?? [], errors);
            if (!string.IsNullOrWhiteSpace(detail.Code) && !detailFieldsByCode.ContainsKey(detail.Code))
            {
                detailFieldsByCode[detail.Code] = detailFieldSet;
            }

            if (detail.UniqueBy is { Count: > 0 })
            {
                for (var uIdx = 0; uIdx < detail.UniqueBy.Count; uIdx++)
                {
                    var uniqueCol = detail.UniqueBy[uIdx];
                    if (string.IsNullOrWhiteSpace(uniqueCol) || !detailFieldSet.Contains(uniqueCol))
                    {
                        errors.Add(new PageValidationError(
                            "INVALID_UNIQUE_BY",
                            $"{prefix}.uniqueBy[{uIdx}]",
                            $"明细表 '{detail.Code}' 的行唯一键字段 '{uniqueCol}' 不存在"));
                    }
                }
            }
        }

        // 4. 自定义操作编码校验
        var customActions = config.Actions?.Custom ?? [];
        var actionCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < customActions.Count; i++)
        {
            var action = customActions[i];
            var path = $"actions.custom[{i}]";
            if (!IsValidCode(action.Code))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{path}.code",
                    $"自定义操作编码 '{action.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else if (!actionCodes.Add(action.Code))
            {
                errors.Add(new PageValidationError(
                    "DUPLICATE_CODE",
                    $"{path}.code",
                    $"自定义操作编码 '{action.Code}' 重复"));
            }
        }

        // 5. 规则目标字段及表达式变量引用校验
        var rules = config.Rules ?? [];
        for (var i = 0; i < rules.Count; i++)
        {
            ValidateRule($"rules[{i}]", rules[i], headerFieldCodes, detailFieldsByCode, errors);
        }

        return errors;
    }

    /// <summary>将通过校验的 <see cref="PageConfig"/> 编译为物理表结构元数据。</summary>
    public static CompiledPageMeta CompileMeta(PageConfig config)
    {
        var pageCode = config.Basic.Code.Trim();
        var hasAuditColumns = string.Equals(config.Basic.Audit, "confirmAudit", StringComparison.Ordinal);

        var headerTable = new CompiledTableMeta(
            Role: LcTableRole.Header,
            Code: "header",
            PhysicalName: $"lc_{pageCode}",
            Name: string.IsNullOrWhiteSpace(config.Basic.Name) ? pageCode : config.Basic.Name.Trim(),
            Sort: 0,
            HasAuditColumns: hasAuditColumns,
            Columns: CompileColumns(config.Header.Fields ?? []));

        var detailTables = (config.Details ?? [])
            .Select((detail, idx) => new CompiledTableMeta(
                Role: LcTableRole.Detail,
                Code: detail.Code.Trim(),
                PhysicalName: $"lc_{pageCode}_{detail.Code.Trim()}",
                Name: string.IsNullOrWhiteSpace(detail.Title) ? detail.Code.Trim() : detail.Title.Trim(),
                Sort: idx + 1,
                HasAuditColumns: false,
                Columns: CompileColumns(detail.Fields ?? [])))
            .ToArray();

        return new CompiledPageMeta(pageCode, hasAuditColumns, headerTable, detailTables);
    }

    /// <summary>将校验错误列表转换为 <see cref="ValidationException"/>。</summary>
    public static ValidationException ToValidationException(IEnumerable<PageValidationError> errors)
    {
        var failures = errors.Select(e => new ValidationFailure(e.Path, e.Message) { ErrorCode = e.Code });
        return new ValidationException(failures);
    }

    private static HashSet<string> ValidateFields(
        string basePath,
        IReadOnlyList<FieldConfig> fields,
        List<PageValidationError> errors)
    {
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            var prefix = $"{basePath}[{i}]";

            if (!IsValidCode(field.Code))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{prefix}.code",
                    $"字段编码 '{field.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else
            {
                if (IsReservedColumnName(field.Code))
                {
                    errors.Add(new PageValidationError(
                        "RESERVED_COLUMN",
                        $"{prefix}.code",
                        $"字段编码 '{field.Code}' 为系统保留字段名，不允许使用"));
                }

                if (!seenCodes.Add(field.Code))
                {
                    errors.Add(new PageValidationError(
                        "DUPLICATE_CODE",
                        $"{prefix}.code",
                        $"字段编码 '{field.Code}' 在当前表中重复"));
                }
            }

            if (string.IsNullOrWhiteSpace(field.Label))
            {
                errors.Add(new PageValidationError("REQUIRED_VALUE", $"{prefix}.label", "字段标签不能为空"));
            }

            if (string.IsNullOrWhiteSpace(field.DataType)
                || !AllowedControlsByDataType.TryGetValue(field.DataType, out var allowedControls))
            {
                errors.Add(new PageValidationError(
                    "CONTROL_DATATYPE_MISMATCH",
                    $"{prefix}.dataType",
                    $"不支持的数据类型 '{field.DataType}'"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(field.Control) || !allowedControls.Contains(field.Control))
            {
                errors.Add(new PageValidationError(
                    "CONTROL_DATATYPE_MISMATCH",
                    $"{prefix}.control",
                    $"数据类型 '{field.DataType}' 不支持控件 '{field.Control}'"));
            }

            if (SelectionControls.Contains(field.Control) && !IsValidDataSource(field.Source))
            {
                errors.Add(new PageValidationError(
                    "MISSING_SOURCE",
                    $"{prefix}.source",
                    $"选择类控件 '{field.Control}' 必须配置有效的数据源"));
            }

            if (field.DataType == "string")
            {
                var length = field.Length ?? 200;
                if (length is < 1 or > 4000)
                {
                    errors.Add(new PageValidationError(
                        "INVALID_LENGTH",
                        $"{prefix}.length",
                        "string 类型字段长度必须在 1 到 4000 之间"));
                }
            }
            else if (field.DataType == "decimal")
            {
                var precision = field.Precision ?? 18;
                var scale = field.Scale ?? (field.Precision.HasValue ? 0 : 2);
                if (precision is < 1 or > 38 || scale < 0 || scale > precision)
                {
                    errors.Add(new PageValidationError(
                        "INVALID_DECIMAL",
                        $"{prefix}.precision",
                        "decimal 类型必须满足 1 <= precision <= 38 且 0 <= scale <= precision"));
                }
            }
        }

        return seenCodes;
    }

    private static bool IsValidDataSource(DataSourceRef? source)
    {
        if (source is null)
            return false;

        return source.Type switch
        {
            "dict" => !string.IsNullOrWhiteSpace(source.DictCode),
            "options" => source.Options is { Count: > 0 },
            "page" => !string.IsNullOrWhiteSpace(source.PageCode)
                      && !string.IsNullOrWhiteSpace(source.ValueField)
                      && !string.IsNullOrWhiteSpace(source.LabelField),
            "entity" => source.Entity is "user" or "org" or "post",
            "sql" => !string.IsNullOrWhiteSpace(source.DatasourceCode),
            null or "" => !string.IsNullOrWhiteSpace(source.DictCode)
                          || source.Options is { Count: > 0 }
                          || !string.IsNullOrWhiteSpace(source.PageCode)
                          || !string.IsNullOrWhiteSpace(source.Entity)
                          || !string.IsNullOrWhiteSpace(source.DatasourceCode),
            _ => false
        };
    }

    private static void ValidateRule(
        string prefix,
        PageRuleConfig rule,
        HashSet<string> headerFieldCodes,
        Dictionary<string, HashSet<string>> detailFieldsByCode,
        List<PageValidationError> errors)
    {
        var isHeaderScope = rule.Scope is null || rule.Scope.IsHeader;
        var detailScopeCode = rule.Scope is { IsDetail: true } ? rule.Scope.Detail : null;
        var invalidScope = rule.Scope is not null && !rule.Scope.IsHeader && !rule.Scope.IsDetail;

        HashSet<string>? scopedDetailFields = null;
        if (detailScopeCode is not null)
        {
            detailFieldsByCode.TryGetValue(detailScopeCode, out scopedDetailFields);
        }

        // Compute 规则必须有有效 target，Validate 规则若填写 target 也必须存在
        if (string.Equals(rule.Type, "compute", StringComparison.Ordinal))
        {
            if (invalidScope
                || string.IsNullOrWhiteSpace(rule.Target)
                || (isHeaderScope && !headerFieldCodes.Contains(rule.Target))
                || (detailScopeCode is not null && (scopedDetailFields is null || !scopedDetailFields.Contains(rule.Target))))
            {
                errors.Add(new PageValidationError(
                    "INVALID_RULE_TARGET",
                    $"{prefix}.target",
                    $"计算规则 '{rule.Id}' 的目标字段 '{rule.Target}' 在当前作用域中不存在"));
            }
        }
        else if (!string.IsNullOrWhiteSpace(rule.Target))
        {
            var exists = isHeaderScope
                ? headerFieldCodes.Contains(rule.Target)
                : scopedDetailFields is not null && scopedDetailFields.Contains(rule.Target);
            if (!exists)
            {
                errors.Add(new PageValidationError(
                    "INVALID_RULE_TARGET",
                    $"{prefix}.target",
                    $"规则 '{rule.Id}' 的目标字段 '{rule.Target}' 在当前作用域中不存在"));
            }
        }

        if (rule.Logic.HasValue)
        {
            var varRefs = new List<string>();
            CollectVarReferences(rule.Logic.Value, varRefs);

            foreach (var varRef in varRefs)
            {
                if (!IsFieldRefValid(varRef, isHeaderScope, detailScopeCode, scopedDetailFields, headerFieldCodes, detailFieldsByCode))
                {
                    errors.Add(new PageValidationError(
                        "UNKNOWN_FIELD_REF",
                        $"{prefix}.logic",
                        $"规则 '{rule.Id}' 引用了不存在的字段 '{varRef}'"));
                }
            }
        }
    }

    private static void CollectVarReferences(JsonElement element, List<string> varRefs)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "var", StringComparison.Ordinal))
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            var name = prop.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                varRefs.Add(name);
                            }
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.Array)
                        {
                            var first = prop.Value.EnumerateArray().FirstOrDefault();
                            if (first.ValueKind == JsonValueKind.String)
                            {
                                var name = first.GetString();
                                if (!string.IsNullOrWhiteSpace(name))
                                {
                                    varRefs.Add(name);
                                }
                            }
                        }
                    }
                    else
                    {
                        CollectVarReferences(prop.Value, varRefs);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectVarReferences(item, varRefs);
                }
                break;
        }
    }

    private static bool IsFieldRefValid(
        string varRef,
        bool isHeaderScope,
        string? detailScopeCode,
        HashSet<string>? scopedDetailFields,
        HashSet<string> headerFieldCodes,
        Dictionary<string, HashSet<string>> detailFieldsByCode)
    {
        var parts = varRef.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return true;

        if (parts[0] == "header")
        {
            return parts.Length == 2
                && (headerFieldCodes.Contains(parts[1]) || SystemRuleAccessibleFields.Contains(parts[1]));
        }

        if (parts[0] == "details")
        {
            if (parts.Length == 2)
                return detailFieldsByCode.ContainsKey(parts[1]);

            if (parts.Length == 3)
                return detailFieldsByCode.TryGetValue(parts[1], out var cols) && cols.Contains(parts[2]);

            return false;
        }

        if (parts.Length == 2 && detailFieldsByCode.TryGetValue(parts[0], out var targetDetailCols))
        {
            return targetDetailCols.Contains(parts[1]);
        }

        if (parts.Length == 1)
        {
            if (SystemRuleAccessibleFields.Contains(parts[0]))
                return true;

            if (isHeaderScope)
            {
                return headerFieldCodes.Contains(parts[0]) || detailFieldsByCode.ContainsKey(parts[0]);
            }

            if (detailScopeCode is not null)
            {
                return scopedDetailFields is not null && scopedDetailFields.Contains(parts[0]);
            }
        }

        return false;
    }

    private static IReadOnlyList<CompiledColumnMeta> CompileColumns(IReadOnlyList<FieldConfig> fields)
    {
        var result = new List<CompiledColumnMeta>(fields.Count);
        for (var i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            int? length = f.DataType == "string" ? (f.Length ?? 200) : null;
            int? precision = f.DataType == "decimal" ? (f.Precision ?? 18) : null;
            int? scale = f.DataType == "decimal" ? (f.Scale ?? (f.Precision.HasValue ? 0 : 2)) : null;

            var dictCode = string.Equals(f.Source?.Type, "dict", StringComparison.Ordinal)
                ? f.Source?.DictCode?.Trim()
                : null;

            result.Add(new CompiledColumnMeta(
                Code: f.Code.Trim(),
                Name: f.Label.Trim(),
                DataType: f.DataType,
                Length: length,
                Precision: precision,
                Scale: scale,
                Required: f.Required,
                Unique: f.Unique,
                DefaultValue: SerializeConstDefaultValue(f.Default),
                DictCode: dictCode,
                Sort: i + 1));
        }

        return result;
    }

    private static string? SerializeConstDefaultValue(FieldDefaultConfig? defaultConfig)
    {
        if (defaultConfig is null || !string.Equals(defaultConfig.Type, "const", StringComparison.Ordinal))
            return null;

        if (!defaultConfig.Value.HasValue)
            return null;

        var element = defaultConfig.Value.Value;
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
