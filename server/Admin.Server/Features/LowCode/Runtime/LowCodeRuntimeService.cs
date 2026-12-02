using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.LowCode.Transitions;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码通用页面运行时服务接口（元信息、分页查询、详情、主从增改删、审核流转与统一操作执行）。
/// </summary>
public interface ILowCodeRuntimeService
{
    Task<RuntimePageMetaDto> GetMetaAsync(string code, CancellationToken ct = default);

    Task<RuntimePageResult> GetPageAsync(
        string code,
        RuntimePageQueryRequest request,
        CancellationToken ct = default);

    Task<Dictionary<string, object?>> GetByIdAsync(
        string code,
        long id,
        CancellationToken ct = default);

    Task<Dictionary<string, object?>> CreateAsync(
        string code,
        JsonElement body,
        CancellationToken ct = default);

    Task<Dictionary<string, object?>> CreateWithOptionsAsync(
        string code,
        JsonElement body,
        RuntimeCreateOptions options,
        CancellationToken ct = default);

    Task<PipelineCommandResult> CreateWithPipelineAsync(
        string code,
        JsonElement body,
        RuntimeCreateOptions options,
        CancellationToken ct = default);

    Task<Dictionary<string, object?>> UpdateAsync(
        string code,
        long id,
        JsonElement body,
        CancellationToken ct = default);

    Task<PipelineCommandResult> UpdateWithPipelineAsync(
        string code,
        long id,
        JsonElement body,
        string? idempotencyKey = null,
        string? bizDedupKey = null,
        IReadOnlyList<string>? acknowledgedWarnings = null,
        CancellationToken ct = default);

    Task DeleteAsync(
        string code,
        RuntimeBatchDeleteRequest request,
        CancellationToken ct = default);

    Task<PipelineCommandResult> DeleteWithPipelineAsync(
        string code,
        RuntimeBatchDeleteRequest request,
        string? idempotencyKey = null,
        string? bizDedupKey = null,
        IReadOnlyList<string>? acknowledgedWarnings = null,
        CancellationToken ct = default);

    Task ChangeStatusAsync(
        string code,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default);

    Task<PipelineCommandResult> ChangeStatusWithPipelineAsync(
        string code,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default);

    Task<PipelineCommandResult> ExecuteSingleActionAsync(
        string code,
        long id,
        string actionCode,
        RuntimeActionExecuteRequest request,
        CancellationToken ct = default);

