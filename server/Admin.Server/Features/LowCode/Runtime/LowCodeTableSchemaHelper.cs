using System.Globalization;
using System.Text;
using System.Text.Json;
using Admin.Framework.DataScope;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.SystemBinding;
using FluentValidation;
using FluentValidation.Results;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

internal sealed record ResolvedHeaderSchema(
    string PhysicalTable,
    bool IsSystemStorage,
    ISystemPageSource? SystemSource,
    HashSet<string> SystemFieldCodes);

internal sealed record ResolvedDetailSchema(
    string PhysicalTable,
    bool IsSystemStorage,
    HashSet<string> SystemFieldCodes);

/// <summary>
/// 低代码运行时物理表名、扩展列名与筛选/排序 SQL 构建共享辅助类（兼容 auto 与 system 存储）。
/// </summary>
internal static class LowCodeTableSchemaHelper
{
    public static readonly HashSet<string> SupportedFilterOperators = new(StringComparer.Ordinal)
    {
        "contains", "eq", "neq", "gt", "lt", "between", "isEmpty"
    };

    public static bool IsAuditEnabled(PageConfig config)
        => string.Equals(config.Basic?.Audit, "confirmAudit", StringComparison.Ordinal);

    public static bool HasDocStatusColumn(PageConfig config, ISystemPageSource? sysSource)
        => IsAuditEnabled(config)
           || (sysSource?.StatusFields.Contains("doc_status", StringComparer.OrdinalIgnoreCase) ?? false);

    public static void AppendDataScopePredicate(
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
        IDataScopeContext dataScopeContext,
        long userId)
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

        if (scope.IncludeSelf && userId > 0)
        {
            parameters.Add(new SugarParameter("@ds_self_uid", userId));
            orClauses.Add("\"created_by\" = @ds_self_uid");
        }

