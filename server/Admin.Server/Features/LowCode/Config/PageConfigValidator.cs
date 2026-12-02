using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.SystemBinding;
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
    public const string SlotPattern = "^[a-zA-Z0-9_]{1,30}$";
    public const string CustomHandlerPattern = "^[a-zA-Z][a-zA-Z0-9_.-]{0,63}$";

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
        "version",
        "row_version",
        "doc_status",
        "confirmed_by",
        "confirmed_at",
        "audited_by",
        "audited_at",
        "closed_by",
        "closed_at",
        "progress",
        "no_source",
        "header_id",
        "sort"
    };

    private static readonly HashSet<string> ValidCategories = new(StringComparer.Ordinal)
    {
        "master", "source", "business", "quality"
    };

    private static readonly HashSet<string> ValidStorageModes = new(StringComparer.Ordinal)
    {
        "auto", "system"
    };

    private static readonly HashSet<string> ValidDetailKinds = new(StringComparer.Ordinal)
    {
        "edit", "record"
    };

    private static readonly HashSet<string> ValidActionScopes = new(StringComparer.Ordinal)
    {
        "toolbar", "row", "batch", "detailToolbar"
    };

    private static readonly HashSet<string> KnownBuiltinHandlers = new(StringComparer.Ordinal)
    {
        "builtin.new",
        "builtin.edit",
        "builtin.view",
        "builtin.delete",
        "builtin.export",
        "builtin.import",
        "builtin.print",
        "builtin.trace",
        "builtin.flow.confirm",
        "builtin.flow.unconfirm",
        "builtin.flow.audit",
        "builtin.flow.unaudit",
        "builtin.flow.reject",
        "builtin.flow.close",
        "builtin.flow.reopen",
        "builtin.revokeLine",
        "builtin.hold",
        "builtin.release"
    };

    private static readonly HashSet<string> SystemSourceGenericViewHandlers = new(StringComparer.Ordinal)
    {
        "builtin.view",
        "builtin.export",
        "builtin.print",
        "builtin.trace"
    };

    private static readonly HashSet<string> ValidRuleTypes = new(StringComparer.Ordinal)
    {
        "compute", "validate", "requireLinked"
    };

    private static readonly HashSet<string> ValidRuleLevels = new(StringComparer.Ordinal)
    {
        "error", "warn"
    };

    private static readonly HashSet<string> ValidRuleStages = new(StringComparer.Ordinal)
    {
        "save", "confirm", "audit", "unaudit", "delete", "action"
    };

    private static readonly HashSet<string> ValidLinkedStatuses = new(StringComparer.Ordinal)
    {
        "confirmed", "audited"
    };

    private static readonly HashSet<string> ValidLinkedDirections = new(StringComparer.Ordinal)
    {
        "up", "down"
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedControlsByDataType =
        new(StringComparer.Ordinal)
        {
            ["string"] = new(StringComparer.Ordinal)
            {
                "input", "textarea", "select", "multiSelect", "radio", "lookup", "serial", "currentUser", "currentOrg", "attachment"
            },
            ["text"] = new(StringComparer.Ordinal)
            {
                "input", "textarea", "multiSelect", "attachment"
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
        "id",
        "tenant_id",
        "org_id",
        "created_by",
        "created_at",
        "updated_by",
        "updated_at",
        "is_deleted",
        "version",
        "row_version",
        "doc_status",
        "confirmed_by",
        "confirmed_at",
        "audited_by",
        "audited_at",
        "closed_by",
        "closed_at",
        "progress",
        "no_source"
    };

    private static readonly HashSet<string> DetailSystemRuleAccessibleFields = new(StringComparer.Ordinal)
    {
        "id",
        "tenant_id",
        "org_id",
        "created_by",
        "created_at",
        "updated_by",
        "updated_at",
        "is_deleted",
        "version",
        "row_version",
        "progress",
        "header_id",
        "sort"
    };

    [GeneratedRegex(CodePattern, RegexOptions.Compiled)]
    private static partial Regex CodeRegex();

    [GeneratedRegex(SlotPattern, RegexOptions.Compiled)]
    private static partial Regex SlotRegex();

    [GeneratedRegex(CustomHandlerPattern, RegexOptions.Compiled)]
    private static partial Regex CustomHandlerRegex();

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

        var category = string.IsNullOrWhiteSpace(basic.Category) ? "business" : basic.Category;
        if (!ValidCategories.Contains(category))
        {
            errors.Add(new PageValidationError(
                "INVALID_ENUM",
                "basic.category",
                "单据身份 category 必须为 master、source、business 或 quality"));
        }

        var storage = string.IsNullOrWhiteSpace(basic.Storage) ? "auto" : basic.Storage;
        if (!ValidStorageModes.Contains(storage))
        {
            errors.Add(new PageValidationError(
                "INVALID_ENUM",
                "basic.storage",
                "存储方式 storage 必须为 auto 或 system"));
        }

        if (string.Equals(storage, "system", StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(basic.SystemSource))
        {
            errors.Add(new PageValidationError(
                "MISSING_SYSTEM_SOURCE",
                "basic.systemSource",
                "存储方式为 system 时必须指定 systemSource"));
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

        var headerFields = header.Fields ?? [];
        var headerFieldMap = ValidateFields("header.fields", headerFields, errors);
        var headerFieldCodes = headerFieldMap.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 3. 单身明细表校验
        var details = config.Details ?? [];
        if (string.Equals(basic.Layout, "masterDetail", StringComparison.Ordinal) && details.Count == 0)
        {
            errors.Add(new PageValidationError("MISSING_DETAIL_TABLE", "details", "主从布局页面至少需要配置一张明细表"));
        }

        var detailCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var detailFieldsByCode = new Dictionary<string, Dictionary<string, FieldConfig>>(StringComparer.OrdinalIgnoreCase);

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

            var detailKind = string.IsNullOrWhiteSpace(detail.Kind) ? "edit" : detail.Kind;
            if (!ValidDetailKinds.Contains(detailKind))
            {
                errors.Add(new PageValidationError(
                    "INVALID_ENUM",
                    $"{prefix}.kind",
                    $"明细表类型 '{detail.Kind}' 必须为 edit 或 record"));
            }

            var detailFieldMap = ValidateFields($"{prefix}.fields", detail.Fields ?? [], errors);
            if (!string.IsNullOrWhiteSpace(detail.Code) && !detailFieldsByCode.ContainsKey(detail.Code))
            {
                detailFieldsByCode[detail.Code] = detailFieldMap;
            }

            if (detail.UniqueBy is { Count: > 0 })
            {
                for (var uIdx = 0; uIdx < detail.UniqueBy.Count; uIdx++)
                {
                    var uniqueCol = detail.UniqueBy[uIdx];
                    if (string.IsNullOrWhiteSpace(uniqueCol) || !detailFieldMap.ContainsKey(uniqueCol))
                    {
                        errors.Add(new PageValidationError(
                            "INVALID_UNIQUE_BY",
                            $"{prefix}.uniqueBy[{uIdx}]",
                            $"明细表 '{detail.Code}' 的行唯一键字段 '{uniqueCol}' 不存在"));
                    }
                }
            }
        }

        // 4. 自定义业务状态字段校验（Spec §7.16）
        var statusFieldCodes = ValidateStatusFields(config.StatusFields, headerFieldCodes, errors);

        // 5. 统一操作列表校验（Spec §7.7）
        ValidateActions(config.Actions, errors);

        // 6. 规则目标字段、关联约束及表达式变量引用校验（Spec §7.5）
        var rules = config.Rules ?? [];
        for (var i = 0; i < rules.Count; i++)
        {
            ValidateRule($"rules[{i}]", rules[i], headerFieldMap, statusFieldCodes, detailFieldsByCode, errors);
        }

        // 7. 计算规则循环依赖检测
        var ruleCycles = LowCodeRuleEngine.DetectComputeCycles(rules);
        if (ruleCycles.Count > 0)
        {
            errors.Add(new PageValidationError(
                "CIRCULAR_RULE_DEPENDENCY",
                "rules",
                $"计算规则存在循环依赖: {string.Join(" -> ", ruleCycles)}"));
        }

        return errors;
    }

    /// <summary>
    /// 校验绑定系统表页面配置（<c>storage == "system"</c>）是否符合数据源 <see cref="ISystemPageSource"/> 约束（Spec §7.1）。
    /// </summary>
    public static IReadOnlyList<PageValidationError> ValidateAgainstSystemSource(
        PageConfig config,
        ISystemPageSource source)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(source);

        var errors = new List<PageValidationError>();

        var sysHeaderFields = source.HeaderFields.ToDictionary(f => f.Code, StringComparer.OrdinalIgnoreCase);
        var headerPhysicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var headerFields = config.Header?.Fields ?? [];

        var configuredHeaderCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < headerFields.Count; i++)
        {
            var field = headerFields[i];
            var path = $"header.fields[{i}]";

            if (!string.IsNullOrWhiteSpace(field.Code))
            {
                configuredHeaderCodes.Add(field.Code.Trim());
            }

            if (sysHeaderFields.TryGetValue(field.Code, out var sysField))
            {
                ValidateSystemFieldConstraint(path, field, sysField, errors);
                headerPhysicalNames.Add(sysField.Code);
            }
            else if (!string.IsNullOrWhiteSpace(field.Code))
            {
                var physicalName = DynamicTypeBuilderHelper.ToPhysicalColumnName(field.Code, isExtension: true);
                if (!headerPhysicalNames.Add(physicalName))
                {
                    errors.Add(new PageValidationError(
                        "DUPLICATE_CODE",
                        $"{path}.code",
                        $"扩展字段 '{field.Code}' 对应的物理列名 '{physicalName}' 与其他字段重复"));
                }
            }
        }

        foreach (var sysField in source.HeaderFields)
        {
            if (sysField.Required && !configuredHeaderCodes.Contains(sysField.Code))
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_REQUIRED_FIELD_MISSING",
                    "header.fields",
                    $"系统内置页面缺少必填单头字段 '{sysField.Label}' ({sysField.Code})"));
            }
        }

        var sysDetailsByCode = source.DetailTables.ToDictionary(d => d.Code, StringComparer.OrdinalIgnoreCase);
        var detailSysFieldsByCode = new Dictionary<string, Dictionary<string, SystemFieldDescriptor>>(StringComparer.OrdinalIgnoreCase);
        var details = config.Details ?? [];
        var configuredDetailTableCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var dIdx = 0; dIdx < details.Count; dIdx++)
        {
            var detail = details[dIdx];
            var detailPath = $"details[{dIdx}]";

            if (!sysDetailsByCode.ContainsKey(detail.Code))
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_DETAIL_NOT_FOUND",
                    $"{detailPath}.code",
                    $"绑定系统数据源 '{source.Code}' 中不存在明细表 '{detail.Code}'"));
                continue;
            }

            configuredDetailTableCodes.Add(detail.Code.Trim());

            var sysDetailFields = source.DetailFieldsByTable.TryGetValue(detail.Code, out var list)
                ? list.ToDictionary(f => f.Code, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, SystemFieldDescriptor>(StringComparer.OrdinalIgnoreCase);
            detailSysFieldsByCode[detail.Code] = sysDetailFields;

            var detailPhysicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var configuredDetailFieldCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var detailFields = detail.Fields ?? [];
            for (var fIdx = 0; fIdx < detailFields.Count; fIdx++)
            {
                var field = detailFields[fIdx];
                var fieldPath = $"{detailPath}.fields[{fIdx}]";

                if (!string.IsNullOrWhiteSpace(field.Code))
                {
                    configuredDetailFieldCodes.Add(field.Code.Trim());
                }

                if (sysDetailFields.TryGetValue(field.Code, out var sysField))
                {
                    ValidateSystemFieldConstraint(fieldPath, field, sysField, errors);
                    detailPhysicalNames.Add(sysField.Code);
                }
                else if (!string.IsNullOrWhiteSpace(field.Code))
                {
                    var physicalName = DynamicTypeBuilderHelper.ToPhysicalColumnName(field.Code, isExtension: true);
                    if (!detailPhysicalNames.Add(physicalName))
                    {
                        errors.Add(new PageValidationError(
                            "DUPLICATE_CODE",
                            $"{fieldPath}.code",
                            $"明细扩展字段 '{field.Code}' 对应的物理列名 '{physicalName}' 与其他字段重复"));
                    }
                }
            }

            foreach (var sysField in sysDetailFields.Values)
            {
                if (sysField.Required && !configuredDetailFieldCodes.Contains(sysField.Code))
                {
                    errors.Add(new PageValidationError(
                        "SYSTEM_REQUIRED_FIELD_MISSING",
                        $"{detailPath}.fields",
                        $"系统明细表 '{detail.Title}' ({detail.Code}) 缺少必填字段 '{sysField.Label}' ({sysField.Code})"));
                }
            }
        }

        foreach (var sysDetail in source.DetailTables)
        {
            if (!configuredDetailTableCodes.Contains(sysDetail.Code))
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_DETAIL_MISSING",
                    "details",
                    $"系统内置页面缺少系统明细表 '{sysDetail.Title}' ({sysDetail.Code})"));
            }
        }

        // 计算规则只能写到扩展字段，禁止指向系统字段
        var rules = config.Rules ?? [];
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (!string.Equals(rule.Type, "compute", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(rule.Target))
                continue;

            var isSystemTarget = false;
            if (rule.Scope is null || rule.Scope.IsHeader)
            {
                isSystemTarget = sysHeaderFields.ContainsKey(rule.Target) || IsReservedColumnName(rule.Target);
            }
            else if (rule.Scope is { IsDetail: true } detailScope && !string.IsNullOrWhiteSpace(detailScope.Detail))
            {
                isSystemTarget = (detailSysFieldsByCode.TryGetValue(detailScope.Detail, out var dSys)
                    && dSys.ContainsKey(rule.Target))
                    || IsReservedColumnName(rule.Target);
            }

            if (isSystemTarget)
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_FIELD_COMPUTE_FORBIDDEN",
                    $"rules[{i}].target",
                    $"绑定系统表时计算规则 '{rule.Id}' 只能写入扩展字段，不允许指向系统字段 '{rule.Target}'"));
            }
        }

        // 操作必须在 source.AllowedActions 或常规视图通用动作范围内
        var allowedActions = new HashSet<string>(source.AllowedActions, StringComparer.OrdinalIgnoreCase);
        var actions = config.Actions ?? [];
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            if (!action.Enabled || string.IsNullOrWhiteSpace(action.Handler))
                continue;

            var handler = action.Handler.Trim();
            if (!allowedActions.Contains(handler) && !SystemSourceGenericViewHandlers.Contains(handler))
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_ACTION_NOT_ALLOWED",
                    $"actions[{i}].handler",
                    $"绑定系统数据源 '{source.Code}' 不允许启用操作处理器 '{handler}'"));
            }
        }

        // 自定义业务状态引用必须在 source.StatusFields 范围内
        var allowedStatusFields = new HashSet<string>(source.StatusFields, StringComparer.OrdinalIgnoreCase);
        var statusFields = config.StatusFields ?? [];
        for (var i = 0; i < statusFields.Count; i++)
        {
            var sf = statusFields[i];
            if (!string.IsNullOrWhiteSpace(sf.Code) && !allowedStatusFields.Contains(sf.Code))
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_STATUS_FIELD_NOT_ALLOWED",
                    $"statusFields[{i}].code",
                    $"绑定系统数据源 '{source.Code}' 未声明业务状态字段 '{sf.Code}'"));
            }
        }

        return errors;
    }

    /// <summary>将通过校验的 <see cref="PageConfig"/> 编译为物理表结构元数据。</summary>
    public static CompiledPageMeta CompileMeta(PageConfig config)
    {
        var pageCode = config.Basic.Code.Trim();
        var hasAuditColumns = string.Equals(config.Basic.Audit, "confirmAudit", StringComparison.Ordinal);

        var headerColumns = CompileColumns(config.Header.Fields ?? []);
        if (config.StatusFields is { Count: > 0 }
            && !string.Equals(config.Basic.Storage, "system", StringComparison.Ordinal))
        {
            var existingCodes = headerColumns.Select(c => c.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var combined = new List<CompiledColumnMeta>(headerColumns);
            var nextSort = combined.Count + 1;
            foreach (var sf in config.StatusFields)
            {
                if (string.IsNullOrWhiteSpace(sf.Code))
                    continue;

                var trimmedCode = sf.Code.Trim();
                if (!existingCodes.Add(trimmedCode))
                    continue;

                combined.Add(new CompiledColumnMeta(
                    Code: trimmedCode,
                    Name: string.IsNullOrWhiteSpace(sf.Label) ? trimmedCode : sf.Label.Trim(),
                    DataType: "string",
                    Length: 64,
                    Precision: null,
                    Scale: null,
                    Required: false,
                    Unique: false,
                    DefaultValue: string.IsNullOrWhiteSpace(sf.Initial) ? null : sf.Initial.Trim(),
                    DictCode: null,
                    Sort: nextSort++));
            }

            headerColumns = combined;
        }

        var headerTable = new CompiledTableMeta(
            Role: LcTableRole.Header,
            Code: "header",
            PhysicalName: $"lc_{pageCode}",
            Name: string.IsNullOrWhiteSpace(config.Basic.Name) ? pageCode : config.Basic.Name.Trim(),
            Sort: 0,
            HasAuditColumns: hasAuditColumns,
            Columns: headerColumns);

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

    private static void ValidateSystemFieldConstraint(
        string path,
        FieldConfig field,
        SystemFieldDescriptor sysField,
        List<PageValidationError> errors)
    {
        if (!string.Equals(field.DataType, sysField.DataType, StringComparison.Ordinal))
        {
            errors.Add(new PageValidationError(
                "SYSTEM_FIELD_IMMUTABLE",
                $"{path}.dataType",
                $"系统字段 '{field.Code}' 的数据类型必须保持为 '{sysField.DataType}'"));
        }

        if (string.Equals(sysField.DataType, "string", StringComparison.Ordinal))
        {
            var expectedLen = sysField.Length ?? 200;
            if (field.Length.HasValue && field.Length.Value != expectedLen)
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_FIELD_IMMUTABLE",
                    $"{path}.length",
                    $"系统字段 '{field.Code}' 的长度必须保持为 {expectedLen}"));
            }
        }
        else if (field.Length.HasValue && sysField.Length.HasValue && field.Length.Value != sysField.Length.Value)
        {
            errors.Add(new PageValidationError(
                "SYSTEM_FIELD_IMMUTABLE",
                $"{path}.length",
                $"系统字段 '{field.Code}' 的长度必须保持为 {sysField.Length.Value}"));
        }

        if (string.Equals(sysField.DataType, "decimal", StringComparison.Ordinal))
        {
            var expectedPrecision = sysField.Precision ?? 18;
            var expectedScale = sysField.Scale ?? 2;
            if (field.Precision.HasValue && field.Precision.Value != expectedPrecision)
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_FIELD_IMMUTABLE",
                    $"{path}.precision",
                    $"系统字段 '{field.Code}' 的精度 precision 必须保持为 {expectedPrecision}"));
            }

            if (field.Scale.HasValue && field.Scale.Value != expectedScale)
            {
                errors.Add(new PageValidationError(
                    "SYSTEM_FIELD_IMMUTABLE",
                    $"{path}.scale",
                    $"系统字段 '{field.Code}' 的小数位 scale 必须保持为 {expectedScale}"));
            }
        }

        if (sysField.Required && !field.Required)
        {
            errors.Add(new PageValidationError(
                "SYSTEM_FIELD_IMMUTABLE",
                $"{path}.required",
                $"系统必填字段 '{field.Code}' 不允许修改为非必填"));
        }
    }

    private static Dictionary<string, FieldConfig> ValidateFields(
        string basePath,
        IReadOnlyList<FieldConfig> fields,
        List<PageValidationError> errors)
    {
        var seenFields = new Dictionary<string, FieldConfig>(StringComparer.OrdinalIgnoreCase);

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

                if (!seenFields.TryAdd(field.Code, field))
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

            if (!string.IsNullOrWhiteSpace(field.Slot) && !SlotRegex().IsMatch(field.Slot.Trim()))
            {
                errors.Add(new PageValidationError(
                    "INVALID_SLOT",
                    $"{prefix}.slot",
                    $"字段数量槽 '{field.Slot}' 格式无效，仅允许字母、数字或下划线（1-30位）"));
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

        return seenFields;
    }

    private static HashSet<string> ValidateStatusFields(
        IReadOnlyList<StatusFieldConfig>? statusFields,
        HashSet<string> headerFieldCodes,
        List<PageValidationError> errors)
    {
        var seenStatusCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (statusFields is null || statusFields.Count == 0)
        {
            return seenStatusCodes;
        }

        for (var i = 0; i < statusFields.Count; i++)
        {
            var sf = statusFields[i];
            var prefix = $"statusFields[{i}]";

            if (!IsValidCode(sf.Code))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{prefix}.code",
                    $"业务状态编码 '{sf.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else
            {
                if (IsReservedColumnName(sf.Code))
                {
                    errors.Add(new PageValidationError(
                        "RESERVED_COLUMN",
                        $"{prefix}.code",
                        $"业务状态编码 '{sf.Code}' 为系统保留字段名，不允许使用"));
                }

                if (headerFieldCodes.Contains(sf.Code) || !seenStatusCodes.Add(sf.Code))
                {
                    errors.Add(new PageValidationError(
                        "DUPLICATE_CODE",
                        $"{prefix}.code",
                        $"业务状态编码 '{sf.Code}' 与单头字段或已有状态重复"));
                }
            }

            if (string.IsNullOrWhiteSpace(sf.Label))
            {
                errors.Add(new PageValidationError("REQUIRED_VALUE", $"{prefix}.label", "业务状态名称不能为空"));
            }

            var valueCodes = new HashSet<string>(StringComparer.Ordinal);
            var values = sf.Values ?? [];
            if (values.Count == 0)
            {
                errors.Add(new PageValidationError("REQUIRED_VALUE", $"{prefix}.values", "业务状态至少需要配置一个枚举值"));
            }
            else
            {
                for (var vIdx = 0; vIdx < values.Count; vIdx++)
                {
                    var val = values[vIdx];
                    var valPath = $"{prefix}.values[{vIdx}]";
                    if (string.IsNullOrWhiteSpace(val.Code))
                    {
                        errors.Add(new PageValidationError("REQUIRED_VALUE", $"{valPath}.code", "状态值编码不能为空"));
                    }
                    else if (!valueCodes.Add(val.Code))
                    {
                        errors.Add(new PageValidationError(
                            "DUPLICATE_CODE",
                            $"{valPath}.code",
                            $"业务状态 '{sf.Code}' 的状态值 '{val.Code}' 重复"));
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(sf.Initial) || !valueCodes.Contains(sf.Initial))
            {
                errors.Add(new PageValidationError(
                    "INVALID_STATUS_INITIAL",
                    $"{prefix}.initial",
                    $"业务状态 '{sf.Code}' 的初始值 '{sf.Initial}' 必须存在于 values 中"));
            }

            var transitions = sf.Transitions ?? [];
            for (var tIdx = 0; tIdx < transitions.Count; tIdx++)
            {
                var tr = transitions[tIdx];
                var trPath = $"{prefix}.transitions[{tIdx}]";

                if (tr.From is null || tr.From.Count == 0 || tr.From.Any(f => string.IsNullOrWhiteSpace(f) || !valueCodes.Contains(f)))
                {
                    errors.Add(new PageValidationError(
                        "INVALID_STATUS_TRANSITION",
                        $"{trPath}.from",
                        $"业务状态 '{sf.Code}' 的流转源状态必须存在于 values 中"));
                }

                if (string.IsNullOrWhiteSpace(tr.To) || !valueCodes.Contains(tr.To))
                {
                    errors.Add(new PageValidationError(
                        "INVALID_STATUS_TRANSITION",
                        $"{trPath}.to",
                        $"业务状态 '{sf.Code}' 的流转目标状态 '{tr.To}' 必须存在于 values 中"));
                }

                var hasAction = !string.IsNullOrWhiteSpace(tr.By?.Action);
                var hasWhen = tr.By?.When is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined };
                if (!hasAction && !hasWhen)
                {
                    errors.Add(new PageValidationError(
                        "INVALID_STATUS_TRANSITION",
                        $"{trPath}.by",
                        $"业务状态 '{sf.Code}' 的流转触发条件必须包含 action 或 when"));
                }
            }
        }

        return seenStatusCodes;
    }

    private static void ValidateActions(
        IReadOnlyList<PageActionConfig>? actions,
        List<PageValidationError> errors)
    {
        if (actions is null || actions.Count == 0)
            return;

        var actionCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            var path = $"actions[{i}]";

            if (!IsValidCode(action.Code))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{path}.code",
                    $"操作编码 '{action.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
            }
            else if (!actionCodes.Add(action.Code))
            {
                errors.Add(new PageValidationError(
                    "DUPLICATE_CODE",
                    $"{path}.code",
                    $"操作编码 '{action.Code}' 重复"));
            }

            if (string.IsNullOrWhiteSpace(action.Scope) || !ValidActionScopes.Contains(action.Scope))
            {
                errors.Add(new PageValidationError(
                    "INVALID_ENUM",
                    $"{path}.scope",
                    $"操作作用范围 '{action.Scope}' 必须为 toolbar、row、batch 或 detailToolbar"));
            }

            if (!string.IsNullOrWhiteSpace(action.Permission) && !PermissionActions.IsStandardAction(action.Permission))
            {
                errors.Add(new PageValidationError(
                    "INVALID_ENUM",
                    $"{path}.permission",
                    $"操作权限动作 '{action.Permission}' 必须是标准 9 权限动作之一"));
            }

            if (!IsValidActionHandler(action.Handler))
            {
                errors.Add(new PageValidationError(
                    "INVALID_ACTION_HANDLER",
                    $"{path}.handler",
                    $"操作处理器 '{action.Handler}' 不合法"));
            }
        }
    }

    private static bool IsValidActionHandler(string? handler)
    {
        if (string.IsNullOrWhiteSpace(handler))
            return false;

        var trimmed = handler.Trim();
        if (KnownBuiltinHandlers.Contains(trimmed))
            return true;

        if (trimmed is "openPage" or "convert")
            return true;

        if (trimmed.StartsWith("builtin.", StringComparison.Ordinal))
            return false;

        if (trimmed.StartsWith("plugin.", StringComparison.Ordinal))
        {
            var suffix = trimmed["plugin.".Length..];
            return !string.IsNullOrWhiteSpace(suffix) && CustomHandlerRegex().IsMatch(suffix);
        }

        return CustomHandlerRegex().IsMatch(trimmed);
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
        Dictionary<string, FieldConfig> headerFieldMap,
        HashSet<string> statusFieldCodes,
        Dictionary<string, Dictionary<string, FieldConfig>> detailFieldsByCode,
        List<PageValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(rule.Type) || !ValidRuleTypes.Contains(rule.Type))
        {
            errors.Add(new PageValidationError(
                "INVALID_ENUM",
                $"{prefix}.type",
                $"规则 '{rule.Id}' 的类型 '{rule.Type}' 必须为 compute、validate 或 requireLinked"));
        }

        if (!string.IsNullOrWhiteSpace(rule.Level) && !ValidRuleLevels.Contains(rule.Level))
        {
            errors.Add(new PageValidationError(
                "INVALID_ENUM",
                $"{prefix}.level",
                $"规则 '{rule.Id}' 的校验级别 '{rule.Level}' 必须为 error 或 warn"));
        }

        if (rule.Stages is not null)
        {
            for (var sIdx = 0; sIdx < rule.Stages.Count; sIdx++)
            {
                var stage = rule.Stages[sIdx];
                if (string.IsNullOrWhiteSpace(stage) || !ValidRuleStages.Contains(stage))
                {
                    errors.Add(new PageValidationError(
                        "INVALID_ENUM",
                        $"{prefix}.stages[{sIdx}]",
                        $"规则 '{rule.Id}' 的生效阶段 '{stage}' 无效"));
                }
            }
        }

        var isHeaderScope = rule.Scope is null || rule.Scope.IsHeader;
        var detailScopeCode = rule.Scope is { IsDetail: true } ? rule.Scope.Detail : null;
        var invalidScope = rule.Scope is not null && !rule.Scope.IsHeader && !rule.Scope.IsDetail;

        Dictionary<string, FieldConfig>? scopedDetailFields = null;
        if (detailScopeCode is not null)
        {
            detailFieldsByCode.TryGetValue(detailScopeCode, out scopedDetailFields);
            if (scopedDetailFields is null)
            {
                invalidScope = true;
            }
        }

        bool ExistsInCurrentScope(string fieldCode)
            => !invalidScope && (isHeaderScope
                ? headerFieldMap.ContainsKey(fieldCode) || statusFieldCodes.Contains(fieldCode)
                : scopedDetailFields is not null && scopedDetailFields.ContainsKey(fieldCode));

        // Compute 规则必须有有效 target；validate / requireLinked 若填写 target 或 field 也必须存在
        if (string.Equals(rule.Type, "compute", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(rule.Target) || !ExistsInCurrentScope(rule.Target))
            {
                errors.Add(new PageValidationError(
                    "INVALID_RULE_TARGET",
                    $"{prefix}.target",
                    $"计算规则 '{rule.Id}' 的目标字段 '{rule.Target}' 在当前作用域中不存在"));
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(rule.Target) && !ExistsInCurrentScope(rule.Target))
            {
                errors.Add(new PageValidationError(
                    "INVALID_RULE_TARGET",
                    $"{prefix}.target",
                    $"规则 '{rule.Id}' 的目标字段 '{rule.Target}' 在当前作用域中不存在"));
            }

            if (!string.IsNullOrWhiteSpace(rule.Field) && !ExistsInCurrentScope(rule.Field))
            {
                errors.Add(new PageValidationError(
                    "INVALID_RULE_TARGET",
                    $"{prefix}.field",
                    $"规则 '{rule.Id}' 指定的字段 '{rule.Field}' 在当前作用域中不存在"));
            }
        }

        if (string.Equals(rule.Type, "requireLinked", StringComparison.Ordinal))
        {
            if (rule.Linked is null || string.IsNullOrWhiteSpace(rule.Linked.Page))
            {
                errors.Add(new PageValidationError(
                    "INVALID_REQUIRE_LINKED",
                    $"{prefix}.linked.page",
                    $"关联单据规则 '{rule.Id}' 必须配置有效的 linked.page"));
            }
            else if (!IsValidCode(rule.Linked.Page))
            {
                errors.Add(new PageValidationError(
                    "INVALID_CODE",
                    $"{prefix}.linked.page",
                    $"关联单据规则 '{rule.Id}' 的 linked.page '{rule.Linked.Page}' 格式无效"));
            }

            if (rule.Linked is not null)
            {
                if (string.IsNullOrWhiteSpace(rule.Linked.Status) || !ValidLinkedStatuses.Contains(rule.Linked.Status))
                {
                    errors.Add(new PageValidationError(
                        "INVALID_ENUM",
                        $"{prefix}.linked.status",
                        $"关联单据规则 '{rule.Id}' 的 linked.status 必须为 confirmed 或 audited"));
                }

                if (string.IsNullOrWhiteSpace(rule.Linked.Direction) || !ValidLinkedDirections.Contains(rule.Linked.Direction))
                {
                    errors.Add(new PageValidationError(
                        "INVALID_ENUM",
                        $"{prefix}.linked.direction",
                        $"关联单据规则 '{rule.Id}' 的 linked.direction 必须为 up 或 down"));
                }
            }
        }

        if (rule.Logic.HasValue)
        {
            var varRefs = new List<string>();
            CollectVarReferences(rule.Logic.Value, varRefs);

            foreach (var varRef in varRefs)
            {
                if (!IsFieldRefValid(
                    varRef,
                    isHeaderScope,
                    detailScopeCode,
                    scopedDetailFields,
                    headerFieldMap,
                    statusFieldCodes,
                    detailFieldsByCode))
                {
                    errors.Add(new PageValidationError(
                        "UNKNOWN_FIELD_REF",
                        $"{prefix}.logic",
                        $"规则 '{rule.Id}' 引用了不存在或未配置数据源的字段 '{varRef}'"));
                }
            }
        }
    }

    private static void CollectVarReferences(JsonElement element, List<string> varRefs)
        => LowCodeRuleEngine.CollectLogicReferences(element, varRefs);

    private static bool IsFieldRefValid(
        string varRef,
        bool isHeaderScope,
        string? detailScopeCode,
        Dictionary<string, FieldConfig>? scopedDetailFields,
        Dictionary<string, FieldConfig> headerFieldMap,
        HashSet<string> statusFieldCodes,
        Dictionary<string, Dictionary<string, FieldConfig>> detailFieldsByCode)
    {
        var parts = varRef.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return true;

        var prefix = parts[0];

        if (prefix is "header" or "head")
        {
            return parts.Length == 2
                && (headerFieldMap.ContainsKey(parts[1])
                    || statusFieldCodes.Contains(parts[1])
                    || SystemRuleAccessibleFields.Contains(parts[1]));
        }

        if (prefix == "line")
        {
            return detailScopeCode is not null
                && parts.Length == 2
                && ((scopedDetailFields is not null && scopedDetailFields.ContainsKey(parts[1]))
                    || DetailSystemRuleAccessibleFields.Contains(parts[1]));
        }

        if (prefix == "details")
        {
            if (parts.Length == 2)
                return detailFieldsByCode.ContainsKey(parts[1]);

            if (parts.Length == 3)
            {
                return detailFieldsByCode.TryGetValue(parts[1], out var cols)
                    && (cols.ContainsKey(parts[2]) || DetailSystemRuleAccessibleFields.Contains(parts[2]));
            }

            return false;
        }

        if (prefix == "ref")
        {
            if (parts.Length < 3)
                return false;

            var refFieldCode = parts[1];
            FieldConfig? refField = null;
            if (isHeaderScope)
            {
                headerFieldMap.TryGetValue(refFieldCode, out refField);
            }
            else if (detailScopeCode is not null)
            {
                if (scopedDetailFields is null || !scopedDetailFields.TryGetValue(refFieldCode, out refField))
                {
                    headerFieldMap.TryGetValue(refFieldCode, out refField);
                }
            }

            return refField is not null && IsValidDataSource(refField.Source);
        }

        if (prefix == "param")
        {
            return parts.Length >= 2;
        }

        if (prefix == "user")
        {
            return parts.Length >= 2;
        }

        if (prefix == "today")
        {
            return parts.Length == 1;
        }

        if (parts.Length == 2 && detailFieldsByCode.TryGetValue(prefix, out var targetDetailCols))
        {
            return targetDetailCols.ContainsKey(parts[1]) || DetailSystemRuleAccessibleFields.Contains(parts[1]);
        }

        if (parts.Length == 1)
        {
            if (isHeaderScope)
            {
                return SystemRuleAccessibleFields.Contains(prefix)
                    || headerFieldMap.ContainsKey(prefix)
                    || statusFieldCodes.Contains(prefix)
                    || detailFieldsByCode.ContainsKey(prefix);
            }

            if (detailScopeCode is not null)
            {
                return DetailSystemRuleAccessibleFields.Contains(prefix)
                    || (scopedDetailFields is not null && scopedDetailFields.ContainsKey(prefix));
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