    Task<object?> ExecuteCustomActionAsync(
        string code,
        string action,
        RuntimeCustomActionRequest request,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, object?>> ResolveParamsAsync(
        string code,
        RuntimeResolveParamsRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// 低代码通用页面运行时服务实现。
/// 查询直接基于已发布版本与实体物理表（自动建表或系统表+扩展列），写操作与状态/动作流转统一经 13 步命令管线执行。
/// </summary>
public sealed class LowCodeRuntimeService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IPermissionProvider permissionProvider,
    IFieldPermissionProvider fieldPermissionProvider,
    LowCodeCommandPipeline commandPipeline,
    ILowCodeSummaryService? summaryService = null,
    ISystemPageSourceRegistry? systemSourceRegistry = null,
    IRuleReferenceLoader? referenceLoader = null,
    IParamResolver? paramResolver = null) : ILowCodeRuntimeService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<RuntimePageMetaDto> GetMetaAsync(string code, CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        var allPerms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        var prefix = $"lc:{page.Code}:";
        var pagePerms = allPerms
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        return new RuntimePageMetaDto
        {
            PageId = page.Id,
            Code = page.Code,
            Name = string.IsNullOrWhiteSpace(config.Basic.Name) ? page.Name : config.Basic.Name,
            Version = page.PublishedVersion,
            Config = config,
            FieldPermissions = fieldPermissions,
            Permissions = pagePerms
        };
    }

    public async Task<RuntimePageResult> GetPageAsync(
        string code,
        RuntimePageQueryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        var headerFields = config.Header?.Fields ?? [];
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(page.Code, config, systemSourceRegistry);
        var hasDocStatus = LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource);
        // no_source 投影与筛选：自定义存储在启用审核时带 no_source 系统列；
        // 系统存储（单据系统绑定）则以系统源声明的 no_source 头字段为准，二者都必须启用审核。
        var hasNoSource = LowCodeTableSchemaHelper.IsAuditEnabled(config)
            && (!headerSchema.IsSystemStorage || headerSchema.SystemFieldCodes.Contains("no_source"));

        var parameters = new List<SugarParameter>();
        var whereBuilder = new StringBuilder("\"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        parameters.Add(new SugarParameter("@sys_tenant_id", tenantId));
        LowCodeTableSchemaHelper.AppendDataScopePredicate(whereBuilder, parameters, dataScopeContext, userId);
        LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(whereBuilder, parameters, dataScopeContext, headerSchema, config);

        // 支持按 noSource 筛选（当单头启用审核且存在 no_source 列时）
        var remainingConditions = request.Conditions;
        if (hasNoSource && request.Conditions is { Count: > 0 })
        {
            remainingConditions = new List<RuntimeQueryCondition>(request.Conditions.Count);
            var nsIdx = 0;
            foreach (var cond in request.Conditions)
            {
                if (string.Equals(cond.Field, "noSource", StringComparison.OrdinalIgnoreCase) && cond.Value.HasValue)
                {
                    var isTrue = cond.Value.Value.ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.Number => cond.Value.Value.TryGetInt32(out var iv) && iv != 0,
                        JsonValueKind.String => string.Equals(cond.Value.Value.GetString()?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                                                || cond.Value.Value.GetString()?.Trim() == "1",
                        _ => false
                    };
                    var pName = $"@ns_{nsIdx++}";
                    parameters.Add(new SugarParameter(pName, isTrue ? 1 : 0));
                    whereBuilder.Append(string.Equals(cond.Op, "neq", StringComparison.OrdinalIgnoreCase)
                        ? $" AND \"no_source\" <> {pName}"
                        : $" AND \"no_source\" = {pName}");
                }
                else
                {
                    remainingConditions.Add(cond);
                }
            }
        }

        // 1. 过滤条件与关键字搜索（支持 {detailCode}.{field} EXISTS、statusFields 与 filters[i] 精确错误键）
        LowCodeTableSchemaHelper.ApplyConditionsAndKeyword(
            db,
            page.Code,
            config,
            headerSchema,
            systemSourceRegistry,
            whereBuilder,
            parameters,
            fieldPermissions,
            remainingConditions,
            request.Keyword);

        // 2. 排序
        var orderByClause = LowCodeTableSchemaHelper.BuildOrderByClause(
            request.SortBy,
            request.SortDesc,
            config,
            headerSchema,
            fieldPermissions);

        var physicalTable = QuoteIdent(headerSchema.PhysicalTable);
        var countSql = $"SELECT COUNT(1) FROM {physicalTable} WHERE {whereBuilder}";
        var total = await db.Ado.GetIntAsync(countSql, parameters.ToArray());

        if (total == 0)
        {
            return new RuntimePageResult
            {
                Items = [],
                Total = 0,
                Page = request.Page,
                PageSize = request.PageSize,
                Summary = new Dictionary<string, decimal?>(StringComparer.Ordinal)
            };
        }

        var visibleFields = headerFields
            .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{f.Code}"))
            .ToList();

        // 3. 后端全量汇总
        var summary = new Dictionary<string, decimal?>(StringComparer.Ordinal);
        var includeSummary = request.IncludeSummary ?? (config.Basic?.ShowTotalSummary ?? true);
        if (includeSummary && summaryService is not null)
        {
            var visibleSummaryFields = visibleFields
                .Where(f => !string.IsNullOrWhiteSpace(f.List?.Summary))
                .ToList();
            if (visibleSummaryFields.Count > 0)
            {
                var summaryParams = parameters
                    .Select(p => new SugarParameter(p.ParameterName, p.Value))
                    .ToList();
                var physMap = visibleSummaryFields.ToDictionary(
                    f => f.Code,
                    f => LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes),
                    StringComparer.Ordinal);
                summary = await summaryService.ComputeSummaryAsync(
                    headerSchema.PhysicalTable,
                    whereBuilder.ToString(),
                    summaryParams,
                    visibleSummaryFields,
                    ct,
                    physMap);
            }
        }

        var selectCols = new List<string>
        {
            "\"id\"",
            "\"version\"",
            "\"progress\"",
            "\"created_by\"",
            "\"created_at\"",
            "\"updated_by\"",
            "\"updated_at\""
        };
        if (hasDocStatus)
        {
            selectCols.Add("\"doc_status\"");
        }
        if (hasNoSource)
        {
            selectCols.Add("\"no_source\"");
        }

        var addedCols = new HashSet<string>(selectCols, StringComparer.Ordinal);
        foreach (var f in visibleFields)
        {
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            var quoted = QuoteIdent(physCol);
            if (addedCols.Add(quoted))
            {
                selectCols.Add(quoted);
            }
        }

        foreach (var sf in config.StatusFields ?? [])
        {
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            var quoted = QuoteIdent(physCol);
            if (addedCols.Add(quoted))
            {
                selectCols.Add(quoted);
            }
        }

        var offset = (request.Page - 1) * request.PageSize;
        var pageSql = BuildPagedSelectSql(
            selectCols,
            physicalTable,
            whereBuilder.ToString(),
            orderByClause,
            request.PageSize,
            offset,
            parameters);

        var table = await db.Ado.GetDataTableAsync(pageSql, parameters.ToArray());

        var recordIds = new List<long>(table.Rows.Count);
        var updatedByIds = new List<long>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            recordIds.Add(Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
            if (row["updated_by"] is not null and not DBNull)
            {
                var uId = Convert.ToInt64(row["updated_by"], CultureInfo.InvariantCulture);
                if (uId > 0)
                    updatedByIds.Add(uId);
            }
        }

        var userNames = await LoadUserNamesByIdsAsync(updatedByIds.Distinct().ToList(), ct);
        var heldIds = await LoadHeldRecordIdsAsync(page.Code, recordIds, tenantId, ct);

        var items = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            var rowId = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
            var createdById = row["created_by"] is null or DBNull
                ? (long?)null
                : Convert.ToInt64(row["created_by"], CultureInfo.InvariantCulture);
            var updatedById = row["updated_by"] is null or DBNull
                ? (long?)null
                : Convert.ToInt64(row["updated_by"], CultureInfo.InvariantCulture);
            var ver = row.Table.Columns.Contains("version") && row["version"] is not DBNull
                ? Convert.ToInt32(row["version"], CultureInfo.InvariantCulture)
                : 1;
            var progress = row.Table.Columns.Contains("progress") && row["progress"] is not DBNull
                ? Convert.ToInt32(row["progress"], CultureInfo.InvariantCulture)
                : 0;

            var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = rowId.ToString(CultureInfo.InvariantCulture),
                ["version"] = ver,
                ["rowVersion"] = ver,
                ["progress"] = progress,
                ["isHeld"] = heldIds.Contains(rowId),
                ["createdBy"] = createdById?.ToString(CultureInfo.InvariantCulture),
                ["createdAt"] = ConvertToUtcDateTime(row["created_at"]),
                ["updatedBy"] = updatedById?.ToString(CultureInfo.InvariantCulture),
                ["updatedByName"] = updatedById.HasValue && userNames.TryGetValue(updatedById.Value, out var uName) ? uName : null,
                ["updatedAt"] = ConvertToUtcDateTime(row["updated_at"])
            };

