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
        var isResolveByValues = valueFilters is { Count: > 0 };

        var mergedParams = MergePageFilterParams(request.Source.Params, request.Params);
        string? scopeParam = null;
        foreach (var k in mergedParams.Keys.Where(k => k.Trim().Equals("scope", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (mergedParams[k].ValueKind == JsonValueKind.String)
            {
                scopeParam = mergedParams[k].GetString()?.Trim();
            }
            mergedParams.Remove(k);
        }

        if (!isResolveByValues && !string.Equals(scopeParam, "all", StringComparison.OrdinalIgnoreCase))
        {
            var availCols = new HashSet<string>(fieldsByCode.Keys, StringComparer.OrdinalIgnoreCase);
            if (sysHeaderSet is not null)
            {
                foreach (var sc in sysHeaderSet)
                {
                    availCols.Add(sc);
                }
            }
            LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(
                whereBuilder, parameters, dataScopeContext, headerPhysicalTableName, availCols);
        }

        if (isResolveByValues)
        {
            var pNames = new List<string>(valueFilters!.Count);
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

        // 主数据（md_* / qm_*）默认在搜索下拉时仅返回启用记录（status = 1）；
        // 按已选 ID 回显（Values 非空）或显式传入 includeDisabled=true 时保留停用记录，避免历史单据丢失名称。
        var isMasterDataTable = headerPhysicalTableName.StartsWith("md_", StringComparison.OrdinalIgnoreCase)
            || headerPhysicalTableName.StartsWith("qm_", StringComparison.OrdinalIgnoreCase)
            || targetPage.Code.StartsWith("md_", StringComparison.OrdinalIgnoreCase)
            || targetPage.Code.StartsWith("qm_", StringComparison.OrdinalIgnoreCase);
        var hasStatusCol = fieldsByCode.ContainsKey("status") || (sysHeaderSet?.Contains("status") ?? false);

        var includeDisabled = TryReadBoolFlag(mergedParams, "includeDisabled")
            || TryReadBoolFlag(mergedParams, "include_disabled");
        var activeOnly = TryReadBoolFlag(mergedParams, "activeOnly")
            || TryReadBoolFlag(mergedParams, "active_only");
        var hasExplicitStatusFilter = mergedParams.Keys.Any(k => string.Equals(k, "status", StringComparison.OrdinalIgnoreCase));

        if (!isResolveByValues
            && hasStatusCol
            && !includeDisabled
            && !hasExplicitStatusFilter
            && (isMasterDataTable || activeOnly))
        {
            parameters.Add(new SugarParameter("@md_enabled_status", 1));
            whereBuilder.Append(" AND \"status\" = @md_enabled_status");
        }

        ApplyPageFilterParameters(
            pageCode,
            mergedParams,
            fieldsByCode,
            sysHeaderSet,
            fieldPerms,
            isMasterDataTable,
            ToPhysCol,
            whereBuilder,
            parameters);

        var keyword = request.Keyword?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            // lookup 的 value 通常是 id，业务编码则保存在独立的 code 列。
            // 仅当页面配置或系统数据源元数据声明 code 且未被字段权限隐藏时加入匹配，
            // 既避免引用不存在的历史/扩展物理列，也避免隐藏字段形成搜索侧信道。
            var keywordColumns = new List<string>(3) { labelCol };
            if (!string.Equals(valueCol, labelCol, StringComparison.OrdinalIgnoreCase))
            {
                keywordColumns.Add(valueCol);
            }

            const string businessCodeField = "code";
            var hasBusinessCodeColumn = fieldsByCode.ContainsKey(businessCodeField)
                || (sysHeaderSet?.Contains(businessCodeField) ?? false);
            if (hasBusinessCodeColumn
                && !LowCodeRuntimeValidator.IsHidden(fieldPerms, $"header.{businessCodeField}"))
            {
                var businessCodeCol = ToPhysCol(businessCodeField);
                if (!keywordColumns.Contains(businessCodeCol, StringComparer.OrdinalIgnoreCase))
                {
                    keywordColumns.Add(businessCodeCol);
                }
            }

            var kwParam = $"%{EscapeLike(keyword)}%";
            parameters.Add(new SugarParameter("@kw", kwParam));
            var keywordPredicate = string.Join(
                " OR ",
                keywordColumns.Select(col => $"{CastToTextExpr(QuoteIdent(col))} LIKE @kw ESCAPE '\\'"));
            whereBuilder.Append($" AND ({keywordPredicate})");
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

    private static Dictionary<string, JsonElement> MergePageFilterParams(
        JsonElement? sourceParams,
        Dictionary<string, JsonElement>? requestParams)
    {
        var merged = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (sourceParams is { ValueKind: JsonValueKind.Object } sourceObj)
        {
            foreach (var prop in sourceObj.EnumerateObject())
            {
                merged[prop.Name] = prop.Value;
            }
        }
        else if (sourceParams is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
        {
            throw new BizException("数据源 source.params 必须是 JSON 对象");
        }

        if (requestParams is not null)
        {
            foreach (var (key, val) in requestParams)
            {
                merged[key] = val;
            }
        }

        return merged;
    }

    private static bool TryReadBoolFlag(IReadOnlyDictionary<string, JsonElement> filterParams, string key)
    {
        if (!filterParams.TryGetValue(key, out var el))
            return false;

        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => el.TryGetInt64(out var n) && n != 0,
            JsonValueKind.String => string.Equals(el.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                                    || el.GetString()?.Trim() == "1",
            _ => false
        };
    }

    private static void ApplyPageFilterParameters(
        string pageCode,
        IReadOnlyDictionary<string, JsonElement> filterParams,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        IReadOnlySet<string>? sysHeaderSet,
        IReadOnlyDictionary<string, string> fieldPerms,
        bool isMasterDataTable,
        Func<string, string> toPhysCol,
        StringBuilder whereBuilder,
        List<SugarParameter> parameters)
    {
        if (filterParams.Count == 0)
            return;

        var hasSupplierCols = (fieldsByCode.ContainsKey("is_supplier") || (sysHeaderSet?.Contains("is_supplier") ?? false))
            && (fieldsByCode.ContainsKey("is_customer") || (sysHeaderSet?.Contains("is_customer") ?? false));
        var hasTypeCol = fieldsByCode.ContainsKey("type") || (sysHeaderSet?.Contains("type") ?? false);
        var fpIdx = 0;

        foreach (var (rawKey, rawVal) in filterParams)
        {
            var trimmedKey = rawKey.Trim();
            if (trimmedKey.Equals("includeDisabled", StringComparison.OrdinalIgnoreCase)
                || trimmedKey.Equals("include_disabled", StringComparison.OrdinalIgnoreCase)
                || trimmedKey.Equals("activeOnly", StringComparison.OrdinalIgnoreCase)
                || trimmedKey.Equals("active_only", StringComparison.OrdinalIgnoreCase)
                || trimmedKey.Equals("scope", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rawVal.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                continue;

            var snakeKey = ToSnakeCase(trimmedKey);
            if (snakeKey is "tenant_id" or "is_deleted")
                throw new BizException($"不允许通过外部参数覆盖系统保留字段 '{rawKey}'");

            if (rawVal.ValueKind != JsonValueKind.Array)
            {
                var precheck = ExtractScalarString(rawVal);
                if (IsUnresolvedTemplateValue(precheck))
                    continue;
            }

            if (snakeKey == "partner_type" || (snakeKey == "type" && hasSupplierCols && !hasTypeCol))
            {
                var pType = UnwrapConstPrefix(ExtractScalarString(rawVal))?.Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(pType))
                    continue;

                switch (pType)
                {
                    case "supplier":
                    {
                        var pName = $"@fp_{fpIdx++}";
                        parameters.Add(new SugarParameter(pName, true));
                        whereBuilder.Append($" AND \"is_supplier\" = {pName}");
                        break;
                    }
                    case "customer":
                    {
                        var pName = $"@fp_{fpIdx++}";
                        parameters.Add(new SugarParameter(pName, true));
                        whereBuilder.Append($" AND \"is_customer\" = {pName}");
                        break;
                    }
                    case "both":
                    {
                        var pName = $"@fp_{fpIdx++}";
                        parameters.Add(new SugarParameter(pName, true));
                        whereBuilder.Append($" AND (\"is_supplier\" = {pName} AND \"is_customer\" = {pName})");
                        break;
                    }
                    default:
                        throw new BizException($"不支持的往来类型过滤参数 '{pType}'");
                }
                continue;
            }

            string? matchedFieldCode = null;
            if (fieldsByCode.ContainsKey(trimmedKey) || (sysHeaderSet?.Contains(trimmedKey) ?? false))
                matchedFieldCode = trimmedKey;
            else if (fieldsByCode.ContainsKey(snakeKey) || (sysHeaderSet?.Contains(snakeKey) ?? false))
                matchedFieldCode = snakeKey;

            if (matchedFieldCode is null)
                throw new BizException($"引用页面 '{pageCode}' 不支持过滤参数 '{rawKey}'");

            if (fieldsByCode.ContainsKey(matchedFieldCode)
                && LowCodeRuntimeValidator.IsHidden(fieldPerms, $"header.{matchedFieldCode}"))
            {
                throw new BizException($"无权按隐藏字段 '{matchedFieldCode}' 过滤", 403, 403);
            }

            var physCol = QuoteIdent(toPhysCol(matchedFieldCode));

            if (rawVal.ValueKind == JsonValueKind.Array)
            {
                var arrScalars = new List<object>();
                foreach (var itemEl in rawVal.EnumerateArray())
                {
                    var scalarStr = UnwrapConstPrefix(ExtractScalarString(itemEl));
                    if (!string.IsNullOrWhiteSpace(scalarStr) && !IsUnresolvedTemplateValue(scalarStr))
                    {
                        arrScalars.Add(ConvertDynamicParamScalar(matchedFieldCode, fieldsByCode, isMasterDataTable, itemEl, scalarStr));
                    }
                }

                if (arrScalars.Count == 0)
                    continue;

                var pNames = new List<string>(arrScalars.Count);
                foreach (var val in arrScalars)
                {
                    var pName = $"@fp_{fpIdx++}";
                    pNames.Add(pName);
                    parameters.Add(new SugarParameter(pName, val));
                }
                whereBuilder.Append($" AND {physCol} IN ({string.Join(", ", pNames)})");
                continue;
            }

            var scalarText = UnwrapConstPrefix(ExtractScalarString(rawVal));
            if (string.IsNullOrWhiteSpace(scalarText) || IsUnresolvedTemplateValue(scalarText))
                continue;

            var paramName = $"@fp_{fpIdx++}";
            parameters.Add(new SugarParameter(paramName, ConvertDynamicParamScalar(matchedFieldCode, fieldsByCode, isMasterDataTable, rawVal, scalarText)));
            whereBuilder.Append($" AND {physCol} = {paramName}");
        }
    }

    private static object ConvertDynamicParamScalar(
        string fieldCode,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        bool isMasterDataTable,
        JsonElement rawEl,
        string scalarText)
    {
        if (isMasterDataTable
            && (fieldCode.EndsWith("_id", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fieldCode, "parent_id", StringComparison.OrdinalIgnoreCase))
            && long.TryParse(scalarText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fkId))
        {
            return fkId;
        }

        if (fieldsByCode.TryGetValue(fieldCode, out var field))
        {
            switch (field.DataType)
            {
                case "bool":
                    if (rawEl.ValueKind == JsonValueKind.True) return true;
                    if (rawEl.ValueKind == JsonValueKind.False) return false;
                    if (scalarText.Equals("true", StringComparison.OrdinalIgnoreCase) || scalarText == "1") return true;
                    if (scalarText.Equals("false", StringComparison.OrdinalIgnoreCase) || scalarText == "0") return false;
                    break;
                case "int" when int.TryParse(scalarText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iVal):
                    return iVal;
                case "decimal" when decimal.TryParse(scalarText, NumberStyles.Number, CultureInfo.InvariantCulture, out var dVal):
                    return dVal;
            }
        }

        return ConvertFilterScalar(fieldCode, fieldsByCode, scalarText);
    }

    private static string? ExtractScalarString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.ToString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static string ToSnakeCase(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var sb = new StringBuilder(input.Length + 4);
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (char.IsUpper(ch))
            {
                if (i > 0 && input[i - 1] != '_' && (char.IsLower(input[i - 1]) || char.IsDigit(input[i - 1])))
                {
                    sb.Append('_');
                }
                sb.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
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

    private static bool IsUnresolvedTemplateValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        return trimmed.StartsWith("{{", StringComparison.Ordinal) && trimmed.EndsWith("}}", StringComparison.Ordinal);
    }

    private static string? UnwrapConstPrefix(string? value)
    {
        if (value is null)
            return null;

        return value.StartsWith("const:", StringComparison.OrdinalIgnoreCase)
            ? value["const:".Length..]
            : value;
    }

    private static string EscapeLike(string input)
        => input.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";
}
