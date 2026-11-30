using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Datasources;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Rules;

/// <summary>
/// 规则引擎按需引用加载器接口：
/// 解析页面配置中的 <c>ref.{fieldCode}.*</c> 与 <c>param.{key}</c> 引用，
/// 并按数据源声明白名单与租户隔离约束加载外部记录与参数快照值。
/// </summary>
public interface IRuleReferenceLoader
{
    /// <summary>提取页面配置中所有规则与条件表达式引用的 <c>ref.{fieldCode}.*</c> 字段编码。</summary>
    IReadOnlySet<string> ExtractReferencedFields(PageConfig config);

    /// <summary>提取页面配置中所有规则与条件表达式引用的 <c>param.{key}</c> 参数编码。</summary>
    IReadOnlySet<string> ExtractReferencedParamKeys(PageConfig config);

    /// <summary>
    /// 按需加载当前单据或指定明细行所引用的 <c>ref.{fieldCode}.*</c> 记录字段（严格限定数据源声明字段与租户隔离）。
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>> LoadRefDataAsync(
        ISqlSugarClient db,
        PageConfig config,
        long tenantId,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>>? detailRowsByCode = null,
        int? rowIndex = null,
        string? detailCode = null,
        CancellationToken ct = default);

    /// <summary>
    /// 通过命令内冻结参数快照 <see cref="IParamSnapshot"/> 解析配置中引用的全部 <c>param.{key}</c> 参数值。
    /// </summary>
    Task<IReadOnlyDictionary<string, object?>> ResolveParamValuesAsync(
        IParamSnapshot paramSnapshot,
        PageConfig config,
        ParamResolveContext? scopeContext = null,
        CancellationToken ct = default);
}

