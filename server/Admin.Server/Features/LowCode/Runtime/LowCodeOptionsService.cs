using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Datasources;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码运行时数据源选项查询服务接口（支持 dict / options / page / entity / sql）。
/// </summary>
public interface ILowCodeOptionsService
{
    Task<RuntimeOptionsResponse> QueryOptionsAsync(
        RuntimeOptionsQueryRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// 低代码运行时数据源选项查询服务实现。
/// </summary>
public sealed class LowCodeOptionsService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IFieldPermissionProvider fieldPermissionProvider,
    ISqlDatasourceExecutor? sqlExecutor = null,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ILowCodeOptionsService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<RuntimeOptionsResponse> QueryOptionsAsync(
        RuntimeOptionsQueryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Source is null)
            throw new BizException("数据源配置 source 不能为空");

        var sourceType = ResolveSourceType(request.Source);
        return sourceType switch
        {
            "dict" => await QueryDictOptionsAsync(request, ct),
            "options" => QueryStaticOptions(request),
            "page" => await QueryPageOptionsAsync(request, ct),
            "entity" => await QueryEntityOptionsAsync(request, ct),
            "sql" => await QuerySqlOptionsAsync(request, ct),
            _ => throw new BizException($"不支持的数据源类型 '{sourceType}'")
        };
    }

    private async Task<RuntimeOptionsResponse> QueryDictOptionsAsync(
        RuntimeOptionsQueryRequest request,
        CancellationToken ct)
    {
        var dictCode = request.Source.DictCode?.Trim();
        if (string.IsNullOrEmpty(dictCode))
            throw new BizException("字典数据源必须指定 dictCode");

        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.Code == dictCode && t.Status == 1)
            .FirstAsync(ct);

        if (dictType is null)
            return new RuntimeOptionsResponse();

        var keyword = request.Keyword?.Trim();
        var valueFilters = ExtractStringValues(request.Values);

        var query = db.Queryable<SysDictData>()
            .Where(d => d.DictTypeId == dictType.Id && d.Status == 1)
            .WhereIF(valueFilters is not null, d => valueFilters!.Contains(d.Value))
            .WhereIF(!string.IsNullOrEmpty(keyword), d => d.Label.Contains(keyword!) || d.Value.Contains(keyword!))
            .OrderBy(d => d.Sort)
            .OrderBy(d => d.Id);

        RefAsync<int> total = 0;
        var rows = await query.ToPageListAsync(request.Page, request.PageSize, total, ct);