        whereBuilder.Append(orClauses.Count == 0
            ? " AND 1 = 0"
            : $" AND ({string.Join(" OR ", orClauses)})");
    }

    /// <summary>
    /// 按用户获准访问的仓库列表追加仓库权限过滤条件（超管/租户管理员放行；未分配仓库的非管理员默认 0 个仓库）。
    /// </summary>
    public static void AppendWarehouseScopePredicate(
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
        IDataScopeContext dataScopeContext,
        ResolvedHeaderSchema headerSchema,
        PageConfig config)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sysCols = headerSchema.SystemFieldCodes ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in sysCols)
        {
            cols.Add(c);
        }
        if (config.Header?.Fields is not null)
        {
            foreach (var f in config.Header.Fields)
            {
                if (!string.IsNullOrWhiteSpace(f.Code))
                {
                    cols.Add(GetPhysicalColumnName(f.Code, headerSchema.IsSystemStorage, sysCols));
                }
            }
        }

        AppendWarehouseScopePredicate(whereBuilder, parameters, dataScopeContext, headerSchema.PhysicalTable, cols);
    }

    /// <summary>
    /// 按物理表及列集合追加用户仓库权限过滤条件。
    /// </summary>
    public static void AppendWarehouseScopePredicate(
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
        IDataScopeContext dataScopeContext,
        string physicalTable,
        IReadOnlyCollection<string> availableColumns)
    {
        if (!dataScopeContext.IsFilterEnabled || dataScopeContext.Current.IsAllWarehouses)
            return;

        var isWarehouseMaster = string.Equals(physicalTable, "md_warehouse", StringComparison.OrdinalIgnoreCase);
        var hasWarehouseCol = availableColumns.Contains("warehouse_id", StringComparer.OrdinalIgnoreCase);
        var hasToWarehouseCol = availableColumns.Contains("to_warehouse_id", StringComparer.OrdinalIgnoreCase);

        if (!isWarehouseMaster && !hasWarehouseCol && !hasToWarehouseCol)
            return;

        var allowedWhIds = dataScopeContext.Current.AllowedWarehouseIds;
        if (allowedWhIds.Count == 0)
        {
            whereBuilder.Append(" AND 1 = 0");
            return;
        }

        var prefix = $"@ws_wh_{parameters.Count}_";
        var pNames = new List<string>(allowedWhIds.Count);
        for (var i = 0; i < allowedWhIds.Count; i++)
        {
            var pName = $"{prefix}{i}";
            pNames.Add(pName);
            parameters.Add(new SugarParameter(pName, allowedWhIds[i]));
        }

        var inList = string.Join(", ", pNames);
        if (isWarehouseMaster)
        {
            whereBuilder.Append($" AND \"id\" IN ({inList})");
        }
        else if (hasWarehouseCol && hasToWarehouseCol)
        {
            whereBuilder.Append($" AND (\"warehouse_id\" IN ({inList}) OR \"to_warehouse_id\" IN ({inList}))");
        }
        else if (hasWarehouseCol)
        {
            whereBuilder.Append($" AND \"warehouse_id\" IN ({inList})");
        }
        else
        {
            whereBuilder.Append($" AND \"to_warehouse_id\" IN ({inList})");
        }
    }

    public static ResolvedHeaderSchema ResolveHeaderSchema(
        string pageCode,
        PageConfig config,
        ISystemPageSourceRegistry? registry)
    {
        if (string.Equals(config.Basic?.Storage, "system", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(config.Basic?.SystemSource)
            && registry is not null)
        {
            var sysSource = registry.GetSource(config.Basic.SystemSource);
            if (sysSource is not null)
            {
                var fieldCodes = sysSource.HeaderFields
                    .Select(f => f.Code)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return new ResolvedHeaderSchema(sysSource.HeaderTable, true, sysSource, fieldCodes);
            }
        }

        return new ResolvedHeaderSchema(
            $"lc_{pageCode}",
            false,
            null,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    public static ResolvedDetailSchema ResolveDetailSchema(
        string pageCode,
        string detailCode,
        PageConfig config,
        ISystemPageSourceRegistry? registry)
    {
        if (string.Equals(config.Basic?.Storage, "system", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(config.Basic?.SystemSource)
            && registry is not null)
        {
            var sysSource = registry.GetSource(config.Basic.SystemSource);
            var sysDetail = sysSource?.DetailTables
                .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.OrdinalIgnoreCase));

            if (sysSource is not null && sysDetail is not null)
            {
                var fieldCodes = sysSource.DetailFieldsByTable.TryGetValue(sysDetail.Code, out var fields)
                    ? fields.Select(f => f.Code).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                return new ResolvedDetailSchema(sysDetail.PhysicalTable, true, fieldCodes);
            }
        }

        return new ResolvedDetailSchema(
            $"lc_{pageCode}_{detailCode}",
            false,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    public static string GetPhysicalColumnName(
        string fieldCode,
        bool isSystemStorage,
        IReadOnlySet<string> systemFieldCodes)
    {
        if (!isSystemStorage || systemFieldCodes.Contains(fieldCode) || PageConfigValidator.IsReservedColumnName(fieldCode))
            return fieldCode;

        return DynamicTypeBuilderHelper.ToPhysicalColumnName(fieldCode, isExtension: true);
    }

    public static int ReadRecordVersion(IReadOnlyDictionary<string, object?> row)
    {
        if (row.TryGetValue("version", out var v) && v is not null and not DBNull)
            return Convert.ToInt32(v, CultureInfo.InvariantCulture);

        if (row.TryGetValue("row_version", out var rv) && rv is not null and not DBNull)
            return Convert.ToInt32(rv, CultureInfo.InvariantCulture);

        return 1;
    }

    public static void ApplyConditionsAndKeyword(
        ISqlSugarClient db,
        string pageCode,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        ISystemPageSourceRegistry? systemSourceRegistry,
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
        IReadOnlyDictionary<string, string> fieldPermissions,
        IReadOnlyList<RuntimeQueryCondition>? conditions,
        string? rawKeyword)
    {
        var headerFields = config.Header?.Fields ?? [];
        var fieldsByCode = headerFields.ToDictionary(f => f.Code, StringComparer.Ordinal);
        var detailsByCode = (config.Details ?? []).ToDictionary(d => d.Code, StringComparer.Ordinal);
        var statusFieldsByCode = (config.StatusFields ?? []).ToDictionary(s => s.Code, StringComparer.Ordinal);
        var hasDocStatus = HasDocStatusColumn(config, headerSchema.SystemSource);
        var headerTableIdent = QuoteIdent(headerSchema.PhysicalTable);
        var paramIndex = 0;

        var conditionList = conditions ?? [];
        for (var i = 0; i < conditionList.Count; i++)
        {
            var cond = conditionList[i];
            var filterKey = $"filters[{i}]";

            if (string.IsNullOrWhiteSpace(cond.Field))
            {
                throw CreateFilterValidationException(filterKey, $"第 {i + 1} 项查询条件字段不能为空");
            }

            if (string.IsNullOrWhiteSpace(cond.Op) || !SupportedFilterOperators.Contains(cond.Op))
            {
                throw CreateFilterValidationException(filterKey, $"第 {i + 1} 项查询条件不支持当前操作符");
            }

            if (string.Equals(cond.Field, "createdAt", StringComparison.Ordinal))
            {
                var sysCreatedAt = new FieldConfig { Code = "created_at", Label = "创建时间", DataType = "datetime" };
                AppendConditionClause(db, whereBuilder, parameters, "created_at", sysCreatedAt, cond, filterKey, ref paramIndex);
                continue;
            }

            if (string.Equals(cond.Field, "docStatus", StringComparison.Ordinal) && hasDocStatus)
            {
                var sysDocStatus = new FieldConfig { Code = "doc_status", Label = "单据状态", DataType = "int" };
                AppendConditionClause(db, whereBuilder, parameters, "doc_status", sysDocStatus, cond, filterKey, ref paramIndex);
                continue;
            }

            // 支持 {detailCode}.{field} 明细筛选（EXISTS 子查询避免单头重复）
            var dotIdx = cond.Field.IndexOf('.', StringComparison.Ordinal);
            if (dotIdx > 0 && dotIdx < cond.Field.Length - 1)
            {
                var detailCode = cond.Field[..dotIdx];
                var detailFieldCode = cond.Field[(dotIdx + 1)..];
                if (!detailsByCode.TryGetValue(detailCode, out var detailCfg))
                {
                    throw CreateFilterValidationException(filterKey, $"第 {i + 1} 项查询条件对应的明细不存在或不允许过滤");
                }

                var detailField = (detailCfg.Fields ?? [])
                    .FirstOrDefault(f => string.Equals(f.Code, detailFieldCode, StringComparison.Ordinal));
                if (detailField is null)
                {
                    throw CreateFilterValidationException(filterKey, $"第 {i + 1} 项查询条件字段不存在或不允许过滤");
                }

                var isDetailFilterable = detailField.List?.QuickFilter == true
                    || detailField.List?.Condition == true
                    || detailField.List?.ColumnFilter == true;
                if (!isDetailFilterable || LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"details.{detailCfg.Code}.{detailField.Code}"))
                {
                    throw CreateFilterValidationException(filterKey, $"「{detailField.Label}」未配置为可过滤字段或无权查看");
                }

                var detailSchema = ResolveDetailSchema(pageCode, detailCfg.Code, config, systemSourceRegistry);
                var detailPhysCol = GetPhysicalColumnName(detailField.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
                var detailWhere = new StringBuilder();
                AppendConditionClause(
                    db,
                    detailWhere,
                    parameters,
                    detailPhysCol,
                    detailField,
                    cond,
                    filterKey,
                    ref paramIndex,
                    tableAlias: "_dt");

                whereBuilder.Append(
                    $" AND EXISTS (SELECT 1 FROM {QuoteIdent(detailSchema.PhysicalTable)} AS \"_dt\" " +
                    $"WHERE \"_dt\".\"header_id\" = {headerTableIdent}.\"id\" " +
                    $"AND \"_dt\".\"tenant_id\" = @sys_tenant_id AND \"_dt\".\"is_deleted\" = 0{detailWhere})");
                continue;
            }

            if (statusFieldsByCode.TryGetValue(cond.Field, out var statusCfg))
            {
                var isDocStatusAlias = string.Equals(statusCfg.Code, "doc_status", StringComparison.OrdinalIgnoreCase);
                var statusField = new FieldConfig
                {
                    Code = statusCfg.Code,
                    Label = string.IsNullOrWhiteSpace(statusCfg.Label) ? "业务状态" : statusCfg.Label,
                    DataType = isDocStatusAlias && headerSchema.IsSystemStorage ? "int" : "string"
                };
                var physStatusCol = GetPhysicalColumnName(statusCfg.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
                AppendConditionClause(db, whereBuilder, parameters, physStatusCol, statusField, cond, filterKey, ref paramIndex);
                continue;
            }

            if (!fieldsByCode.TryGetValue(cond.Field, out var fieldConfig))
            {
                throw CreateFilterValidationException(filterKey, $"第 {i + 1} 项查询字段不存在或不允许过滤");
            }

            var isFilterable = fieldConfig.List?.QuickFilter == true
                || fieldConfig.List?.Condition == true
                || fieldConfig.List?.ColumnFilter == true
                || (headerSchema.SystemSource?.FilterableFields.Contains(fieldConfig.Code, StringComparer.OrdinalIgnoreCase) ?? false);
            if (!isFilterable || LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{fieldConfig.Code}"))
            {
                throw CreateFilterValidationException(filterKey, $"「{fieldConfig.Label}」未配置为可过滤字段或当前无权查看");
            }

            var physCol = GetPhysicalColumnName(fieldConfig.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            AppendConditionClause(db, whereBuilder, parameters, physCol, fieldConfig, cond, filterKey, ref paramIndex);
        }

        var keyword = rawKeyword?.Trim();
        if (!string.IsNullOrEmpty(keyword))
        {
            var searchableFields = headerFields
                .Where(f => f.List?.QuickFilter == true && !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{f.Code}"))
                .ToList();

            if (searchableFields.Count == 0)
            {
                searchableFields = headerFields
                    .Where(f => f.DataType is "string" or "text"
                                && !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{f.Code}"))
                    .ToList();
            }

            if (searchableFields.Count > 0)
            {
                parameters.Add(new SugarParameter("@kw", $"%{EscapeLike(keyword)}%"));
                var kwClauses = searchableFields.Select(f =>
                {
                    var physCol = GetPhysicalColumnName(f.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
                    return $"{CastToTextExpr(db, QuoteIdent(physCol))} LIKE @kw ESCAPE '\\'";
                });
                whereBuilder.Append($" AND ({string.Join(" OR ", kwClauses)})");
            }
        }
    }

    public static string BuildOrderByClause(
        string? sortBy,
        bool? sortDesc,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        IReadOnlyDictionary<string, string> fieldPermissions)
    {
        if (string.IsNullOrWhiteSpace(sortBy))
            return "\"id\" DESC";

        var direction = sortDesc == true ? "DESC" : "ASC";
        return sortBy switch
        {
            "id" => $"\"id\" {direction}",
            "createdAt" => $"\"created_at\" {direction}",
            "updatedAt" => $"\"updated_at\" {direction}",
            _ => ResolveBusinessSortColumn(sortBy, direction, config, headerSchema, fieldPermissions)
        };
    }

    private static string ResolveBusinessSortColumn(
        string sortBy,
        string direction,
        PageConfig config,
        ResolvedHeaderSchema headerSchema,
        IReadOnlyDictionary<string, string> fieldPermissions)
    {
        var fieldsByCode = (config.Header?.Fields ?? []).ToDictionary(f => f.Code, StringComparer.Ordinal);
        if (!fieldsByCode.TryGetValue(sortBy, out var fieldConfig))
        {
            throw new BizException($"字段 '{sortBy}' 不允许排序", 400, 400);
        }

        var isSortable = fieldConfig.List?.Sortable == true
            || (headerSchema.SystemSource?.SortableFields.Contains(fieldConfig.Code, StringComparer.OrdinalIgnoreCase) ?? false);
        if (!isSortable || LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{fieldConfig.Code}"))
        {
            throw new BizException($"「{fieldConfig.Label}」不允许排序", 400, 400);
        }

        var physCol = GetPhysicalColumnName(fieldConfig.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
        return $"{QuoteIdent(physCol)} {direction}";
    }

    private static void AppendConditionClause(
        ISqlSugarClient db,
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
        string physicalColumn,
        FieldConfig field,
        RuntimeQueryCondition cond,
        string filterKey,
        ref int paramIndex,
        string? tableAlias = null)
    {
        var col = string.IsNullOrEmpty(tableAlias)
            ? QuoteIdent(physicalColumn)
            : $"{QuoteIdent(tableAlias)}.{QuoteIdent(physicalColumn)}";

        switch (cond.Op)
        {
            case "isEmpty":
                whereBuilder.Append(field.DataType is "string" or "text"
                    ? $" AND ({col} IS NULL OR {col} = '')"
                    : $" AND {col} IS NULL");
                break;

            case "contains":
            {
                var text = ExtractScalarString(cond.Value);
                if (!string.IsNullOrEmpty(text))
                {
                    var pName = $"@c_{paramIndex++}";
                    parameters.Add(new SugarParameter(pName, $"%{EscapeLike(text)}%"));
                    whereBuilder.Append($" AND {CastToTextExpr(db, col)} LIKE {pName} ESCAPE '\\'");
                }
                break;
            }

            case "eq":
            {
                var val = ConvertConditionValue(field, cond.Value, filterKey);
                if (val is null)
                {
                    whereBuilder.Append($" AND {col} IS NULL");
                }
                else
                {
                    var pName = $"@c_{paramIndex++}";
                    parameters.Add(new SugarParameter(pName, val));
                    whereBuilder.Append($" AND {col} = {pName}");
                }
                break;
            }

            case "neq":
            {
                var val = ConvertConditionValue(field, cond.Value, filterKey);
                if (val is null)
                {
                    whereBuilder.Append($" AND {col} IS NOT NULL");
                }
                else
                {
                    var pName = $"@c_{paramIndex++}";
                    parameters.Add(new SugarParameter(pName, val));
                    whereBuilder.Append($" AND ({col} <> {pName} OR {col} IS NULL)");
                }
                break;
            }

            case "gt":
            {
                var val = ConvertConditionValue(field, cond.Value, filterKey)
                    ?? throw CreateFilterValidationException(filterKey, $"「{field.Label}」的比较值不能为空");
                var pName = $"@c_{paramIndex++}";
                parameters.Add(new SugarParameter(pName, val));
                whereBuilder.Append($" AND {col} > {pName}");
                break;
            }

            case "lt":
            {
                var val = ConvertConditionValue(field, cond.Value, filterKey)
                    ?? throw CreateFilterValidationException(filterKey, $"「{field.Label}」的比较值不能为空");
                var pName = $"@c_{paramIndex++}";
                parameters.Add(new SugarParameter(pName, val));
                whereBuilder.Append($" AND {col} < {pName}");
                break;
            }

            case "between":
            {
                var startVal = ConvertConditionValue(field, cond.Value, filterKey);
                var endVal = ConvertConditionValue(field, cond.ValueEnd, filterKey, isRangeEnd: true);
                if (startVal is null && endVal is null)
                    throw CreateFilterValidationException(filterKey, $"「{field.Label}」至少需要提供一个区间边界值");

                if (startVal is not null)
                {
                    var pStart = $"@c_{paramIndex++}";
                    parameters.Add(new SugarParameter(pStart, startVal));
                    whereBuilder.Append($" AND {col} >= {pStart}");
                }
                if (endVal is not null)
                {
                    var pEnd = $"@c_{paramIndex++}";
                    parameters.Add(new SugarParameter(pEnd, endVal));
                    whereBuilder.Append($" AND {col} <= {pEnd}");
                }
                break;
            }
        }
    }

    private static object? ConvertConditionValue(FieldConfig field, JsonElement? raw, string filterKey, bool isRangeEnd = false)
    {
        if (!raw.HasValue || raw.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        if (!LowCodeRuntimeValidator.TryConvertFieldValue(field, raw.Value, out var converted, out var errMsg))
            throw CreateFilterValidationException(filterKey, errMsg ?? $"「{field.Label}」查询条件值格式无效");

        if (isRangeEnd
            && field.DataType == "datetime"
            && converted is DateTime dt
            && raw.Value.ValueKind == JsonValueKind.String
            && raw.Value.GetString()?.Trim().Length <= 10)
        {
            return DateTime.SpecifyKind(dt.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
        }

        return converted;
    }

    private static ValidationException CreateFilterValidationException(string filterKey, string message)
        => new([new ValidationFailure(filterKey, message)]);

    public static string CastToTextExpr(ISqlSugarClient db, string quotedCol) => db.CurrentConnectionConfig.DbType switch
    {
        SqlSugar.DbType.MySql => $"CAST({quotedCol} AS CHAR)",
        SqlSugar.DbType.SqlServer => $"CAST({quotedCol} AS NVARCHAR(MAX))",
        _ => $"CAST({quotedCol} AS TEXT)"
    };

    public static string EscapeLike(string input)
        => input.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static string? ExtractScalarString(JsonElement? el)
    {
        if (!el.HasValue)
            return null;

        return el.Value.ValueKind switch
        {
            JsonValueKind.String => el.Value.GetString(),
            JsonValueKind.Number => el.Value.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    public static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