            if (hasDocStatus)
            {
                dict["docStatus"] = row["doc_status"] is DBNull
                    ? 0
                    : Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);
            }
            if (hasNoSource && row.Table.Columns.Contains("no_source"))
            {
                dict["noSource"] = row["no_source"] is not null and not DBNull
                    && Convert.ToInt64(row["no_source"], CultureInfo.InvariantCulture) != 0;
            }

            foreach (var f in visibleFields)
            {
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
                dict[f.Code] = row.Table.Columns.Contains(physCol) ? ReadFieldCell(row[physCol], f) : null;
            }

            foreach (var sf in config.StatusFields ?? [])
            {
                if (dict.ContainsKey(sf.Code))
                    continue;
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
                var rawVal = row.Table.Columns.Contains(physCol) ? row[physCol] : null;
                dict[sf.Code] = rawVal is null or DBNull ? sf.Initial : Convert.ToString(rawVal, CultureInfo.InvariantCulture);
            }

            items.Add(dict);
        }

        return new RuntimePageResult
        {
            Items = items,
            Total = total,
            Page = request.Page,
            PageSize = request.PageSize,
            Summary = summary
        };
    }

    public async Task<Dictionary<string, object?>> GetByIdAsync(
        string code,
        long id,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        return await LoadDetailRecordAsync(page.Code, config, id, tenantId, userId, fieldPermissions, ct);
    }

    public Task<Dictionary<string, object?>> CreateAsync(
        string code,
        JsonElement body,
        CancellationToken ct = default)
        => CreateWithOptionsAsync(code, body, new RuntimeCreateOptions(), ct);

    public async Task<Dictionary<string, object?>> CreateWithOptionsAsync(
        string code,
        JsonElement body,
        RuntimeCreateOptions options,
        CancellationToken ct = default)
    {
        var res = await CreateWithPipelineAsync(code, body, options, ct);
        return res.Data as Dictionary<string, object?>
            ?? throw new BizException("单据创建返回结果无效", 500, 500);
    }

    public Task<PipelineCommandResult> CreateWithPipelineAsync(
        string code,
        JsonElement body,
        RuntimeCreateOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return commandPipeline.ExecuteCreateAsync(code, body, options, LoadRecordAfterCommandAsync, ct);
    }

    public async Task<Dictionary<string, object?>> UpdateAsync(
        string code,
        long id,
        JsonElement body,
        CancellationToken ct = default)
    {
        var res = await UpdateWithPipelineAsync(code, id, body, ct: ct);
        return res.Data as Dictionary<string, object?>
            ?? throw new BizException("单据更新返回结果无效", 500, 500);
    }

    public Task<PipelineCommandResult> UpdateWithPipelineAsync(
        string code,
        long id,
        JsonElement body,
        string? idempotencyKey = null,
        string? bizDedupKey = null,
        IReadOnlyList<string>? acknowledgedWarnings = null,
        CancellationToken ct = default)
        => commandPipeline.ExecuteUpdateAsync(
            code, id, body, idempotencyKey, bizDedupKey, acknowledgedWarnings, LoadRecordAfterCommandAsync, ct);

    public async Task DeleteAsync(
        string code,
        RuntimeBatchDeleteRequest request,
        CancellationToken ct = default)
    {
        await DeleteWithPipelineAsync(code, request, ct: ct);
    }

    public Task<PipelineCommandResult> DeleteWithPipelineAsync(
        string code,
        RuntimeBatchDeleteRequest request,
        string? idempotencyKey = null,
        string? bizDedupKey = null,
        IReadOnlyList<string>? acknowledgedWarnings = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return commandPipeline.ExecuteDeleteAsync(code, request, idempotencyKey, bizDedupKey, acknowledgedWarnings, ct);
    }

    public async Task ChangeStatusAsync(
        string code,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default)
    {
        await ChangeStatusWithPipelineAsync(code, request, ct);
    }

    public Task<PipelineCommandResult> ChangeStatusWithPipelineAsync(
        string code,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return commandPipeline.ExecuteStatusAsync(code, request, ct);
    }

    public Task<PipelineCommandResult> ExecuteSingleActionAsync(
        string code,
        long id,
        string actionCode,
        RuntimeActionExecuteRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return commandPipeline.ExecuteSingleActionAsync(code, id, actionCode, request, ct);
    }

    public Task<object?> ExecuteCustomActionAsync(
        string code,
        string action,
        RuntimeCustomActionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return commandPipeline.ExecuteBatchActionAsync(code, action, request, ct);
    }

    public async Task<IReadOnlyDictionary<string, object?>> ResolveParamsAsync(
        string code,
        RuntimeResolveParamsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (_, config) = await LoadPublishedSnapshotAsync(code, ct);
        if (referenceLoader is null || paramResolver is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var referencedKeys = referenceLoader.ExtractReferencedParamKeys(config);
        if (referencedKeys.Count == 0)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var effectiveCategoryId = request.CategoryId;
        string? categoryTreePath = null;
        if (!effectiveCategoryId.HasValue && request.MaterialId is > 0)
        {
            var material = await db.Queryable<MdMaterial>()
                .Where(m => m.Id == request.MaterialId.Value && m.TenantId == tenantId && !m.IsDeleted)
                .Select(m => new { m.CategoryId })
                .FirstAsync(ct);
            effectiveCategoryId = material?.CategoryId;
        }

        if (effectiveCategoryId is > 0)
        {
            var category = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == effectiveCategoryId.Value && c.TenantId == tenantId && !c.IsDeleted)
                .Select(c => new { c.TreePath })
                .FirstAsync(ct);
            categoryTreePath = category?.TreePath;
        }

        var scopeContext = new ParamResolveContext(
            MaterialId: request.MaterialId,
            PartnerId: request.PartnerId,
            WarehouseId: request.WarehouseId,
            CategoryTreePath: categoryTreePath);

        var snapshot = await paramResolver.CreateSnapshotAsync(ct);
        var rawResolved = await referenceLoader.ResolveParamValuesAsync(snapshot, config, scopeContext, ct);
        var resolved = rawResolved.ToDictionary(
            kv => kv.Key,
            kv => NormalizeParamJsonValue(kv.Value),
            StringComparer.Ordinal);

        if (request.Keys is null || request.Keys.Count == 0)
            return resolved;

        var requestedSet = request.Keys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (requestedSet.Count == 0)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        return resolved
            .Where(kv => requestedSet.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    private static object? NormalizeParamJsonValue(object? value)
    {
        if (value is long l && l >= int.MinValue && l <= int.MaxValue)
            return (int)l;

        return value;
    }

    private async Task<Dictionary<string, object?>> LoadRecordAfterCommandAsync(string pageCode, long id)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        var (page, config) = await LoadPublishedSnapshotAsync(pageCode, CancellationToken.None);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, CancellationToken.None);
        return await LoadDetailRecordAsync(page.Code, config, id, tenantId, userId, fieldPermissions, CancellationToken.None);
    }

    private async Task<Dictionary<string, object?>> LoadDetailRecordAsync(
        string pageCode,
        PageConfig config,
        long id,
        long tenantId,
        long userId,
        IReadOnlyDictionary<string, string> fieldPermissions,
        CancellationToken ct)
    {
        var headerSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(pageCode, config, systemSourceRegistry);
        var rawHeader = await LoadRawHeaderRowAsync(headerSchema, config, id, tenantId, userId)
            ?? throw new BizException("单据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var createdById = rawHeader.TryGetValue("created_by", out var cb) && cb is not null and not DBNull
            ? Convert.ToInt64(cb, CultureInfo.InvariantCulture)
            : (long?)null;
        var updatedById = rawHeader.TryGetValue("updated_by", out var ub) && ub is not null and not DBNull
            ? Convert.ToInt64(ub, CultureInfo.InvariantCulture)
            : (long?)null;

        string? updatedByName = null;
        if (updatedById.HasValue && updatedById.Value > 0)
        {
            var names = await LoadUserNamesByIdsAsync([updatedById.Value], ct);
            names.TryGetValue(updatedById.Value, out updatedByName);
        }

        var activeHold = await db.Queryable<LcHold>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.PageCode == pageCode && h.RecordId == id && h.IsActive)
            .FirstAsync(ct);

        var version = LowCodeTableSchemaHelper.ReadRecordVersion(rawHeader);
        var progress = rawHeader.TryGetValue("progress", out var progObj) && progObj is not null and not DBNull
            ? Convert.ToInt32(progObj, CultureInfo.InvariantCulture)
            : 0;
        var hasDocStatus = LowCodeTableSchemaHelper.HasDocStatusColumn(config, headerSchema.SystemSource) || rawHeader.ContainsKey("doc_status");

        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = Convert.ToInt64(rawHeader["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ["version"] = version,
            ["rowVersion"] = version,
            ["progress"] = progress,
            ["isHeld"] = activeHold is not null,
            ["holdReason"] = activeHold?.Reason,
            ["createdBy"] = createdById?.ToString(CultureInfo.InvariantCulture),
            ["createdAt"] = ConvertToUtcDateTime(rawHeader.GetValueOrDefault("created_at")),
            ["updatedBy"] = updatedById?.ToString(CultureInfo.InvariantCulture),
            ["updatedByName"] = updatedByName,
            ["updatedAt"] = ConvertToUtcDateTime(rawHeader.GetValueOrDefault("updated_at"))
        };

        if (hasDocStatus)
        {
            result["docStatus"] = rawHeader.TryGetValue("doc_status", out var dsObj) && dsObj is not null and not DBNull
                ? Convert.ToInt32(dsObj, CultureInfo.InvariantCulture)
                : 0;
            if (rawHeader.ContainsKey("confirmed_by"))
            {
                result["confirmedBy"] = rawHeader["confirmed_by"] is null or DBNull
                    ? null
                    : Convert.ToInt64(rawHeader["confirmed_by"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                result["confirmedAt"] = ConvertToUtcDateTime(rawHeader.GetValueOrDefault("confirmed_at"));
            }
            if (rawHeader.ContainsKey("audited_by"))
            {
                result["auditedBy"] = rawHeader["audited_by"] is null or DBNull
                    ? null
                    : Convert.ToInt64(rawHeader["audited_by"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                result["auditedAt"] = ConvertToUtcDateTime(rawHeader.GetValueOrDefault("audited_at"));
            }
            if (rawHeader.ContainsKey("closed_by"))
            {
                result["closedBy"] = rawHeader["closed_by"] is null or DBNull
                    ? null
                    : Convert.ToInt64(rawHeader["closed_by"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                result["closedAt"] = ConvertToUtcDateTime(rawHeader.GetValueOrDefault("closed_at"));
            }
            if (rawHeader.ContainsKey("no_source"))
            {
                result["noSource"] = rawHeader["no_source"] is not null and not DBNull
                    && Convert.ToInt64(rawHeader["no_source"], CultureInfo.InvariantCulture) != 0;
            }
        }

        foreach (var field in config.Header?.Fields ?? [])
        {
            if (LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{field.Code}"))
                continue;

            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(field.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            rawHeader.TryGetValue(physCol, out var rawVal);
            result[field.Code] = ReadFieldCell(rawVal, field);
        }

        foreach (var sf in config.StatusFields ?? [])
        {
            if (result.ContainsKey(sf.Code))
                continue;
            var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(sf.Code, headerSchema.IsSystemStorage, headerSchema.SystemFieldCodes);
            rawHeader.TryGetValue(physCol, out var rawVal);
            result[sf.Code] = rawVal is null or DBNull ? sf.Initial : Convert.ToString(rawVal, CultureInfo.InvariantCulture);
        }

        foreach (var detail in config.Details ?? [])
        {
            var detailSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(pageCode, detail.Code, config, systemSourceRegistry);
            var rawDetailRows = await LoadRawDetailRowsAsync(detailSchema.PhysicalTable, id, tenantId);
            var visibleDetailFields = (detail.Fields ?? [])
                .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"details.{detail.Code}.{f.Code}"))
                .ToList();

            var detailList = new List<Dictionary<string, object?>>(rawDetailRows.Count);
            foreach (var rawRow in rawDetailRows)
            {
                var rowVer = LowCodeTableSchemaHelper.ReadRecordVersion(rawRow);
                var rowProg = rawRow.TryGetValue("progress", out var rp) && rp is not null and not DBNull
                    ? Convert.ToInt32(rp, CultureInfo.InvariantCulture)
                    : 0;
                var rowDict = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    ["headerId"] = Convert.ToInt64(rawRow["header_id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    ["sort"] = rawRow.TryGetValue("sort", out var sObj) && sObj is not null and not DBNull
                        ? Convert.ToInt32(sObj, CultureInfo.InvariantCulture)
                        : 0,
                    ["version"] = rowVer,
                    ["progress"] = rowProg
                };

                foreach (var f in visibleDetailFields)
                {
                    var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(f.Code, detailSchema.IsSystemStorage, detailSchema.SystemFieldCodes);
                    rawRow.TryGetValue(physCol, out var rawVal);
                    rowDict[f.Code] = ReadFieldCell(rawVal, f);
                }

                detailList.Add(rowDict);
            }

            result[detail.Code] = detailList;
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

    private async Task<Dictionary<string, object?>?> LoadRawHeaderRowAsync(
        ResolvedHeaderSchema headerSchema,
        PageConfig config,
        long id,
        long tenantId,
        long userId)
    {
        var parameters = new List<SugarParameter>
        {
            new("@id", id),
            new("@sys_tenant_id", tenantId)
        };
        var whereBuilder = new StringBuilder("\"id\" = @id AND \"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        LowCodeTableSchemaHelper.AppendDataScopePredicate(whereBuilder, parameters, dataScopeContext, userId);
        LowCodeTableSchemaHelper.AppendWarehouseScopePredicate(whereBuilder, parameters, dataScopeContext, headerSchema, config);

        var sql = $"SELECT * FROM {QuoteIdent(headerSchema.PhysicalTable)} WHERE {whereBuilder}";
        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        return table.Rows.Count == 0 ? null : DataRowToDictionary(table.Rows[0]);
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawDetailRowsAsync(
        string tableName,
        long headerId,
        long tenantId)
    {
        var sql =
            $"SELECT * FROM {QuoteIdent(tableName)} " +
            "WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 " +
            "ORDER BY \"sort\" ASC, \"id\" ASC";

        var table = await db.Ado.GetDataTableAsync(sql, new[]
        {
            new SugarParameter("@headerId", headerId),
            new SugarParameter("@tenantId", tenantId)
        });

        var list = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            list.Add(DataRowToDictionary(row));
        }

        return list;
    }

    private async Task<HashSet<long>> LoadHeldRecordIdsAsync(
        string pageCode,
        IReadOnlyList<long> recordIds,
        long tenantId,
        CancellationToken ct)
    {
        if (recordIds.Count == 0)
            return [];

        var heldIds = await db.Queryable<LcHold>()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && h.PageCode == pageCode && recordIds.Contains(h.RecordId) && h.IsActive)
            .Select(h => h.RecordId)
            .Distinct()
            .ToListAsync(ct);

        return new HashSet<long>(heldIds);
    }

    private async Task<Dictionary<long, string>> LoadUserNamesByIdsAsync(
        IReadOnlyList<long> userIds,
        CancellationToken ct)
    {
        if (userIds.Count == 0)
            return new Dictionary<long, string>();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var users = await db.Queryable<SysUser>()
                .Where(u => userIds.Contains(u.Id) && !u.IsDeleted)
                .Select(u => new { u.Id, u.Name })
                .ToListAsync(ct);

            return users.ToDictionary(u => u.Id, u => u.Name);
        }
    }

    private string BuildPagedSelectSql(
        IReadOnlyList<string> selectCols,
        string physicalTable,
        string whereClause,
        string orderByClause,
        int limit,
        int offset,
        List<SugarParameter> parameters)
    {
        var cols = string.Join(", ", selectCols);
        parameters.Add(new SugarParameter("@limit", limit));
        parameters.Add(new SugarParameter("@offset", offset));

        if (db.CurrentConnectionConfig.DbType == SqlSugar.DbType.SqlServer)
        {
            return $"SELECT {cols} FROM {physicalTable} WHERE {whereClause} ORDER BY {orderByClause} OFFSET @offset ROWS FETCH NEXT @limit ROWS ONLY";
        }

        return $"SELECT {cols} FROM {physicalTable} WHERE {whereClause} ORDER BY {orderByClause} LIMIT @limit OFFSET @offset";
    }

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