        var items = rows.Select(d => new RuntimeOptionItem
        {
            Value = d.Value,
            Label = d.Label,
            Raw = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = d.Value,
                ["label"] = d.Label,
                ["tagColor"] = d.TagColor
            }
        }).ToList();

        return new RuntimeOptionsResponse
        {
            Items = items,
            Total = total.Value
        };
    }

    private static RuntimeOptionsResponse QueryStaticOptions(RuntimeOptionsQueryRequest request)
    {
        var sourceOptions = request.Source.Options ?? [];
        var keyword = request.Keyword?.Trim();
        var valueFilters = ExtractStringValues(request.Values);

        var filtered = new List<RuntimeOptionItem>();
        foreach (var opt in sourceOptions)
        {
            var scalar = ExtractJsonValue(opt.Value);
            var scalarStr = Convert.ToString(scalar, CultureInfo.InvariantCulture) ?? string.Empty;

            if (valueFilters is not null && !valueFilters.Contains(scalarStr))
                continue;

            if (!string.IsNullOrEmpty(keyword)
                && !opt.Label.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                && !scalarStr.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            filtered.Add(new RuntimeOptionItem
            {
                Value = scalar,
                Label = opt.Label,
                Raw = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["value"] = scalar,
                    ["label"] = opt.Label
                }
            });
        }

        var total = filtered.Count;
        var paged = filtered
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToList();

        return new RuntimeOptionsResponse
        {
            Items = paged,
            Total = total
        };
    }

    private async Task<RuntimeOptionsResponse> QueryPageOptionsAsync(
        RuntimeOptionsQueryRequest request,
        CancellationToken ct)
    {
        var pageCode = request.Source.PageCode?.Trim();
        var valueField = request.Source.ValueField?.Trim();
        var labelField = request.Source.LabelField?.Trim();

        if (string.IsNullOrEmpty(pageCode) || string.IsNullOrEmpty(valueField) || string.IsNullOrEmpty(labelField))
            throw new BizException("引用页面数据源必须指定 pageCode、valueField 与 labelField");

        var targetPage = await db.Queryable<LcPage>()
            .Where(p => p.Code == pageCode && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .FirstAsync(ct)
            ?? throw new BizException($"引用页面 '{pageCode}' 不存在或尚未发布");

        var version = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == targetPage.Id && v.Version == targetPage.PublishedVersion)
            .FirstAsync(ct)
            ?? throw new BizException($"引用页面 '{pageCode}' 的已发布快照不存在");

        var config = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions)
            ?? throw new BizException($"引用页面 '{pageCode}' 的配置无效");

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var userId = currentUser.UserId ?? 0;
        var fieldPerms = await fieldPermissionProvider.GetFieldPermissionsAsync(targetPage.Id, userId, tenantId, ct);

        ISystemPageSource? sysSource = null;
        HashSet<string>? sysHeaderSet = null;
        var headerPhysicalTableName = $"lc_{targetPage.Code}";
        if (string.Equals(config.Basic?.Storage, "system", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(config.Basic?.SystemSource)
            && systemSourceRegistry is not null)
        {
            sysSource = systemSourceRegistry.GetSource(config.Basic.SystemSource);
            if (sysSource is not null)
            {
                headerPhysicalTableName = sysSource.HeaderTable;
                sysHeaderSet = sysSource.HeaderFields.Select(f => f.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }

        string ToPhysCol(string fieldCode)
        {
            if (string.Equals(fieldCode, "id", StringComparison.Ordinal))
                return "id";
            if (sysSource is null)
                return fieldCode;
            var isExt = !sysHeaderSet!.Contains(fieldCode);
            return DynamicTypeBuilderHelper.ToPhysicalColumnName(fieldCode, isExt);
        }

        var fieldsByCode = (config.Header?.Fields ?? []).ToDictionary(f => f.Code, StringComparer.Ordinal);
        var valueCol = ToPhysCol(ResolveTargetPhysicalColumn(valueField, fieldsByCode, fieldPerms));
        var labelCol = ToPhysCol(ResolveTargetPhysicalColumn(labelField, fieldsByCode, fieldPerms));

        // 组装要投影的非 Hidden 字段（包含 id 及所有非 Hidden 业务字段以支持 fill 带出）
        var visibleHeaderFields = (config.Header?.Fields ?? [])
            .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPerms, $"header.{f.Code}"))
            .ToList();

        var selectCols = new List<string> { "\"id\"" };
        foreach (var f in visibleHeaderFields)
        {
            selectCols.Add(QuoteIdent(ToPhysCol(f.Code)));
        }

        var physicalTable = QuoteIdent(headerPhysicalTableName);
        var parameters = new List<SugarParameter>();
        var whereBuilder = new StringBuilder();
        whereBuilder.Append("\"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        parameters.Add(new SugarParameter("@sys_tenant_id", tenantId));

        AppendDataScopePredicate(whereBuilder, parameters);

        var valueFilters = ExtractStringValues(request.Values);
        if (valueFilters is { Count: > 0 })
        {
            var pNames = new List<string>(valueFilters.Count);
            var idx = 0;
            foreach (var v in valueFilters)
            {
                var pName = $"@val_{idx++}";
                pNames.Add(pName);
                parameters.Add(new SugarParameter(pName, ConvertFilterScalar(valueField, fieldsByCode, v)));
            }

            whereBuilder.Append($" AND {QuoteIdent(valueCol)} IN ({string.Join(", ", pNames)})");
        }
        else if (valueFilters is { Count: 0 })
        {
            return new RuntimeOptionsResponse();
        }

        var keyword = request.Keyword?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            var kwParam = $"%{EscapeLike(keyword)}%";
            parameters.Add(new SugarParameter("@kw", kwParam));
            whereBuilder.Append(
                $" AND ({CastToTextExpr(QuoteIdent(labelCol))} LIKE @kw ESCAPE '\\' OR {CastToTextExpr(QuoteIdent(valueCol))} LIKE @kw ESCAPE '\\')");
        }

        var countSql = $"SELECT COUNT(1) FROM {physicalTable} WHERE {whereBuilder}";
        var total = await db.Ado.GetIntAsync(countSql, parameters.ToArray());
        if (total == 0)
            return new RuntimeOptionsResponse();

        var offset = (request.Page - 1) * request.PageSize;
        var pageSql = BuildPagedSelectSql(
            selectCols,
            physicalTable,
            whereBuilder.ToString(),
            "\"id\" DESC",
            request.PageSize,
            offset,
            parameters);

        var dataTable = await db.Ado.GetDataTableAsync(pageSql, parameters.ToArray());
        var items = new List<RuntimeOptionItem>(dataTable.Rows.Count);

        foreach (DataRow row in dataTable.Rows)
        {
            var raw = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            };

            foreach (var f in visibleHeaderFields)
            {
                var physCol = ToPhysCol(f.Code);
                raw[f.Code] = ReadFieldCell(row[physCol], f);
            }

            raw.TryGetValue(valueField, out var optValue);
            raw.TryGetValue(labelField, out var optLabelObj);
            var optLabel = Convert.ToString(optLabelObj, CultureInfo.InvariantCulture) ?? string.Empty;

            items.Add(new RuntimeOptionItem
            {
                Value = optValue,
                Label = optLabel,
                Raw = raw
            });
        }

        return new RuntimeOptionsResponse
        {
            Items = items,
            Total = total
        };
    }

    private async Task<RuntimeOptionsResponse> QueryEntityOptionsAsync(
        RuntimeOptionsQueryRequest request,
        CancellationToken ct)
    {
        var entityType = request.Source.Entity?.Trim().ToLowerInvariant();
        var keyword = request.Keyword?.Trim();
        var valueFilters = ExtractStringValues(request.Values);

        switch (entityType)
        {
            case "user":
            {
                List<long>? idFilters = null;
                if (valueFilters is not null)
                {
                    idFilters = valueFilters
                        .Select(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : (long?)null)
                        .Where(id => id.HasValue)
                        .Select(id => id!.Value)
                        .ToList();

                    if (idFilters.Count == 0)
                        return new RuntimeOptionsResponse();
                }

                // SysUser 实现 IOrgScoped，自动受租户与 IDataScopeContext 过滤
                var query = db.Queryable<SysUser>()
                    .Where(u => u.Status == 1)
                    .WhereIF(idFilters is not null, u => idFilters!.Contains(u.Id))
                    .WhereIF(!string.IsNullOrEmpty(keyword), u => u.Name.Contains(keyword!) || u.Account.Contains(keyword!))
                    .OrderByDescending(u => u.Id);

                RefAsync<int> total = 0;
                var users = await query.ToPageListAsync(request.Page, request.PageSize, total, ct);

                var items = users.Select(u => new RuntimeOptionItem
                {
                    Value = u.Id.ToString(CultureInfo.InvariantCulture),
                    Label = u.Name,
                    Raw = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = u.Id.ToString(CultureInfo.InvariantCulture),
                        ["account"] = u.Account,
                        ["name"] = u.Name,
                        ["orgId"] = u.OrgId.ToString(CultureInfo.InvariantCulture),
                        ["phone"] = u.Phone,
                        ["email"] = u.Email
                    }
                }).ToList();

                return new RuntimeOptionsResponse { Items = items, Total = total.Value };
            }

            case "org":
            {
                List<long>? idFilters = null;
                if (valueFilters is not null)
                {
                    idFilters = valueFilters
                        .Select(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : (long?)null)
                        .Where(id => id.HasValue)
                        .Select(id => id!.Value)
                        .ToList();

                    if (idFilters.Count == 0)
                        return new RuntimeOptionsResponse();
                }

                var scope = dataScopeContext.IsFilterEnabled ? dataScopeContext.Current : EffectiveDataScope.All();
                if (!scope.IsAll && scope.AllowedOrgIds.Count == 0 && !scope.IncludeSelf)
                {
                    return new RuntimeOptionsResponse();
                }

                var allowedOrgs = scope.AllowedOrgIds.ToList();
                var userId = currentUser.UserId ?? 0;
                var userOrgId = currentUser.OrgId ?? 0;

                var query = db.Queryable<SysOrg>()
                    .Where(o => o.Status == 1)
                    .WhereIF(!scope.IsAll, o =>
                        (allowedOrgs.Count > 0 && allowedOrgs.Contains(o.Id))
                        || (scope.IncludeSelf && ((userOrgId > 0 && o.Id == userOrgId) || (userId > 0 && o.CreatedBy == userId))))
                    .WhereIF(idFilters is not null, o => idFilters!.Contains(o.Id))
                    .WhereIF(!string.IsNullOrEmpty(keyword), o => o.Name.Contains(keyword!) || o.Code.Contains(keyword!))
                    .OrderBy(o => o.Sort)
                    .OrderBy(o => o.Id);

                RefAsync<int> total = 0;
                var orgs = await query.ToPageListAsync(request.Page, request.PageSize, total, ct);

                var items = orgs.Select(o => new RuntimeOptionItem
                {
                    Value = o.Id.ToString(CultureInfo.InvariantCulture),
                    Label = o.Name,
                    Raw = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = o.Id.ToString(CultureInfo.InvariantCulture),
                        ["name"] = o.Name,
                        ["code"] = o.Code,
                        ["parentId"] = o.ParentId.ToString(CultureInfo.InvariantCulture),
                        ["type"] = o.Type
                    }
                }).ToList();

                return new RuntimeOptionsResponse { Items = items, Total = total.Value };
            }

            case "post":
            {
                List<long>? idFilters = null;
                if (valueFilters is not null)
                {
                    idFilters = valueFilters
                        .Select(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : (long?)null)
                        .Where(id => id.HasValue)
                        .Select(id => id!.Value)
                        .ToList();

                    if (idFilters.Count == 0)
                        return new RuntimeOptionsResponse();
                }

                var scope = dataScopeContext.IsFilterEnabled ? dataScopeContext.Current : EffectiveDataScope.All();
                if (!scope.IsAll && scope.AllowedOrgIds.Count == 0 && !scope.IncludeSelf)
                {
                    return new RuntimeOptionsResponse();
                }

                var query = db.Queryable<SysPost>()
                    .Where(p => p.Status == 1)
                    .WhereIF(idFilters is not null, p => idFilters!.Contains(p.Id))
                    .WhereIF(!string.IsNullOrEmpty(keyword), p => p.Name.Contains(keyword!) || p.Code.Contains(keyword!))
                    .OrderBy(p => p.Sort)
                    .OrderBy(p => p.Id);

                RefAsync<int> total = 0;
                var posts = await query.ToPageListAsync(request.Page, request.PageSize, total, ct);

                var items = posts.Select(p => new RuntimeOptionItem
                {
                    Value = p.Id.ToString(CultureInfo.InvariantCulture),
                    Label = p.Name,
                    Raw = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = p.Id.ToString(CultureInfo.InvariantCulture),
                        ["name"] = p.Name,
                        ["code"] = p.Code
                    }
                }).ToList();

                return new RuntimeOptionsResponse { Items = items, Total = total.Value };
            }

            default:
                throw new BizException($"不支持的系统实体类型 '{request.Source.Entity}'");
        }
    }

    private void AppendDataScopePredicate(StringBuilder whereBuilder, List<SugarParameter> parameters)
    {
        if (!dataScopeContext.IsFilterEnabled || dataScopeContext.Current.IsAll)
            return;

        var scope = dataScopeContext.Current;
        var orClauses = new List<string>();

        if (scope.AllowedOrgIds.Count > 0)
        {
            var pNames = new List<string>(scope.AllowedOrgIds.Count);
            for (var i = 0; i < scope.AllowedOrgIds.Count; i++)
            {
                var pName = $"@ds_org_{i}";
                pNames.Add(pName);
                parameters.Add(new SugarParameter(pName, scope.AllowedOrgIds[i]));
            }
            orClauses.Add($"\"org_id\" IN ({string.Join(", ", pNames)})");
        }

        if (scope.IncludeSelf && currentUser.UserId.HasValue)
        {
            parameters.Add(new SugarParameter("@ds_self_uid", currentUser.UserId.Value));
            orClauses.Add("\"created_by\" = @ds_self_uid");
        }

        if (orClauses.Count == 0)
        {
            whereBuilder.Append(" AND 1 = 0");
        }
        else
        {
            whereBuilder.Append($" AND ({string.Join(" OR ", orClauses)})");
        }
    }

    private async Task<RuntimeOptionsResponse> QuerySqlOptionsAsync(
        RuntimeOptionsQueryRequest request,
        CancellationToken ct)
    {
        if (sqlExecutor is null)
            throw new BizException("SQL 数据源执行器未注册");

        var datasourceCode = request.Source.DatasourceCode?.Trim();
        if (string.IsNullOrEmpty(datasourceCode))
            throw new BizException("SQL 数据源必须指定 datasourceCode");

        var datasource = await db.Queryable<LcDatasource>()
            .Where(d => d.Code == datasourceCode)
            .FirstAsync(ct)
            ?? throw new BizException($"SQL 数据源 '{datasourceCode}' 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var declaredParams = SqlDatasourceExecutor.ParseDeclaredParams(datasource.ParamsJson);
        var declaredSet = new HashSet<string>(declaredParams, StringComparer.Ordinal);
        var customParams = new Dictionary<string, object?>(StringComparer.Ordinal);

        // 先读取 source.params，再读取 request.Params；任何系统参数或未声明参数均直接拒绝
        if (request.Source.Params is { ValueKind: JsonValueKind.Object } sourceParamsEl)
        {
            foreach (var prop in sourceParamsEl.EnumerateObject())
            {
                ValidateAndAddSqlParam(prop.Name, prop.Value, datasourceCode, declaredSet, customParams);
            }
        }
        else if (request.Source.Params is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            throw new BizException("数据源 source.params 必须是 JSON 对象");
        }

        if (request.Params is not null)
        {
            foreach (var (key, val) in request.Params)
            {
                ValidateAndAddSqlParam(key, val, datasourceCode, declaredSet, customParams);
            }
        }

        var valueFilters = ExtractStringValues(request.Values);
        var result = await sqlExecutor.ExecuteAsync(
            datasource,
            customParams,
            request.Keyword,
            request.Page,
            request.PageSize,
            valueFilters,
            ct);

        return new RuntimeOptionsResponse
        {
            Items = result.Items,
            Total = result.Total
        };
    }

    private static void ValidateAndAddSqlParam(
        string key,
        JsonElement value,
        string datasourceCode,
        HashSet<string> declaredSet,
        Dictionary<string, object?> customParams)
    {
        if (SqlDatasourceValidator.IsSystemParameter(key))
            throw new BizException($"不允许通过外部参数覆盖系统保留参数 '{key}'");

        if (!declaredSet.Contains(key))
            throw new BizException($"参数 '{key}' 未在 SQL 数据源 '{datasourceCode}' 中声明");

        customParams[key] = SqlDatasourceExecutor.ExtractScalarParamValue(key, value);
    }

    private static string ResolveTargetPhysicalColumn(
        string fieldCode,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        IReadOnlyDictionary<string, string> fieldPerms)
    {
        if (string.Equals(fieldCode, "id", StringComparison.Ordinal))
            return "id";

        if (!fieldsByCode.ContainsKey(fieldCode))
            throw new BizException($"引用页面中不存在字段 '{fieldCode}'");

        if (LowCodeRuntimeValidator.IsHidden(fieldPerms, $"header.{fieldCode}"))
            throw new BizException($"无权访问引用页面的字段 '{fieldCode}'", 403, 403);

        return fieldCode;
    }

    private static object ConvertFilterScalar(
        string fieldCode,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        string rawValue)
    {
        if (string.Equals(fieldCode, "id", StringComparison.Ordinal)
            && long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idVal))
        {
            return idVal;
        }

        if (fieldsByCode.TryGetValue(fieldCode, out var field))
        {
            if (field.DataType == "int" && int.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iVal))
                return iVal;

            if (field.DataType == "decimal" && decimal.TryParse(rawValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var dVal))
                return dVal;
        }

        return rawValue;
    }

    private string BuildPagedSelectSql(
        IReadOnlyList<string> selectCols,
        string physicalTable,
        string whereClause,
        string orderByClause,
        int pageSize,
        int offset,
        List<SugarParameter> parameters)
    {
        parameters.Add(new SugarParameter("@limit", pageSize));
        parameters.Add(new SugarParameter("@offset", offset));

        var cols = string.Join(", ", selectCols);
        if (db.CurrentConnectionConfig.DbType == SqlSugar.DbType.SqlServer)
        {
            return $"SELECT {cols} FROM {physicalTable} WHERE {whereClause} ORDER BY {orderByClause} OFFSET @offset ROWS FETCH NEXT @limit ROWS ONLY";
        }

        return $"SELECT {cols} FROM {physicalTable} WHERE {whereClause} ORDER BY {orderByClause} LIMIT @limit OFFSET @offset";
    }

    private string CastToTextExpr(string quotedCol) => db.CurrentConnectionConfig.DbType switch
    {
        SqlSugar.DbType.MySql => $"CAST({quotedCol} AS CHAR)",
        SqlSugar.DbType.SqlServer => $"CAST({quotedCol} AS NVARCHAR(MAX))",
        _ => $"CAST({quotedCol} AS TEXT)"
    };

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

    private static HashSet<string>? ExtractStringValues(List<JsonElement>? values)
    {
        if (values is null)
            return null;

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var el in values)
        {
            var str = el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(str))
            {
                set.Add(str);
            }
        }

        return set;
    }

    private static object? ExtractJsonValue(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static string EscapeLike(string input)
        => input.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";
}