/// <summary>
/// 默认规则引用加载器实现（Spec §7.5）：
/// 仅在表达式实际引用时查询数据库，并严禁泄露数据源未声明字段及跨租户数据。
/// </summary>
public sealed partial class RuleReferenceLoader(
    ISqlDatasourceExecutor? sqlExecutor = null,
    ISystemPageSourceRegistry? systemPageSources = null) : IRuleReferenceLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_]{0,63}$", RegexOptions.Compiled)]
    private static partial Regex SafeIdentifierRegex();

    public IReadOnlySet<string> ExtractReferencedFields(PageConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var varRef in CollectAllConfigVarReferences(config))
        {
            if (!varRef.StartsWith("ref.", StringComparison.Ordinal))
                continue;

            var rest = varRef["ref.".Length..];
            var dotIdx = rest.IndexOf('.', StringComparison.Ordinal);
            var fieldCode = dotIdx > 0 ? rest[..dotIdx] : rest;
            if (!string.IsNullOrWhiteSpace(fieldCode))
            {
                fields.Add(fieldCode.Trim());
            }
        }

        return fields;
    }

    public IReadOnlySet<string> ExtractReferencedParamKeys(PageConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var varRef in CollectAllConfigVarReferences(config))
        {
            if (!varRef.StartsWith("param.", StringComparison.Ordinal))
                continue;

            var paramKey = varRef["param.".Length..].Trim();
            if (!string.IsNullOrWhiteSpace(paramKey))
            {
                keys.Add(paramKey);
            }
        }

        return keys;
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>> LoadRefDataAsync(
        ISqlSugarClient db,
        PageConfig config,
        long tenantId,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>>? detailRowsByCode = null,
        int? rowIndex = null,
        string? detailCode = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(headerValues);

        var result = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);
        var referencedFields = ExtractReferencedFields(config);
        if (referencedFields.Count == 0)
            return result;

        var headerFieldMap = (config.Header?.Fields ?? [])
            .ToDictionary(f => f.Code, StringComparer.Ordinal);

        Dictionary<string, FieldConfig>? detailFieldMap = null;
        IReadOnlyDictionary<string, object?>? currentRow = null;
        if (!string.IsNullOrWhiteSpace(detailCode)
            && rowIndex is >= 0
            && detailRowsByCode is not null
            && detailRowsByCode.TryGetValue(detailCode, out var rows)
            && rowIndex.Value < rows.Count)
        {
            currentRow = rows[rowIndex.Value];
            var detailCfg = (config.Details ?? [])
                .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.Ordinal));
            if (detailCfg is not null)
            {
                detailFieldMap = (detailCfg.Fields ?? [])
                    .ToDictionary(f => f.Code, StringComparer.Ordinal);
            }
        }

        foreach (var fieldCode in referencedFields)
        {
            ct.ThrowIfCancellationRequested();

            FieldConfig? targetField = null;
            object? rawValue = null;

            if (detailFieldMap is not null
                && currentRow is not null
                && detailFieldMap.TryGetValue(fieldCode, out var detailField))
            {
                targetField = detailField;
                currentRow.TryGetValue(fieldCode, out rawValue);
            }
            else if (headerFieldMap.TryGetValue(fieldCode, out var headerField))
            {
                targetField = headerField;
                headerValues.TryGetValue(fieldCode, out rawValue);
            }

            if (targetField?.Source is null || IsNullOrEmptyValue(rawValue))
                continue;

            var loaded = await LoadSingleFieldRefAsync(db, tenantId, targetField.Source, rawValue!, ct);
            if (loaded is not null)
            {
                result[fieldCode] = loaded;
            }
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<string, object?>> ResolveParamValuesAsync(
        IParamSnapshot paramSnapshot,
        PageConfig config,
        ParamResolveContext? scopeContext = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paramSnapshot);
        ArgumentNullException.ThrowIfNull(config);

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var keys = ExtractReferencedParamKeys(config);
        if (keys.Count == 0)
            return result;

        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            var raw = await paramSnapshot.GetRawAsync(key, scopeContext, ct);
            result[key] = ConvertParamRawValue(raw);
        }

        return result;
    }

    private async Task<IReadOnlyDictionary<string, object?>?> LoadSingleFieldRefAsync(
        ISqlSugarClient db,
        long tenantId,
        DataSourceRef source,
        object rawValue,
        CancellationToken ct)
    {
        var sourceType = ResolveSourceType(source);
        return sourceType switch
        {
            "page" => await LoadPageRefAsync(db, tenantId, source, rawValue, ct),
            "entity" => await LoadEntityRefAsync(db, tenantId, source, rawValue, ct),
            "sql" => await LoadSqlRefAsync(db, source, rawValue, ct),
            "dict" => await LoadDictRefAsync(db, tenantId, source, rawValue, ct),
            "options" => LoadStaticOptionRef(source, rawValue),
            _ => null
        };
    }

    private async Task<IReadOnlyDictionary<string, object?>?> LoadPageRefAsync(
        ISqlSugarClient db,
        long tenantId,
        DataSourceRef source,
        object rawValue,
        CancellationToken ct)
    {
        var pageCode = source.PageCode?.Trim();
        var valueField = string.IsNullOrWhiteSpace(source.ValueField) ? "id" : source.ValueField.Trim();
        if (string.IsNullOrEmpty(pageCode) || !IsSafeIdentifier(valueField))
            return null;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var targetPage = await db.Queryable<LcPage>()
                .Where(p => p.Code == pageCode
                            && p.TenantId == tenantId
                            && !p.IsDeleted
                            && p.Status == LcPageStatus.Published
                            && p.PublishedVersion > 0)
                .FirstAsync(ct);

            if (targetPage is null)
                return null;

            var version = await db.Queryable<LcPageVersion>()
                .Where(v => v.PageId == targetPage.Id
                            && v.Version == targetPage.PublishedVersion
                            && v.TenantId == tenantId
                            && !v.IsDeleted)
                .FirstAsync(ct);

            if (version is null || string.IsNullOrWhiteSpace(version.ConfigJson))
                return null;

            var targetConfig = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions);
            if (targetConfig is null)
                return null;

            var (physicalTable, allowedFields, includeDocStatus) = ResolvePageTableAndAllowedFields(targetPage, targetConfig);
            if (physicalTable is null)
                return null;

            var fieldByCode = allowedFields.ToDictionary(f => f.Code, StringComparer.Ordinal);
            if (!string.Equals(valueField, "id", StringComparison.Ordinal) && !fieldByCode.ContainsKey(valueField))
                return null;

            var selectCols = new List<string> { "\"id\"" };
            if (includeDocStatus && !fieldByCode.ContainsKey("doc_status"))
            {
                selectCols.Add("\"doc_status\"");
            }

            foreach (var f in allowedFields)
            {
                selectCols.Add(QuoteIdent(f.Code));
            }

            var scalarParam = ConvertLookupScalar(valueField, fieldByCode, rawValue);
            if (scalarParam is null)
                return null;

            var sql = BuildSingleRowPageSelectSql(
                db.CurrentConnectionConfig.DbType,
                selectCols,
                QuoteIdent(physicalTable),
                QuoteIdent(valueField));

            var parameters = new[]
            {
                new SugarParameter("@tenant_id", tenantId),
                new SugarParameter("@val", scalarParam)
            };

            var dt = await db.Ado.GetDataTableAsync(sql, parameters);
            if (dt.Rows.Count == 0)
                return null;

            var row = dt.Rows[0];
            var result = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            };

            if (includeDocStatus && !fieldByCode.ContainsKey("doc_status") && dt.Columns.Contains("doc_status"))
            {
                var statusObj = row["doc_status"];
                result["doc_status"] = statusObj is null or DBNull
                    ? null
                    : Convert.ToInt32(statusObj, CultureInfo.InvariantCulture);
            }

            foreach (var f in allowedFields)
            {
                if (dt.Columns.Contains(f.Code))
                {
                    result[f.Code] = ReadFieldCell(row[f.Code], f);
                }
            }

            return result;
        }
    }

    private (string? PhysicalTable, List<FieldConfig> AllowedFields, bool IncludeDocStatus) ResolvePageTableAndAllowedFields(
        LcPage targetPage,
        PageConfig targetConfig)
    {
        var isSystem = string.Equals(targetConfig.Basic.Storage, "system", StringComparison.OrdinalIgnoreCase);
        var includeDocStatus = string.Equals(targetConfig.Basic.Audit, "confirmAudit", StringComparison.Ordinal);

        if (isSystem)
        {
            var sourceCode = targetConfig.Basic.SystemSource?.Trim();
            if (string.IsNullOrEmpty(sourceCode) || systemPageSources is null)
                return (null, [], false);

            var sysSource = systemPageSources.GetSource(sourceCode);
            if (sysSource is null || !IsSafeIdentifier(sysSource.HeaderTable))
                return (null, [], false);

            var sysDeclared = new HashSet<string>(
                sysSource.HeaderFields.Select(f => f.Code),
                StringComparer.Ordinal);

            var allowed = (targetConfig.Header?.Fields ?? [])
                .Where(f => IsSafeIdentifier(f.Code)
                            && (sysDeclared.Contains(f.Code)
                                || f.Code.StartsWith("ext_", StringComparison.Ordinal)))
                .ToList();

            includeDocStatus = includeDocStatus || sysSource.StatusFields.Contains("doc_status", StringComparer.Ordinal);
            return (sysSource.HeaderTable, allowed, includeDocStatus);
        }

        if (!PageConfigValidator.IsValidCode(targetPage.Code))
            return (null, [], false);

        var autoAllowed = (targetConfig.Header?.Fields ?? [])
            .Where(f => IsSafeIdentifier(f.Code))
            .ToList();

        return ($"lc_{targetPage.Code}", autoAllowed, includeDocStatus);
    }

    private static async Task<IReadOnlyDictionary<string, object?>?> LoadEntityRefAsync(
        ISqlSugarClient db,
        long tenantId,
        DataSourceRef source,
        object rawValue,
        CancellationToken ct)
    {
        if (!TryParseEntityId(rawValue, out var targetId))
            return null;

        var entityType = source.Entity?.Trim().ToLowerInvariant();
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            switch (entityType)
            {
                case "user":
                {
                    var user = await db.Queryable<SysUser>()
                        .Where(u => u.TenantId == tenantId && !u.IsDeleted && u.Status == 1 && u.Id == targetId)
                        .FirstAsync(ct);

                    if (user is null)
                        return null;

                    return new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = user.Id.ToString(CultureInfo.InvariantCulture),
                        ["account"] = user.Account,
                        ["name"] = user.Name,
                        ["orgId"] = user.OrgId.ToString(CultureInfo.InvariantCulture),
                        ["phone"] = user.Phone,
                        ["email"] = user.Email
                    };
                }

                case "org":
                {
                    var org = await db.Queryable<SysOrg>()
                        .Where(o => o.TenantId == tenantId && !o.IsDeleted && o.Status == 1 && o.Id == targetId)
                        .FirstAsync(ct);

                    if (org is null)
                        return null;

                    return new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = org.Id.ToString(CultureInfo.InvariantCulture),
                        ["name"] = org.Name,
                        ["code"] = org.Code,
                        ["parentId"] = org.ParentId.ToString(CultureInfo.InvariantCulture),
                        ["type"] = org.Type
                    };
                }

                case "post":
                {
                    var post = await db.Queryable<SysPost>()
                        .Where(p => p.TenantId == tenantId && !p.IsDeleted && p.Status == 1 && p.Id == targetId)
                        .FirstAsync(ct);

                    if (post is null)
                        return null;

                    return new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = post.Id.ToString(CultureInfo.InvariantCulture),
                        ["name"] = post.Name,
                        ["code"] = post.Code
                    };
                }

                default:
                    return null;
            }
        }
    }

    private async Task<IReadOnlyDictionary<string, object?>?> LoadSqlRefAsync(
        ISqlSugarClient db,
        DataSourceRef source,
        object rawValue,
        CancellationToken ct)
    {
        if (sqlExecutor is null)
            return null;

        var datasourceCode = source.DatasourceCode?.Trim();
        if (string.IsNullOrEmpty(datasourceCode))
            return null;

        LcDatasource? datasource;
        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            datasource = await db.Queryable<LcDatasource>()
                .Where(d => d.Code == datasourceCode && !d.IsDeleted)
                .FirstAsync(ct);
        }

        if (datasource is null)
            return null;

        var declaredParams = SqlDatasourceExecutor.ParseDeclaredParams(datasource.ParamsJson);
        var declaredSet = new HashSet<string>(declaredParams, StringComparer.Ordinal);
        var customParams = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (source.Params is { ValueKind: JsonValueKind.Object } sourceParamsEl)
        {
            foreach (var prop in sourceParamsEl.EnumerateObject())
            {
                if (SqlDatasourceValidator.IsSystemParameter(prop.Name) || !declaredSet.Contains(prop.Name))
                    throw new BizException($"SQL 数据源 '{datasourceCode}' 不允许传入参数 '{prop.Name}'");

                customParams[prop.Name] = SqlDatasourceExecutor.ExtractScalarParamValue(prop.Name, prop.Value);
            }
        }

        var valStr = Convert.ToString(rawValue, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(valStr))
            return null;

        var execResult = await sqlExecutor.ExecuteAsync(
            datasource,
            customParams,
            keyword: null,
            page: 1,
            pageSize: 1,
            valueFilters: [valStr],
            ct: ct);

        var matched = execResult.Items.FirstOrDefault();
        if (matched is null)
            return null;

        // 严禁泄露未声明字段：仅保留数据源声明的 ValueField 与 LabelField
        var filtered = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (matched.Raw is not null)
        {
            var rawIgnoreCase = new Dictionary<string, object?>(matched.Raw, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(datasource.ValueField)
                && rawIgnoreCase.TryGetValue(datasource.ValueField, out var vfVal))
            {
                filtered[datasource.ValueField] = vfVal;
            }

            if (!string.IsNullOrWhiteSpace(datasource.LabelField)
                && rawIgnoreCase.TryGetValue(datasource.LabelField, out var lfVal))
            {
                filtered[datasource.LabelField] = lfVal;
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(datasource.ValueField))
                filtered[datasource.ValueField] = matched.Value;

            if (!string.IsNullOrWhiteSpace(datasource.LabelField))
                filtered[datasource.LabelField] = matched.Label;
        }

        return filtered;
    }

    private static async Task<IReadOnlyDictionary<string, object?>?> LoadDictRefAsync(
        ISqlSugarClient db,
        long tenantId,
        DataSourceRef source,
        object rawValue,
        CancellationToken ct)
    {
        var dictCode = source.DictCode?.Trim();
        var valStr = Convert.ToString(rawValue, CultureInfo.InvariantCulture);
        if (string.IsNullOrEmpty(dictCode) || string.IsNullOrEmpty(valStr))
            return null;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var dictType = await db.Queryable<SysDictType>()
                .Where(t => t.TenantId == tenantId && !t.IsDeleted && t.Code == dictCode && t.Status == 1)
                .FirstAsync(ct);

            if (dictType is null)
                return null;

            var item = await db.Queryable<SysDictData>()
                .Where(d => d.TenantId == tenantId
                            && !d.IsDeleted
                            && d.DictTypeId == dictType.Id
                            && d.Status == 1
                            && d.Value == valStr)
                .FirstAsync(ct);

            if (item is null)
                return null;

            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = item.Value,
                ["label"] = item.Label,
                ["tagColor"] = item.TagColor
            };
        }
    }

    private static IReadOnlyDictionary<string, object?>? LoadStaticOptionRef(DataSourceRef source, object rawValue)
    {
        var valStr = Convert.ToString(rawValue, CultureInfo.InvariantCulture);
        if (source.Options is null || string.IsNullOrEmpty(valStr))
            return null;

        foreach (var opt in source.Options)
        {
            var scalar = ExtractJsonScalar(opt.Value);
            var optStr = Convert.ToString(scalar, CultureInfo.InvariantCulture);
            if (string.Equals(optStr, valStr, StringComparison.Ordinal))
            {
                return new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["value"] = scalar,
                    ["label"] = opt.Label
                };
            }
        }

        return null;
    }

    private static List<string> CollectAllConfigVarReferences(PageConfig config)
    {
        var refs = new List<string>();

        if (config.Basic?.Progress?.Done is { } doneExpr)
        {
            LowCodeRuleEngine.CollectLogicReferences(doneExpr, refs);
        }

        foreach (var field in config.Header?.Fields ?? [])
        {
            if (field.Form?.ReadonlyWhen is { } rw)
                LowCodeRuleEngine.CollectLogicReferences(rw, refs);
            if (field.Form?.HiddenWhen is { } hw)
                LowCodeRuleEngine.CollectLogicReferences(hw, refs);
        }

        foreach (var detail in config.Details ?? [])
        {
            foreach (var field in detail.Fields ?? [])
            {
                if (field.Form?.ReadonlyWhen is { } rw)
                    LowCodeRuleEngine.CollectLogicReferences(rw, refs);
                if (field.Form?.HiddenWhen is { } hw)
                    LowCodeRuleEngine.CollectLogicReferences(hw, refs);
            }
        }

        foreach (var action in config.Actions ?? [])
        {
            if (action.VisibleWhen is { } vw)
                LowCodeRuleEngine.CollectLogicReferences(vw, refs);
            if (action.EnabledWhen is { } ew)
                LowCodeRuleEngine.CollectLogicReferences(ew, refs);
        }

        foreach (var status in config.StatusFields ?? [])
        {
            foreach (var transition in status.Transitions ?? [])
            {
                if (transition.By?.When is { } tw)
                    LowCodeRuleEngine.CollectLogicReferences(tw, refs);
            }
        }

        foreach (var rule in config.Rules ?? [])
        {
            if (rule.Logic is { } ruleLogic)
                LowCodeRuleEngine.CollectLogicReferences(ruleLogic, refs);
        }

        return refs;
    }

    private static object? ConvertParamRawValue(string raw)
    {
        var trimmed = raw.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            return false;

        // 保留带前导零的字符串编码（如 "001"），仅转换规范数字
        if (trimmed.Length > 0 && !(trimmed.Length > 1 && trimmed[0] == '0' && trimmed[1] != '.'))
        {
            if (!trimmed.Contains('.', StringComparison.Ordinal)
                && long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
            {
                return intVal;
            }

            if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal))
            {
                return decVal;
            }
        }

        return raw;
    }

    private static string BuildSingleRowPageSelectSql(
        SqlSugar.DbType dbType,
        IReadOnlyList<string> selectCols,
        string quotedTable,
        string quotedValueCol)
    {
        var cols = string.Join(", ", selectCols);
        var where = $"\"is_deleted\" = 0 AND \"tenant_id\" = @tenant_id AND {quotedValueCol} = @val";

        if (dbType == SqlSugar.DbType.SqlServer)
        {
            return $"SELECT TOP 1 {cols} FROM {quotedTable} WHERE {where}";
        }

        return $"SELECT {cols} FROM {quotedTable} WHERE {where} LIMIT 1";
    }

    private static object? ConvertLookupScalar(
        string valueField,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        object rawValue)
    {
        if (rawValue is JsonElement je)
        {
            rawValue = ExtractJsonScalar(je) ?? string.Empty;
        }

        if (string.Equals(valueField, "id", StringComparison.Ordinal))
        {
            return TryParseEntityId(rawValue, out var idVal) ? idVal : null;
        }

        if (fieldsByCode.TryGetValue(valueField, out var field))
        {
            var str = Convert.ToString(rawValue, CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(str))
                return null;

            if (field.DataType == "int" && int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iVal))
                return iVal;

            if (field.DataType == "decimal" && decimal.TryParse(str, NumberStyles.Number, CultureInfo.InvariantCulture, out var dVal))
                return dVal;

            return str;
        }

        return rawValue;
    }

    private static object? ReadFieldCell(object rawCell, FieldConfig field)
    {
        if (rawCell is null or DBNull)
            return null;

        if (field.Control == "multiSelect")
        {
            var json = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json, AdminJsonOptions.Default);
            }
            catch (JsonException)
            {
                return new List<string> { json };
            }
        }

        return field.DataType switch
        {
            "int" => Convert.ToInt32(rawCell, CultureInfo.InvariantCulture),
            "decimal" => Convert.ToDecimal(rawCell, CultureInfo.InvariantCulture),
            "bool" => rawCell switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
                _ => Convert.ToInt64(rawCell, CultureInfo.InvariantCulture) != 0
            },
            "date" => ConvertToUtcDateTime(rawCell)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "datetime" => ConvertToUtcDateTime(rawCell),
            _ => Convert.ToString(rawCell, CultureInfo.InvariantCulture)
        };
    }

    private static DateTime? ConvertToUtcDateTime(object rawCell)
    {
        if (rawCell is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);

        var str = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(str))
            return null;

        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);

        return null;
    }

    private static bool TryParseEntityId(object? rawValue, out long id)
    {
        id = 0;
        switch (rawValue)
        {
            case null or DBNull:
                return false;
            case long l when l > 0:
                id = l;
                return true;
            case int i when i > 0:
                id = i;
                return true;
            case string s when long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0:
                id = parsed;
                return true;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt64(out var jl) && jl > 0)
                {
                    id = jl;
                    return true;
                }
                if (je.ValueKind == JsonValueKind.String
                    && long.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jp)
                    && jp > 0)
                {
                    id = jp;
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static object? ExtractJsonScalar(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static string? ResolveSourceType(DataSourceRef source)
    {
        if (!string.IsNullOrWhiteSpace(source.Type))
            return source.Type.Trim();

        if (!string.IsNullOrWhiteSpace(source.DictCode))
            return "dict";

        if (source.Options is { Count: > 0 })
            return "options";

        if (!string.IsNullOrWhiteSpace(source.PageCode))
            return "page";

        if (!string.IsNullOrWhiteSpace(source.Entity))
            return "entity";

        if (!string.IsNullOrWhiteSpace(source.DatasourceCode))
            return "sql";

        return null;
    }

    private static bool IsNullOrEmptyValue(object? val)
        => val is null or DBNull || (val is string s && string.IsNullOrWhiteSpace(s));

    private static bool IsSafeIdentifier(string? name)
        => !string.IsNullOrWhiteSpace(name) && SafeIdentifierRegex().IsMatch(name);

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
