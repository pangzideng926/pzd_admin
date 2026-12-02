using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Dicts.Entities;
using MiniExcelLibs;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码运行时导出（CSV / Excel）、打印数据组装与列表汇总服务接口。
/// </summary>
public interface ILowCodeExportPrintService
{
    Task<(byte[] Content, string FileName)> ExportCsvAsync(
        string code,
        RuntimeExportRequest request,
        CancellationToken ct = default);

    Task<(byte[] Content, string FileName, string ContentType)> ExportAsync(
        string code,
        RuntimeExportRequest request,
        CancellationToken ct = default);

    Task<List<Dictionary<string, object?>>> GetPrintDataAsync(
        string code,
        RuntimePrintDataRequest request,
        CancellationToken ct = default);

    Task<Dictionary<string, decimal?>> GetSummaryAsync(
        string code,
        RuntimeSummaryRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// 低代码运行时导出 CSV、打印数据组装与列表汇总服务实现。
/// 严格执行租户隔离、DataScope 数据权限与字段级 Hidden 裁剪。
/// </summary>
public sealed class LowCodeExportPrintService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IPermissionProvider permissionProvider,
    IFieldPermissionProvider fieldPermissionProvider,
    LowCodeSummaryCalculator summaryCalculator,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ILowCodeExportPrintService
{
    private const int MaxExportRows = 10_000;
    private const int MaxPrintBatchSize = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<(byte[] Content, string FileName)> ExportCsvAsync(
        string code,
        RuntimeExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (content, fileName, _) = await ExportCoreAsync(code, request, isExcel: false, ct);
        return (content, fileName);
    }

    public async Task<(byte[] Content, string FileName, string ContentType)> ExportAsync(
        string code,
        RuntimeExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var format = request.Format?.Trim();
        var isExcel = format?.ToLowerInvariant() switch
        {
            null or "" or "csv" => false,
            "xlsx" => true,
            _ => throw new BizException($"不支持的导出格式 '{request.Format}'，仅支持 csv 或 xlsx")
        };

        return await ExportCoreAsync(code, request, isExcel, ct);
    }

    private async Task<(byte[] Content, string FileName, string ContentType)> ExportCoreAsync(
        string code,
        RuntimeExportRequest request,
        bool isExcel,
        CancellationToken ct)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, "export", userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(page.Code, config, systemSourceRegistry);

        var headerFields = config.Header?.Fields ?? [];
        var visibleFields = headerFields
            .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{f.Code}"))
            .ToList();
        var hasAudit = isExcel && LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource);

        var parameters = new List<SugarParameter>();
        var whereBuilder = BuildBaseWhereClause(tenantId, userId, parameters, headerSchema, config);
        var skipQuery = false;

        if (request.Ids is { Count: > 0 })
        {
            var distinctIds = request.Ids.Where(id => id > 0).Distinct().ToList();
            if (distinctIds.Count == 0)
            {
                skipQuery = true;
            }
            else
            {
                var idPlaceholders = new List<string>(distinctIds.Count);
                for (var i = 0; i < distinctIds.Count; i++)
                {
                    var pName = $"@exp_id_{i}";
                    idPlaceholders.Add(pName);
                    parameters.Add(new SugarParameter(pName, distinctIds[i]));
                }
                whereBuilder.Append($" AND \"id\" IN ({string.Join(", ", idPlaceholders)})");
            }
        }

        var rows = new List<Dictionary<string, object?>>();
        if (!skipQuery)
        {
            LowCodeTableSchemaHelper.ApplyConditionsAndKeyword(
                db,
                page.Code,
                config,
                headerSchema,
                systemSourceRegistry,
                whereBuilder,
                parameters,
                fieldPermissions,
                request.Conditions,
                request.Keyword);
            var orderByClause = LowCodeTableSchemaHelper.BuildOrderByClause(
                request.SortBy,
                request.SortDesc,
                config,
                headerSchema,
                fieldPermissions);

            var physicalTable = QuoteIdent(headerSchema.PhysicalTable);
            var selectCols = visibleFields
                .Select(f => QuoteIdent(LowCodeTableSchemaHelper.GetPhysicalColumnName(
                    f.Code,
                    headerSchema.IsSystemStorage,
                    headerSchema.SystemFieldCodes)))
                .ToList();
            if (hasAudit)
            {
                selectCols.Add("\"doc_status\"");
            }

            if (selectCols.Count > 0)
            {
                var sql = BuildPagedSelectSql(
                    selectCols,
                    physicalTable,
                    whereBuilder.ToString(),
                    orderByClause,
                    MaxExportRows,
                    0,
                    parameters);

                var dataTable = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
                foreach (DataRow row in dataTable.Rows)
                {
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var f in visibleFields)
                    {
                        var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(
                            f.Code,
                            headerSchema.IsSystemStorage,
                            headerSchema.SystemFieldCodes);
                        dict[f.Code] = ReadFieldCell(row[physCol], f);
                    }

                    if (hasAudit)
                    {
                        dict["__doc_status"] = row["doc_status"] is null or DBNull
                            ? 0
                            : Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);
                    }

                    rows.Add(dict);
                }
            }
        }

        if (!isExcel)
        {
            var csvBytes = BuildCsvBytes(visibleFields, rows);
            return (csvBytes, BuildExportFileName(page.Code, "csv"), "text/csv; charset=utf-8");
        }

        var dictLabels = await LoadDictLabelMapsAsync(visibleFields, tenantId, ct);
        var xlsxBytes = BuildExcelBytes(visibleFields, rows, hasAudit, dictLabels);
        return (
            xlsxBytes,
            BuildExportFileName(page.Code, "xlsx"),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    public async Task<List<Dictionary<string, object?>>> GetPrintDataAsync(
        string code,
        RuntimePrintDataRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Other, userId, tenantId, ct);

        var distinctIds = (request.Ids ?? []).Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
            throw new BizException("请选择要打印的记录");

        if (distinctIds.Count > MaxPrintBatchSize)
            throw new BizException($"单次打印最多支持 {MaxPrintBatchSize} 条记录");

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(page.Code, config, systemSourceRegistry);

        var rawHeaders = await LoadRawHeadersByIdsAsync(headerSchema, config, distinctIds, tenantId, userId);
        if (rawHeaders.Count == 0)
            return [];

        var headerById = rawHeaders.ToDictionary(
            r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture),
            r => r);

        var accessibleIds = distinctIds.Where(headerById.ContainsKey).ToList();
        var visibleHeaderFields = (config.Header?.Fields ?? [])
            .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{f.Code}"))
            .ToList();
        var hasAudit = LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource);

        // 批量加载所有明细表并按 header_id 分组，剔除 Hidden 明细字段
        var detailsByNameAndHeader = new Dictionary<string, Dictionary<long, List<Dictionary<string, object?>>>>(StringComparer.Ordinal);
        foreach (var detail in config.Details ?? [])
        {
            var detailSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(page.Code, detail.Code, config, systemSourceRegistry);
            var rawDetailRows = await LoadRawDetailRowsByHeaderIdsAsync(detailSchema.PhysicalTable, accessibleIds, tenantId);
            var visibleDetailFields = (detail.Fields ?? [])
                .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"details.{detail.Code}.{f.Code}"))
                .ToList();

            var grouped = new Dictionary<long, List<Dictionary<string, object?>>>();
            foreach (var rawRow in rawDetailRows)
            {
                var headerId = Convert.ToInt64(rawRow["header_id"], CultureInfo.InvariantCulture);
                if (!grouped.TryGetValue(headerId, out var list))
                {
                    list = [];
                    grouped[headerId] = list;
                }

                var rowDict = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    ["headerId"] = headerId.ToString(CultureInfo.InvariantCulture),
                    ["sort"] = Convert.ToInt32(rawRow["sort"], CultureInfo.InvariantCulture)
                };

                foreach (var f in visibleDetailFields)
                {
                    var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(
                        f.Code,
                        detailSchema.IsSystemStorage,
                        detailSchema.SystemFieldCodes);
                    rawRow.TryGetValue(physCol, out var rawVal);
                    rowDict[f.Code] = ReadFieldCell(rawVal, f);
                }

                list.Add(rowDict);
            }

            detailsByNameAndHeader[detail.Code] = grouped;
        }

        var result = new List<Dictionary<string, object?>>(accessibleIds.Count);
        foreach (var id in accessibleIds)
        {
            var rawHeader = headerById[id];
            var version = LowCodeTableSchemaHelper.ReadRecordVersion(rawHeader);
            var item = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = id.ToString(CultureInfo.InvariantCulture),
                ["version"] = version,
                ["rowVersion"] = version,
                ["createdAt"] = ConvertToUtcDateTime(rawHeader["created_at"]),
                ["updatedAt"] = ConvertToUtcDateTime(rawHeader["updated_at"])
            };

            if (hasAudit)
            {
                item["docStatus"] = rawHeader.TryGetValue("doc_status", out var ds) && ds is not null and not DBNull
                    ? Convert.ToInt32(ds, CultureInfo.InvariantCulture)
                    : 0;
                item["confirmedBy"] = rawHeader.TryGetValue("confirmed_by", out var cb) && cb is not null and not DBNull
                    ? Convert.ToInt64(cb, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
                    : null;
                item["confirmedAt"] = rawHeader.TryGetValue("confirmed_at", out var ca) ? ConvertToUtcDateTime(ca) : null;
                item["auditedBy"] = rawHeader.TryGetValue("audited_by", out var ab) && ab is not null and not DBNull
                    ? Convert.ToInt64(ab, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
                    : null;
                item["auditedAt"] = rawHeader.TryGetValue("audited_at", out var aa) ? ConvertToUtcDateTime(aa) : null;
            }

            foreach (var f in visibleHeaderFields)
            {
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(
                    f.Code,
                    headerSchema.IsSystemStorage,
                    headerSchema.SystemFieldCodes);
                rawHeader.TryGetValue(physCol, out var rawVal);
                item[f.Code] = ReadFieldCell(rawVal, f);
            }

            foreach (var detail in config.Details ?? [])
            {
                var grouped = detailsByNameAndHeader[detail.Code];
                item[detail.Code] = grouped.TryGetValue(id, out var rows) ? rows : new List<Dictionary<string, object?>>();
            }

            result.Add(item);
        }

        return result;
    }

    public async Task<Dictionary<string, decimal?>> GetSummaryAsync(
        string code,
        RuntimeSummaryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(page.Code, config, systemSourceRegistry);

        var headerFields = config.Header?.Fields ?? [];

        var parameters = new List<SugarParameter>();
        var whereBuilder = BuildBaseWhereClause(tenantId, userId, parameters, headerSchema, config);
        LowCodeTableSchemaHelper.ApplyConditionsAndKeyword(
            db,
            page.Code,
            config,
            headerSchema,
            systemSourceRegistry,
            whereBuilder,
            parameters,
            fieldPermissions,
            request.Conditions,
            request.Keyword);

        var visibleSummaryFields = headerFields
            .Where(f => !string.IsNullOrWhiteSpace(f.List?.Summary)
                        && !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{f.Code}"))
            .ToList();

        if (!headerSchema.IsSystemStorage)
        {
            return await summaryCalculator.ComputeSummaryAsync(
                QuoteIdent(headerSchema.PhysicalTable),
                whereBuilder.ToString(),
                parameters,
                visibleSummaryFields,
                ct);
        }

        var mappedFields = visibleSummaryFields
            .Select(f => new FieldConfig
            {
                Code = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, true, headerSchema.SystemFieldCodes),
                Label = f.Label,
                DataType = f.DataType,
                List = f.List
            })
            .ToList();

        var rawSummary = await summaryCalculator.ComputeSummaryAsync(
            QuoteIdent(headerSchema.PhysicalTable),
            whereBuilder.ToString(),
            parameters,
            mappedFields,
            ct);

        var result = new Dictionary<string, decimal?>(StringComparer.Ordinal);
        for (var i = 0; i < visibleSummaryFields.Count; i++)
        {
            var origCode = visibleSummaryFields[i].Code;
            var physCode = mappedFields[i].Code;
            result[origCode] = rawSummary.GetValueOrDefault(physCode);
        }

        return result;
    }

    private (long UserId, long TenantId) RequireAuthenticatedContext()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        return (currentUser.UserId.Value, tenantId);
    }

    private async Task EnsurePermissionAsync(
        string code,
        string action,
        long userId,
        long tenantId,
        CancellationToken ct)
    {
        await Admin.Server.Features.System.Tenants.MesFeatureGuard.EnsurePageAllowedForTenantAsync(db, tenantId, code, ct);

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        if (!perms.Contains($"lc:{code}:{action}"))
        {
            throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private async Task<(LcPage Page, PageConfig Config)> LoadPublishedSnapshotAsync(string code, CancellationToken ct)
    {
        if (!PageConfigValidator.IsValidCode(code))
        {
            throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Code == code && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var version = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码页面 '{code}' 的已发布快照不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var config = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions)
            ?? throw new BizException($"低代码页面 '{code}' 的已发布快照配置无效");

        return (page, config);
    }

    private StringBuilder BuildBaseWhereClause(
        long tenantId,
        long userId,
        List<SugarParameter> parameters,
        ResolvedHeaderSchema headerSchema,
        PageConfig config)
    {
        var whereBuilder = new StringBuilder();
        whereBuilder.Append("\"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        parameters.Add(new SugarParameter("@sys_tenant_id", tenantId));
        AppendDataScopePredicate(whereBuilder, parameters, userId);
        LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(whereBuilder, parameters, dataScopeContext, headerSchema, config);
        return whereBuilder;
    }

    private void AppendDataScopePredicate(
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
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

    private async Task<List<Dictionary<string, object?>>> LoadRawHeadersByIdsAsync(
        ResolvedHeaderSchema headerSchema,
        PageConfig config,
        IReadOnlyList<long> ids,
        long tenantId,
        long userId)
    {
        var parameters = new List<SugarParameter> { new("@sys_tenant_id", tenantId) };
        var idPlaceholders = new List<string>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var p = $"@id_{i}";
            idPlaceholders.Add(p);
            parameters.Add(new SugarParameter(p, ids[i]));
        }

        var whereBuilder = new StringBuilder(
            $"\"id\" IN ({string.Join(", ", idPlaceholders)}) AND \"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        AppendDataScopePredicate(whereBuilder, parameters, userId);
        LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(whereBuilder, parameters, dataScopeContext, headerSchema, config);

        var sql = $"SELECT * FROM {QuoteIdent(headerSchema.PhysicalTable)} WHERE {whereBuilder}";
        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        return table.Rows.Cast<DataRow>().Select(DataRowToDictionary).ToList();
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawDetailRowsByHeaderIdsAsync(
        string physicalDetailTable,
        IReadOnlyList<long> headerIds,
        long tenantId)
    {
        var parameters = new List<SugarParameter> { new("@tenantId", tenantId) };
        var idPlaceholders = new List<string>(headerIds.Count);
        for (var i = 0; i < headerIds.Count; i++)
        {
            var p = $"@hid_{i}";
            idPlaceholders.Add(p);
            parameters.Add(new SugarParameter(p, headerIds[i]));
        }

        var sql =
            $"SELECT * FROM {QuoteIdent(physicalDetailTable)} " +
            $"WHERE \"header_id\" IN ({string.Join(", ", idPlaceholders)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 " +
            "ORDER BY \"sort\" ASC, \"id\" ASC";

        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        return table.Rows.Cast<DataRow>().Select(DataRowToDictionary).ToList();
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

    private static byte[] BuildCsvBytes(
        IReadOnlyList<FieldConfig> visibleFields,
        IReadOnlyList<Dictionary<string, object?>> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', visibleFields.Select(f => EscapeCsvField(f.Label))));

        foreach (var row in rows)
        {
            var cells = visibleFields.Select(f =>
            {
                row.TryGetValue(f.Code, out var val);
                return EscapeCsvField(FormatCsvCell(val));
            });
            sb.AppendLine(string.Join(',', cells));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    private static string? FormatCsvCell(object? value) => value switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IReadOnlyCollection<string> list => string.Join(';', list),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    private static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.Contains(',', StringComparison.Ordinal)
                          || value.Contains('"', StringComparison.Ordinal)
                          || value.Contains('\r', StringComparison.Ordinal)
                          || value.Contains('\n', StringComparison.Ordinal);

        return needsQuotes
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }

    private static string BuildExportFileName(string pageCode, string ext)
        => $"{pageCode}-{DateTime.UtcNow:yyyyMMddHHmmss}.{ext}";

    private async Task<Dictionary<string, Dictionary<string, string>>> LoadDictLabelMapsAsync(
        IReadOnlyList<FieldConfig> visibleFields,
        long tenantId,
        CancellationToken ct)
    {
        var dictCodes = visibleFields
            .Where(f => string.Equals(ResolveSourceType(f.Source), "dict", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(f.Source?.DictCode))
            .Select(f => f.Source!.DictCode!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (dictCodes.Count == 0)
            return result;

        var types = await db.Queryable<SysDictType>()
            .Where(t => t.TenantId == tenantId && dictCodes.Contains(t.Code) && t.Status == 1)
            .ToListAsync(ct);

        if (types.Count == 0)
            return result;

        var typeIds = types.Select(t => t.Id).ToList();
        var items = await db.Queryable<SysDictData>()
            .Where(d => d.TenantId == tenantId && typeIds.Contains(d.DictTypeId) && d.Status == 1)
            .OrderBy(d => d.Sort)
            .ToListAsync(ct);

        var itemsByType = items.GroupBy(d => d.DictTypeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var dictType in types)
        {
            var labelMap = new Dictionary<string, string>(StringComparer.Ordinal);
            if (itemsByType.TryGetValue(dictType.Id, out var dictItems))
            {
                foreach (var item in dictItems)
                {
                    labelMap.TryAdd(item.Value, item.Label);
                }
            }
            result[dictType.Code] = labelMap;
        }

        return result;
    }

    private static byte[] BuildExcelBytes(
        IReadOnlyList<FieldConfig> visibleFields,
        IReadOnlyList<Dictionary<string, object?>> rows,
        bool hasAudit,
        IReadOnlyDictionary<string, Dictionary<string, string>> dictLabels)
    {
        using var exportTable = new DataTable();

        var labelCounts = visibleFields
            .GroupBy(f => f.Label, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var fieldValueMaps = new Dictionary<string, Dictionary<string, string>?>(StringComparer.Ordinal);
        var columnNames = new List<string>(visibleFields.Count);

        foreach (var field in visibleFields)
        {
            var valueMap = BuildFieldLabelMap(field, dictLabels);
            fieldValueMaps[field.Code] = valueMap;

            var colName = labelCounts[field.Label] > 1
                          || (hasAudit && string.Equals(field.Label, "单据状态", StringComparison.Ordinal))
                          || exportTable.Columns.Contains(field.Label)
                ? $"{field.Label} ({field.Code})"
                : field.Label;

            var colType = ResolveExcelColumnType(field, valueMap is not null);
            var col = new DataColumn(colName, colType) { AllowDBNull = true };
            exportTable.Columns.Add(col);
            columnNames.Add(colName);
        }

        const string docStatusColumn = "单据状态";
        if (hasAudit)
        {
            exportTable.Columns.Add(new DataColumn(docStatusColumn, typeof(string)) { AllowDBNull = true });
        }

        if (exportTable.Columns.Count == 0)
        {
            exportTable.Columns.Add(new DataColumn("提示", typeof(string)) { AllowDBNull = true });
        }

        foreach (var row in rows)
        {
            var dataRow = exportTable.NewRow();
            for (var i = 0; i < visibleFields.Count; i++)
            {
                var field = visibleFields[i];
                var colName = columnNames[i];
                row.TryGetValue(field.Code, out var val);
                dataRow[colName] = FormatExcelCell(val, field, fieldValueMaps[field.Code]);
            }

            if (hasAudit)
            {
                var status = row.TryGetValue("__doc_status", out var rawStatus) && rawStatus is int s ? s : 0;
                dataRow[docStatusColumn] = status switch
                {
                    0 => "待确认",
                    1 => "已确认",
                    2 => "已审核",
                    3 => "已关闭",
                    _ => status.ToString(CultureInfo.InvariantCulture)
                };
            }

            exportTable.Rows.Add(dataRow);
        }

        using var ms = new MemoryStream();
        MiniExcel.SaveAs(ms, exportTable);
        return ms.ToArray();
    }

    private static Type ResolveExcelColumnType(FieldConfig field, bool hasLabelMap)
    {
        if (hasLabelMap || field.Control == "multiSelect")
            return typeof(string);

        return field.DataType switch
        {
            "int" => typeof(int),
            "decimal" => typeof(decimal),
            _ => typeof(string)
        };
    }

    private static Dictionary<string, string>? BuildFieldLabelMap(
        FieldConfig field,
        IReadOnlyDictionary<string, Dictionary<string, string>> dictLabels)
    {
        var sourceType = ResolveSourceType(field.Source);
        if (sourceType == "dict" && !string.IsNullOrWhiteSpace(field.Source?.DictCode))
        {
            return dictLabels.TryGetValue(field.Source.DictCode.Trim(), out var map) ? map : null;
        }

        if (sourceType == "options" && field.Source?.Options is { Count: > 0 })
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var opt in field.Source.Options)
            {
                var valStr = ExtractJsonScalarAsString(opt.Value);
                if (valStr is not null)
                {
                    map.TryAdd(valStr, opt.Label);
                }
            }
            return map;
        }

        return null;
    }

    private static object FormatExcelCell(
        object? value,
        FieldConfig field,
        IReadOnlyDictionary<string, string>? labelMap)
    {
        if (value is null)
            return DBNull.Value;

        if (field.Control == "multiSelect")
        {
            if (value is IReadOnlyCollection<string> list)
            {
                var labels = list.Select(v => labelMap is not null && labelMap.TryGetValue(v, out var lbl) ? lbl : v);
                return string.Join(';', labels);
            }

            var rawStr = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            return labelMap is not null && labelMap.TryGetValue(rawStr, out var singleLbl) ? singleLbl : rawStr;
        }

        if (labelMap is not null)
        {
            var strVal = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            return labelMap.TryGetValue(strVal, out var label) ? label : strVal;
        }

        return field.DataType switch
        {
            "bool" => value is bool b ? (b ? "是" : "否") : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            "date" => value is DateTime dt ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            "datetime" => value is DateTime dt ? dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
            "int" => value is int i ? i : Convert.ToInt32(value, CultureInfo.InvariantCulture),
            "decimal" => value is decimal d ? d : Convert.ToDecimal(value, CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
        };
    }

    private static string? ResolveSourceType(DataSourceRef? source)
    {
        if (source is null)
            return null;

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

    private static string? ExtractJsonScalarAsString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.ToString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static Dictionary<string, object?> DataRowToDictionary(DataRow row)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DataColumn col in row.Table.Columns)
        {
            var val = row[col];
            dict[col.ColumnName] = val is DBNull ? null : val;
        }
        return dict;
    }

    private static object? ReadFieldCell(object? rawCell, FieldConfig field)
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

    private static DateTime? ConvertToUtcDateTime(object? rawCell)
    {
        if (rawCell is null or DBNull)
            return null;

        if (rawCell is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);

        var str = Convert.ToString(rawCell, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(str))
            return null;

        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);

        return null;
    }

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
