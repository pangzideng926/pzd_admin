using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码通用页面运行时服务接口（元信息、分页查询、详情、主从增改删、审核流转与自定义操作）。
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

    Task<Dictionary<string, object?>> UpdateAsync(
        string code,
        long id,
        JsonElement body,
        CancellationToken ct = default);

    Task DeleteAsync(
        string code,
        RuntimeBatchDeleteRequest request,
        CancellationToken ct = default);

    Task ChangeStatusAsync(
        string code,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default);

    Task<object?> ExecuteCustomActionAsync(
        string code,
        string action,
        RuntimeCustomActionRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// 低代码通用页面运行时服务实现。
/// 严格从 <c>lc_page</c>（Published）与 <c>lc_page_version</c> 快照加载配置，草稿变更不影响运行时。
/// </summary>
public sealed class LowCodeRuntimeService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IPermissionProvider permissionProvider,
    IFieldPermissionProvider fieldPermissionProvider,
    ILowCodeSerialGenerator serialGenerator,
    IBackgroundLogQueue logQueue,
    ILowCodeRuleEngine ruleEngine,
    IPageExtensibilityRegistry extensibilityRegistry,
    ILowCodeSummaryService? summaryService = null,
    ILowCodeChangeLogRecorder? changeLogRecorder = null) : ILowCodeRuntimeService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> SupportedOperators = new(StringComparer.Ordinal)
    {
        "contains", "eq", "neq", "gt", "lt", "between", "isEmpty"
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
        var fieldsByCode = headerFields.ToDictionary(f => f.Code, StringComparer.Ordinal);
        var hasAudit = IsAuditEnabled(config);

        var parameters = new List<SugarParameter>();
        var whereBuilder = new StringBuilder();
        whereBuilder.Append("\"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        parameters.Add(new SugarParameter("@sys_tenant_id", tenantId));
        AppendDataScopePredicate(whereBuilder, parameters, userId);

        // 1. 校验并构建结构化查询条件（支持业务可过滤字段及系统字段 createdAt / docStatus）
        var paramIndex = 0;
        foreach (var cond in request.Conditions ?? [])
        {
            if (string.IsNullOrWhiteSpace(cond.Field))
            {
                throw new BizException($"查询字段 '{cond.Field}' 不存在或不允许过滤", 400, 400);
            }

            if (string.IsNullOrWhiteSpace(cond.Op) || !SupportedOperators.Contains(cond.Op))
            {
                throw new BizException($"不支持的查询操作符 '{cond.Op}'", 400, 400);
            }

            if (string.Equals(cond.Field, "createdAt", StringComparison.Ordinal))
            {
                var sysCreatedAt = new FieldConfig
                {
                    Code = "created_at",
                    Label = "创建时间",
                    DataType = "datetime"
                };
                AppendConditionClause(whereBuilder, parameters, sysCreatedAt, cond, ref paramIndex);
                continue;
            }

            if (string.Equals(cond.Field, "docStatus", StringComparison.Ordinal) && hasAudit)
            {
                var sysDocStatus = new FieldConfig
                {
                    Code = "doc_status",
                    Label = "单据状态",
                    DataType = "int"
                };
                AppendConditionClause(whereBuilder, parameters, sysDocStatus, cond, ref paramIndex);
                continue;
            }

            if (!fieldsByCode.TryGetValue(cond.Field, out var fieldConfig))
            {
                throw new BizException($"查询字段 '{cond.Field}' 不存在或不允许过滤", 400, 400);
            }

            var isFilterable = fieldConfig.List?.QuickFilter == true
                || fieldConfig.List?.Condition == true
                || fieldConfig.List?.ColumnFilter == true;
            if (!isFilterable || LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{fieldConfig.Code}"))
            {
                throw new BizException($"字段 '{cond.Field}' 未配置为可过滤字段或当前无权查看", 400, 400);
            }

            AppendConditionClause(whereBuilder, parameters, fieldConfig, cond, ref paramIndex);
        }

        // 2. 快速关键字搜索（作用于可快速过滤的非 Hidden 字段；若无 quickFilter 则回退到非 Hidden 文本字段）
        var keyword = request.Keyword?.Trim();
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
                var kwClauses = searchableFields
                    .Select(f => $"{CastToTextExpr(QuoteIdent(f.Code))} LIKE @kw ESCAPE '\\'");
                whereBuilder.Append($" AND ({string.Join(" OR ", kwClauses)})");
            }
        }

        // 3. 校验并构建排序子句（仅允许空/id/createdAt/updatedAt 或 list.sortable == true 且非 Hidden 的字段）
        var orderByClause = BuildOrderByClause(request.SortBy, request.SortDesc, fieldsByCode, fieldPermissions);

        var physicalTable = QuoteIdent($"lc_{page.Code}");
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

        // 在追加分页参数前计算可见列全量汇总（关闭全部合计时跳过后端聚合 SQL）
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
                summary = await summaryService.ComputeSummaryAsync(
                    $"lc_{page.Code}",
                    whereBuilder.ToString(),
                    summaryParams,
                    visibleSummaryFields,
                    ct);
            }
        }

        var selectCols = new List<string>
        {
            "\"id\"",
            "\"row_version\"",
            "\"created_by\"",
            "\"created_at\"",
            "\"updated_by\"",
            "\"updated_at\""
        };
        if (hasAudit)
        {
            selectCols.Add("\"doc_status\"");
        }
        foreach (var f in visibleFields)
        {
            selectCols.Add(QuoteIdent(f.Code));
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

        // 批量解析 updatedByName
        var updatedByIds = table.Rows.Cast<DataRow>()
            .Where(r => r["updated_by"] is not null and not DBNull)
            .Select(r => Convert.ToInt64(r["updated_by"], CultureInfo.InvariantCulture))
            .Where(id => id > 0)
            .Distinct()
            .ToList();
        var userNames = await LoadUserNamesByIdsAsync(updatedByIds, ct);

        var items = new List<Dictionary<string, object?>>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            var createdById = row["created_by"] is null or DBNull
                ? (long?)null
                : Convert.ToInt64(row["created_by"], CultureInfo.InvariantCulture);
            var updatedById = row["updated_by"] is null or DBNull
                ? (long?)null
                : Convert.ToInt64(row["updated_by"], CultureInfo.InvariantCulture);

            var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                ["rowVersion"] = Convert.ToInt32(row["row_version"], CultureInfo.InvariantCulture),
                ["createdBy"] = createdById?.ToString(CultureInfo.InvariantCulture),
                ["createdAt"] = ConvertToUtcDateTime(row["created_at"]),
                ["updatedBy"] = updatedById?.ToString(CultureInfo.InvariantCulture),
                ["updatedByName"] = updatedById.HasValue && userNames.TryGetValue(updatedById.Value, out var uName) ? uName : null,
                ["updatedAt"] = ConvertToUtcDateTime(row["updated_at"])
            };

            if (hasAudit)
            {
                dict["docStatus"] = row["doc_status"] is DBNull
                    ? 0
                    : Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);
            }

            foreach (var f in visibleFields)
            {
                dict[f.Code] = ReadFieldCell(row[f.Code], f);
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

        return await LoadDetailRecordAsync(page.Code, config, id, tenantId, userId, fieldPermissions);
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
        ArgumentNullException.ThrowIfNull(options);
        var (userId, tenantId) = RequireAuthenticatedContext();
        if (!options.SkipPermissionCheck)
        {
            await EnsurePermissionAsync(code, PermissionActions.Create, userId, tenantId, ct);
        }

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        var validator = new LowCodeRuntimeValidator(db, currentUser, ruleEngine);
        var payload = await validator.ValidateAndNormalizeAsync(
            config,
            body,
            isUpdate: false,
            tenantId: tenantId,
            existingHeaderId: null,
            existingHeaderValues: null,
            existingDetailsByTable: null,
            fieldPermissions: fieldPermissions,
            ct: ct);

        var now = DateTime.UtcNow;
        var orgId = currentUser.OrgId ?? 0;
        var headerId = SnowFlakeSingle.Instance.NextId();
        var hasAudit = IsAuditEnabled(config);
        var pendingDiffLogs = new List<DiffLogEntry>();
        var handlers = extensibilityRegistry.GetHandlers(page.Code);
        var batchId = string.IsNullOrWhiteSpace(options.BatchId) ? Guid.NewGuid().ToString("N") : options.BatchId.Trim();
        var actionName = string.IsNullOrWhiteSpace(options.ActionName) ? "新增" : options.ActionName.Trim();

        async Task ExecuteCreateCoreAsync()
        {
            // 1. 生成单头与明细自动流水号
            var headerFields = config.Header?.Fields ?? [];
            foreach (var field in headerFields)
            {
                if (payload.PendingHeaderSerialFields.Contains(field.Code))
                {
                    var template = ExtractSerialTemplate(field);
                    payload.HeaderValues[field.Code] = await serialGenerator.NextAsync(
                        tenantId,
                        page.Code,
                        field.Code,
                        template,
                        userId,
                        ct);
                }
            }

            foreach (var detail in config.Details ?? [])
            {
                var rows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
                foreach (var row in rows)
                {
                    foreach (var field in detail.Fields ?? [])
                    {
                        if (row.PendingSerialFields.Contains(field.Code))
                        {
                            var template = ExtractSerialTemplate(field);
                            row.Values[field.Code] = await serialGenerator.NextAsync(
                                tenantId,
                                $"{page.Code}_{detail.Code}",
                                field.Code,
                                template,
                                userId,
                                ct);
                        }
                    }
                }
            }

            var saveCtx = new PageSaveContext
            {
                PageCode = page.Code,
                TenantId = tenantId,
                UserId = userId,
                IsUpdate = false,
                HeaderId = headerId,
                Config = config,
                Db = db,
                HeaderValues = payload.HeaderValues,
                DetailRows = payload.DetailRows.ToDictionary(
                    kv => kv.Key,
                    kv => kv.Value.Select(r => r.Values).ToList(),
                    StringComparer.Ordinal)
            };

            // 2. 执行保存前处理器钩子
            foreach (var handler in handlers)
            {
                await handler.BeforeSaveAsync(saveCtx, ct);
            }

            // 3. 插入单头物理表
            var headerTableName = $"lc_{page.Code}";
            var headerColumns = BuildHeaderSystemDict(headerId, tenantId, orgId, userId, now, rowVersion: 1, hasAudit);
            foreach (var field in headerFields)
            {
                headerColumns[field.Code] = payload.HeaderValues.GetValueOrDefault(field.Code);
            }

            await ExecuteInsertAsync(headerTableName, headerColumns);
            pendingDiffLogs.Add(BuildDiffLog(
                tenantId,
                headerTableName,
                headerId.ToString(CultureInfo.InvariantCulture),
                "Insert",
                beforeDict: null,
                afterDict: headerColumns,
                now));

            // 4. 插入各明细表行
            var insertedDetails = new List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row)>();
            foreach (var detail in config.Details ?? [])
            {
                var detailTableName = $"lc_{page.Code}_{detail.Code}";
                var rows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];

                foreach (var row in rows)
                {
                    var detailId = SnowFlakeSingle.Instance.NextId();
                    var detailColumns = BuildDetailSystemDict(detailId, headerId, row.Sort, tenantId, orgId, userId, now, rowVersion: 1);
                    foreach (var field in detail.Fields ?? [])
                    {
                        detailColumns[field.Code] = row.Values.GetValueOrDefault(field.Code);
                    }

                    await ExecuteInsertAsync(detailTableName, detailColumns);
                    insertedDetails.Add((detail, detailId, row));
                    pendingDiffLogs.Add(BuildDiffLog(
                        tenantId,
                        detailTableName,
                        detailId.ToString(CultureInfo.InvariantCulture),
                        "Insert",
                        beforeDict: null,
                        afterDict: detailColumns,
                        now));
                }
            }

            // 5. 执行保存后处理器钩子（异常将回滚整个事务）
            foreach (var handler in handlers)
            {
                await handler.AfterSaveAsync(saveCtx, ct);
            }

            // 6. 同事务写入字段级变更异动记录
            if (changeLogRecorder is not null)
            {
                var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                var changeLogEntries = new List<LcChangeLog>(1 + insertedDetails.Count);

                var headerChanges = changeLogRecorder.BuildFieldChanges(
                    headerFields,
                    "header",
                    null,
                    payload.HeaderValues,
                    "Insert",
                    dictLabelMaps);

                changeLogEntries.Add(BuildChangeLogEntity(
                    page,
                    tenantId,
                    headerId,
                    batchId,
                    "header",
                    "单头",
                    null,
                    actionName,
                    "Insert",
                    headerChanges,
                    userId,
                    currentUser.Account ?? string.Empty,
                    operatorName,
                    now));

                foreach (var (detail, detailId, row) in insertedDetails)
                {
                    var detailChanges = changeLogRecorder.BuildFieldChanges(
                        detail.Fields ?? [],
                        $"details.{detail.Code}",
                        null,
                        row.Values,
                        "Insert",
                        dictLabelMaps);

                    changeLogEntries.Add(BuildChangeLogEntity(
                        page,
                        tenantId,
                        headerId,
                        batchId,
                        detail.Code,
                        string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title,
                        detailId.ToString(CultureInfo.InvariantCulture),
                        actionName,
                        "Insert",
                        detailChanges,
                        userId,
                        currentUser.Account ?? string.Empty,
                        operatorName,
                        now));
                }

                await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
            }
        }

        try
        {
            if (options.UseExistingTransaction)
            {
                await ExecuteCreateCoreAsync();
            }
            else
            {
                await DbTransactionHelper.ExecuteAsync(db, ExecuteCreateCoreAsync);
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new BizException("数据违反唯一性或非空约束，保存失败");
        }

        if (options.ExternalDiffLogs is not null)
        {
            options.ExternalDiffLogs.AddRange(pendingDiffLogs);
        }
        else if (!options.UseExistingTransaction)
        {
            EnqueueDiffLogs(pendingDiffLogs);
        }

        return await LoadDetailRecordAsync(page.Code, config, headerId, tenantId, userId, fieldPermissions);
    }

    public async Task<Dictionary<string, object?>> UpdateAsync(
        string code,
        long id,
        JsonElement body,
        CancellationToken ct = default)
    {
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Update, userId, tenantId, ct);

        if (body.ValueKind != JsonValueKind.Object)
            throw new BizException("请求体必须是 JSON 对象");

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        // 1. 加载现存单头（受租户与数据权限约束）
        var existingHeaderRow = await LoadRawHeaderRowAsync(page.Code, id, tenantId, userId)
            ?? throw new BizException("单据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        // 启用审核流程时，仅待确认 (doc_status == 0) 单据允许编辑
        if (IsAuditEnabled(config))
        {
            var docStatus = existingHeaderRow["doc_status"] is null or DBNull
                ? 0
                : Convert.ToInt32(existingHeaderRow["doc_status"], CultureInfo.InvariantCulture);
            if (docStatus != 0)
            {
                throw new BizException("当前单据已确认或已审核，禁止编辑", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
            }
        }

        var currentRowVersion = Convert.ToInt32(existingHeaderRow["row_version"], CultureInfo.InvariantCulture);
        if (!TryExtractRowVersion(body, out var requestedRowVersion))
        {
            throw new BizException("版本号 rowVersion 不能为空");
        }

        if (requestedRowVersion != currentRowVersion)
        {
            throw new BizException("数据已被他人修改，请刷新后重试", StatusCodes.Status409Conflict, StatusCodes.Status409Conflict);
        }

        var headerFields = config.Header?.Fields ?? [];
        var existingHeaderValues = ExtractTypedHeaderValues(existingHeaderRow, headerFields);

        // 2. 加载各明细表现存有效行（供对比与 ReadOnly/Hidden 保留）
        var existingDetailsByTable = new Dictionary<string, Dictionary<long, Dictionary<string, object?>>>(StringComparer.Ordinal);
        var existingDetailRawByTable = new Dictionary<string, Dictionary<long, Dictionary<string, object?>>>(StringComparer.Ordinal);

        foreach (var detail in config.Details ?? [])
        {
            var rawRows = await LoadRawDetailRowsAsync(page.Code, detail.Code, id, tenantId);
            var typedMap = new Dictionary<long, Dictionary<string, object?>>();
            var rawMap = new Dictionary<long, Dictionary<string, object?>>();

            foreach (var rawRow in rawRows)
            {
                var dId = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture);
                rawMap[dId] = rawRow;
                typedMap[dId] = ExtractTypedDetailValues(rawRow, detail.Fields ?? []);
            }

            existingDetailsByTable[detail.Code] = typedMap;
            existingDetailRawByTable[detail.Code] = rawMap;
        }

        // 3. 校验并规范化输入（含 compute 与 validate 规则）
        var validator = new LowCodeRuntimeValidator(db, currentUser, ruleEngine);
        var payload = await validator.ValidateAndNormalizeAsync(
            config,
            body,
            isUpdate: true,
            tenantId: tenantId,
            existingHeaderId: id,
            existingHeaderValues: existingHeaderValues,
            existingDetailsByTable: existingDetailsByTable,
            fieldPermissions: fieldPermissions,
            ct: ct);

        var now = DateTime.UtcNow;
        var orgId = currentUser.OrgId ?? 0;
        var pendingDiffLogs = new List<DiffLogEntry>();
        var handlers = extensibilityRegistry.GetHandlers(page.Code);

        try
        {
            await DbTransactionHelper.ExecuteAsync(db, async () =>
            {
                // 生成新增明细行的自动流水号
                foreach (var detail in config.Details ?? [])
                {
                    var detailFields = detail.Fields ?? [];
                    var submittedRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
                    foreach (var row in submittedRows.Where(r => !r.Id.HasValue))
                    {
                        foreach (var field in detailFields)
                        {
                            if (row.PendingSerialFields.Contains(field.Code))
                            {
                                var template = ExtractSerialTemplate(field);
                                row.Values[field.Code] = await serialGenerator.NextAsync(
                                    tenantId,
                                    $"{page.Code}_{detail.Code}",
                                    field.Code,
                                    template,
                                    userId,
                                    ct);
                            }
                        }
                    }
                }

                var saveCtx = new PageSaveContext
                {
                    PageCode = page.Code,
                    TenantId = tenantId,
                    UserId = userId,
                    IsUpdate = true,
                    HeaderId = id,
                    Config = config,
                    Db = db,
                    HeaderValues = payload.HeaderValues,
                    DetailRows = payload.DetailRows.ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value.Select(r => r.Values).ToList(),
                        StringComparer.Ordinal)
                };

                foreach (var handler in handlers)
                {
                    await handler.BeforeSaveAsync(saveCtx, ct);
                }

                // 4. 乐观锁更新单头
                var headerTableName = $"lc_{page.Code}";
                var affected = await ExecuteHeaderUpdateAsync(
                    headerTableName,
                    id,
                    tenantId,
                    currentRowVersion,
                    userId,
                    now,
                    headerFields,
                    payload.HeaderValues);

                if (affected == 0)
                {
                    throw new BizException("数据已被他人修改，请刷新后重试", StatusCodes.Status409Conflict, StatusCodes.Status409Conflict);
                }

                var headerAfter = new Dictionary<string, object?>(existingHeaderRow, StringComparer.Ordinal)
                {
                    ["updated_by"] = userId,
                    ["updated_at"] = now,
                    ["row_version"] = currentRowVersion + 1
                };
                foreach (var field in headerFields)
                {
                    headerAfter[field.Code] = payload.HeaderValues.GetValueOrDefault(field.Code);
                }

                pendingDiffLogs.Add(BuildDiffLog(
                    tenantId,
                    headerTableName,
                    id.ToString(CultureInfo.InvariantCulture),
                    "Update",
                    beforeDict: existingHeaderRow,
                    afterDict: headerAfter,
                    now));

                // 5. 按 id 协调明细行（无 id 新增、有 id 更新、缺失软删除）
                var insertedDetails = new List<(DetailTableConfig Detail, long DetailId, NormalizedDetailRow Row)>();
                foreach (var detail in config.Details ?? [])
                {
                    var detailTableName = $"lc_{page.Code}_{detail.Code}";
                    var detailFields = detail.Fields ?? [];
                    var rawMap = existingDetailRawByTable[detail.Code];

                    var deletedIds = payload.DeletedDetailIds.GetValueOrDefault(detail.Code) ?? [];
                    if (deletedIds.Count > 0)
                    {
                        await ExecuteSoftDeleteByIdsAsync(detailTableName, deletedIds, tenantId, userId, now);
                        foreach (var delId in deletedIds)
                        {
                            if (rawMap.TryGetValue(delId, out var beforeRow))
                            {
                                var afterDeleted = new Dictionary<string, object?>(beforeRow, StringComparer.Ordinal)
                                {
                                    ["is_deleted"] = true,
                                    ["updated_by"] = userId,
                                    ["updated_at"] = now
                                };
                                pendingDiffLogs.Add(BuildDiffLog(
                                    tenantId,
                                    detailTableName,
                                    delId.ToString(CultureInfo.InvariantCulture),
                                    "Delete",
                                    beforeDict: beforeRow,
                                    afterDict: afterDeleted,
                                    now));
                            }
                        }
                    }

                    var submittedRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
                    foreach (var row in submittedRows)
                    {
                        if (row.Id.HasValue)
                        {
                            await ExecuteDetailUpdateAsync(
                                detailTableName,
                                row.Id.Value,
                                id,
                                tenantId,
                                row.Sort,
                                userId,
                                now,
                                detailFields,
                                row.Values);

                            if (rawMap.TryGetValue(row.Id.Value, out var beforeRow))
                            {
                                var afterRow = new Dictionary<string, object?>(beforeRow, StringComparer.Ordinal)
                                {
                                    ["sort"] = row.Sort,
                                    ["updated_by"] = userId,
                                    ["updated_at"] = now,
                                    ["row_version"] = Convert.ToInt32(beforeRow["row_version"], CultureInfo.InvariantCulture) + 1
                                };
                                foreach (var field in detailFields)
                                {
                                    afterRow[field.Code] = row.Values.GetValueOrDefault(field.Code);
                                }

                                pendingDiffLogs.Add(BuildDiffLog(
                                    tenantId,
                                    detailTableName,
                                    row.Id.Value.ToString(CultureInfo.InvariantCulture),
                                    "Update",
                                    beforeDict: beforeRow,
                                    afterDict: afterRow,
                                    now));
                            }
                        }
                        else
                        {
                            var newDetailId = SnowFlakeSingle.Instance.NextId();
                            var detailColumns = BuildDetailSystemDict(newDetailId, id, row.Sort, tenantId, orgId, userId, now, rowVersion: 1);
                            foreach (var field in detailFields)
                            {
                                detailColumns[field.Code] = row.Values.GetValueOrDefault(field.Code);
                            }

                            await ExecuteInsertAsync(detailTableName, detailColumns);
                            insertedDetails.Add((detail, newDetailId, row));
                            pendingDiffLogs.Add(BuildDiffLog(
                                tenantId,
                                detailTableName,
                                newDetailId.ToString(CultureInfo.InvariantCulture),
                                "Insert",
                                beforeDict: null,
                                afterDict: detailColumns,
                                now));
                        }
                    }
                }

                foreach (var handler in handlers)
                {
                    await handler.AfterSaveAsync(saveCtx, ct);
                }

                // 6. 同事务写入字段级变更异动记录（同一次保存共用同一 batchId）
                if (changeLogRecorder is not null)
                {
                    var batchId = Guid.NewGuid().ToString("N");
                    var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                    var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                    var changeLogEntries = new List<LcChangeLog>();

                    var headerChanges = changeLogRecorder.BuildFieldChanges(
                        headerFields,
                        "header",
                        existingHeaderValues,
                        payload.HeaderValues,
                        "Update",
                        dictLabelMaps);

                    if (headerChanges.Count > 0)
                    {
                        changeLogEntries.Add(BuildChangeLogEntity(
                            page,
                            tenantId,
                            id,
                            batchId,
                            "header",
                            "单头",
                            null,
                            "编辑",
                            "Update",
                            headerChanges,
                            userId,
                            currentUser.Account ?? string.Empty,
                            operatorName,
                            now));
                    }

                    foreach (var detail in config.Details ?? [])
                    {
                        var detailTitle = string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title;
                        var detailFields = detail.Fields ?? [];
                        var existingMap = existingDetailsByTable.GetValueOrDefault(detail.Code)
                            ?? new Dictionary<long, Dictionary<string, object?>>();

                        var deletedIds = payload.DeletedDetailIds.GetValueOrDefault(detail.Code) ?? [];
                        foreach (var delId in deletedIds)
                        {
                            if (!existingMap.TryGetValue(delId, out var beforeTyped))
                                continue;

                            var delChanges = changeLogRecorder.BuildFieldChanges(
                                detailFields,
                                $"details.{detail.Code}",
                                beforeTyped,
                                null,
                                "Delete",
                                dictLabelMaps);

                            changeLogEntries.Add(BuildChangeLogEntity(
                                page,
                                tenantId,
                                id,
                                batchId,
                                detail.Code,
                                detailTitle,
                                delId.ToString(CultureInfo.InvariantCulture),
                                "编辑",
                                "Delete",
                                delChanges,
                                userId,
                                currentUser.Account ?? string.Empty,
                                operatorName,
                                now));
                        }

                        var submittedRows = payload.DetailRows.GetValueOrDefault(detail.Code) ?? [];
                        foreach (var row in submittedRows.Where(r => r.Id.HasValue))
                        {
                            if (!existingMap.TryGetValue(row.Id!.Value, out var beforeTyped))
                                continue;

                            var updChanges = changeLogRecorder.BuildFieldChanges(
                                detailFields,
                                $"details.{detail.Code}",
                                beforeTyped,
                                row.Values,
                                "Update",
                                dictLabelMaps);

                            if (updChanges.Count > 0)
                            {
                                changeLogEntries.Add(BuildChangeLogEntity(
                                    page,
                                    tenantId,
                                    id,
                                    batchId,
                                    detail.Code,
                                    detailTitle,
                                    row.Id.Value.ToString(CultureInfo.InvariantCulture),
                                    "编辑",
                                    "Update",
                                    updChanges,
                                    userId,
                                    currentUser.Account ?? string.Empty,
                                    operatorName,
                                    now));
                            }
                        }
                    }

                    foreach (var (detail, newDetailId, row) in insertedDetails)
                    {
                        var detailTitle = string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title;
                        var insChanges = changeLogRecorder.BuildFieldChanges(
                            detail.Fields ?? [],
                            $"details.{detail.Code}",
                            null,
                            row.Values,
                            "Insert",
                            dictLabelMaps);

                        changeLogEntries.Add(BuildChangeLogEntity(
                            page,
                            tenantId,
                            id,
                            batchId,
                            detail.Code,
                            detailTitle,
                            newDetailId.ToString(CultureInfo.InvariantCulture),
                            "编辑",
                            "Insert",
                            insChanges,
                            userId,
                            currentUser.Account ?? string.Empty,
                            operatorName,
                            now));
                    }

                    await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
                }
            });
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new BizException("数据违反唯一性或非空约束，保存失败");
        }

        EnqueueDiffLogs(pendingDiffLogs);
        return await LoadDetailRecordAsync(page.Code, config, id, tenantId, userId, fieldPermissions);
    }

    public async Task DeleteAsync(
        string code,
        RuntimeBatchDeleteRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, "delete", userId, tenantId, ct);

        var distinctIds = (request.Ids ?? []).Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
            throw new BizException("请选择要删除的记录");

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var headerTableName = $"lc_{page.Code}";
        var matchingHeaders = await LoadRawHeadersByIdsAsync(page.Code, distinctIds, tenantId, userId);

        if (matchingHeaders.Count == 0)
        {
            throw new BizException("未找到可删除的单据", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        if (IsAuditEnabled(config))
        {
            var hasNonDraft = matchingHeaders.Any(r =>
            {
                var status = r["doc_status"] is null or DBNull
                    ? 0
                    : Convert.ToInt32(r["doc_status"], CultureInfo.InvariantCulture);
                return status != 0;
            });
            if (hasNonDraft)
            {
                throw new BizException("仅待确认状态单据允许删除", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
            }
        }

        var matchedIds = matchingHeaders
            .Select(r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture))
            .ToList();

        var now = DateTime.UtcNow;
        var pendingDiffLogs = new List<DiffLogEntry>();
        var handlers = extensibilityRegistry.GetHandlers(page.Code);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            var deleteCtx = new PageDeleteContext
            {
                PageCode = page.Code,
                TenantId = tenantId,
                UserId = userId,
                Config = config,
                Db = db,
                Ids = matchedIds,
                Records = matchingHeaders
            };

            foreach (var handler in handlers)
            {
                await handler.BeforeDeleteAsync(deleteCtx, ct);
            }

            await ExecuteSoftDeleteByIdsAsync(headerTableName, matchedIds, tenantId, userId, now);
            foreach (var headerRow in matchingHeaders)
            {
                var pk = Convert.ToInt64(headerRow["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                var afterHeader = new Dictionary<string, object?>(headerRow, StringComparer.Ordinal)
                {
                    ["is_deleted"] = true,
                    ["updated_by"] = userId,
                    ["updated_at"] = now
                };
                pendingDiffLogs.Add(BuildDiffLog(tenantId, headerTableName, pk, "Delete", headerRow, afterHeader, now));
            }

            var deletedDetailsByTable = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
            foreach (var detail in config.Details ?? [])
            {
                var detailTableName = $"lc_{page.Code}_{detail.Code}";
                var detailRows = await LoadRawDetailRowsByHeaderIdsAsync(page.Code, detail.Code, matchedIds, tenantId);
                if (detailRows.Count == 0)
                    continue;

                deletedDetailsByTable[detail.Code] = detailRows;

                var detailIds = detailRows
                    .Select(r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture))
                    .ToList();

                await ExecuteSoftDeleteByIdsAsync(detailTableName, detailIds, tenantId, userId, now);
                foreach (var detailRow in detailRows)
                {
                    var pk = Convert.ToInt64(detailRow["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                    var afterDetail = new Dictionary<string, object?>(detailRow, StringComparer.Ordinal)
                    {
                        ["is_deleted"] = true,
                        ["updated_by"] = userId,
                        ["updated_at"] = now
                    };
                    pendingDiffLogs.Add(BuildDiffLog(tenantId, detailTableName, pk, "Delete", detailRow, afterDetail, now));
                }
            }

            if (changeLogRecorder is not null)
            {
                var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                var headerFields = config.Header?.Fields ?? [];
                var changeLogEntries = new List<LcChangeLog>();
                var batchIdByHeaderId = matchedIds.ToDictionary(hid => hid, _ => Guid.NewGuid().ToString("N"));

                foreach (var headerRow in matchingHeaders)
                {
                    var headerId = Convert.ToInt64(headerRow["id"], CultureInfo.InvariantCulture);
                    var headerTyped = ExtractTypedHeaderValues(headerRow, headerFields);
                    var headerChanges = changeLogRecorder.BuildFieldChanges(
                        headerFields,
                        "header",
                        headerTyped,
                        null,
                        "Delete",
                        dictLabelMaps);

                    changeLogEntries.Add(BuildChangeLogEntity(
                        page,
                        tenantId,
                        headerId,
                        batchIdByHeaderId[headerId],
                        "header",
                        "单头",
                        null,
                        "删除",
                        "Delete",
                        headerChanges,
                        userId,
                        currentUser.Account ?? string.Empty,
                        operatorName,
                        now));
                }

                foreach (var detail in config.Details ?? [])
                {
                    if (!deletedDetailsByTable.TryGetValue(detail.Code, out var detailRows))
                        continue;

                    var detailTitle = string.IsNullOrWhiteSpace(detail.Title) ? detail.Code : detail.Title;
                    var detailFields = detail.Fields ?? [];

                    foreach (var detailRow in detailRows)
                    {
                        var headerId = Convert.ToInt64(detailRow["header_id"], CultureInfo.InvariantCulture);
                        if (!batchIdByHeaderId.TryGetValue(headerId, out var batchId))
                            continue;

                        var detailId = Convert.ToInt64(detailRow["id"], CultureInfo.InvariantCulture);
                        var detailTyped = ExtractTypedDetailValues(detailRow, detailFields);
                        var detailChanges = changeLogRecorder.BuildFieldChanges(
                            detailFields,
                            $"details.{detail.Code}",
                            detailTyped,
                            null,
                            "Delete",
                            dictLabelMaps);

                        changeLogEntries.Add(BuildChangeLogEntity(
                            page,
                            tenantId,
                            headerId,
                            batchId,
                            detail.Code,
                            detailTitle,
                            detailId.ToString(CultureInfo.InvariantCulture),
                            "删除",
                            "Delete",
                            detailChanges,
                            userId,
                            currentUser.Account ?? string.Empty,
                            operatorName,
                            now));
                    }
                }

                await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
            }
        });

        EnqueueDiffLogs(pendingDiffLogs);
    }

    public async Task ChangeStatusAsync(
        string code,
        RuntimeStatusChangeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);

        if (!IsAuditEnabled(config))
        {
            throw new BizException("当前页面未启用确认审核流程", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var distinctIds = (request.Ids ?? []).Where(id => id > 0).Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            throw new BizException("请选择要流转的单据", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var matchingHeaders = await LoadRawHeadersByIdsAsync(page.Code, distinctIds, tenantId, userId);
        if (matchingHeaders.Count != distinctIds.Count)
        {
            throw new BizException("非法的单据状态流转", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        // 校验每条记录的状态流转合法性与对应操作权限（正向 0->1 / 1->2 需 audit，反向 1->0 / 2->1 需 unaudit）
        var requiredPermissions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in matchingHeaders)
        {
            var fromStatus = row["doc_status"] is null or DBNull
                ? 0
                : Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);

            var perm = (fromStatus, request.To) switch
            {
                (0, 1) => PermissionActions.Audit,
                (1, 2) => PermissionActions.Audit,
                (1, 0) => PermissionActions.Unaudit,
                (2, 1) => PermissionActions.Unaudit,
                _ => throw new BizException("非法的单据状态流转", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest)
            };
            requiredPermissions.Add(perm);
        }

        foreach (var perm in requiredPermissions)
        {
            await EnsurePermissionAsync(code, perm, userId, tenantId, ct);
        }

        var now = DateTime.UtcNow;
        var headerTableName = $"lc_{page.Code}";
        var pendingDiffLogs = new List<DiffLogEntry>();
        var handlers = extensibilityRegistry.GetHandlers(page.Code);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            var statusCtx = new PageStatusChangeContext
            {
                PageCode = page.Code,
                TenantId = tenantId,
                UserId = userId,
                ToStatus = request.To,
                Config = config,
                Db = db,
                Ids = distinctIds,
                Records = matchingHeaders
            };

            foreach (var handler in handlers)
            {
                await handler.OnStatusChangingAsync(statusCtx, ct);
            }

            foreach (var row in matchingHeaders)
            {
                var id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                var fromStatus = row["doc_status"] is null or DBNull
                    ? 0
                    : Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);
                var currentRowVersion = Convert.ToInt32(row["row_version"], CultureInfo.InvariantCulture);

                object? confirmedBy = row.GetValueOrDefault("confirmed_by");
                object? confirmedAt = row.GetValueOrDefault("confirmed_at");
                object? auditedBy = row.GetValueOrDefault("audited_by");
                object? auditedAt = row.GetValueOrDefault("audited_at");

                switch ((fromStatus, request.To))
                {
                    case (0, 1):
                        confirmedBy = userId;
                        confirmedAt = now;
                        break;
                    case (1, 0):
                        confirmedBy = null;
                        confirmedAt = null;
                        break;
                    case (1, 2):
                        auditedBy = userId;
                        auditedAt = now;
                        break;
                    case (2, 1):
                        auditedBy = null;
                        auditedAt = null;
                        break;
                }

                var sql =
                    $"UPDATE {QuoteIdent(headerTableName)} " +
                    "SET \"doc_status\" = @docStatus, \"confirmed_by\" = @confirmedBy, \"confirmed_at\" = @confirmedAt, " +
                    "\"audited_by\" = @auditedBy, \"audited_at\" = @auditedAt, " +
                    "\"updated_by\" = @updatedBy, \"updated_at\" = @updatedAt, \"row_version\" = \"row_version\" + 1 " +
                    "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"row_version\" = @expectedRowVersion";

                var affected = await db.Ado.ExecuteCommandAsync(sql, new[]
                {
                    new SugarParameter("@docStatus", request.To),
                    new SugarParameter("@confirmedBy", confirmedBy ?? DBNull.Value),
                    new SugarParameter("@confirmedAt", confirmedAt ?? DBNull.Value),
                    new SugarParameter("@auditedBy", auditedBy ?? DBNull.Value),
                    new SugarParameter("@auditedAt", auditedAt ?? DBNull.Value),
                    new SugarParameter("@updatedBy", userId),
                    new SugarParameter("@updatedAt", now),
                    new SugarParameter("@id", id),
                    new SugarParameter("@tenantId", tenantId),
                    new SugarParameter("@expectedRowVersion", currentRowVersion)
                });

                if (affected == 0)
                {
                    throw new BizException("数据已被他人修改，请刷新后重试", StatusCodes.Status409Conflict, StatusCodes.Status409Conflict);
                }

                var afterRow = new Dictionary<string, object?>(row, StringComparer.Ordinal)
                {
                    ["doc_status"] = request.To,
                    ["confirmed_by"] = confirmedBy,
                    ["confirmed_at"] = confirmedAt,
                    ["audited_by"] = auditedBy,
                    ["audited_at"] = auditedAt,
                    ["updated_by"] = userId,
                    ["updated_at"] = now,
                    ["row_version"] = currentRowVersion + 1
                };

                pendingDiffLogs.Add(BuildDiffLog(
                    tenantId,
                    headerTableName,
                    id.ToString(CultureInfo.InvariantCulture),
                    "Update",
                    row,
                    afterRow,
                    now));
            }

            if (changeLogRecorder is not null)
            {
                var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                var changeLogEntries = new List<LcChangeLog>(matchingHeaders.Count);

                foreach (var row in matchingHeaders)
                {
                    var id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                    var fromStatus = row["doc_status"] is null or DBNull
                        ? 0
                        : Convert.ToInt32(row["doc_status"], CultureInfo.InvariantCulture);

                    var actionLabel = (fromStatus, request.To) switch
                    {
                        (0, 1) => "确认",
                        (1, 0) => "取消确认",
                        (1, 2) => "审核",
                        (2, 1) => "反审核",
                        _ => "状态变更"
                    };

                    var statusChange = changeLogRecorder.BuildStatusChangeItem(fromStatus, request.To);
                    changeLogEntries.Add(BuildChangeLogEntity(
                        page,
                        tenantId,
                        id,
                        Guid.NewGuid().ToString("N"),
                        "header",
                        "单头",
                        null,
                        actionLabel,
                        "Status",
                        [statusChange],
                        userId,
                        currentUser.Account ?? string.Empty,
                        operatorName,
                        now));
                }

                await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
            }
        });

        EnqueueDiffLogs(pendingDiffLogs);
    }

    public async Task<object?> ExecuteCustomActionAsync(
        string code,
        string action,
        RuntimeCustomActionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);

        var customAction = (config.Actions?.Custom ?? [])
            .FirstOrDefault(a => string.Equals(a.Code, action, StringComparison.OrdinalIgnoreCase))
            ?? throw new BizException($"自定义操作 '{action}' 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        await EnsurePermissionAsync(code, PermissionActions.Other, userId, tenantId, ct);
        if (customAction.Standalone)
        {
            await EnsurePermissionAsync(code, $"action:{customAction.Code}", userId, tenantId, ct);
        }

        var distinctIds = (request.Ids ?? []).Where(id => id > 0).Distinct().ToList();
        if (customAction.Multiple == false && distinctIds.Count > 1)
        {
            throw new BizException($"操作 '{customAction.Label}' 仅支持单条记录执行", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var handlerKey = string.IsNullOrWhiteSpace(customAction.Handler)
            ? customAction.Code
            : customAction.Handler.Trim();

        var actionImpl = extensibilityRegistry.ResolveAction(page.Code, handlerKey)
            ?? throw new BizException($"未找到自定义操作处理器 '{handlerKey}'", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);

        var records = distinctIds.Count > 0
            ? await LoadRawHeadersByIdsAsync(page.Code, distinctIds, tenantId, userId)
            : [];

        if (distinctIds.Count > 0 && records.Count != distinctIds.Count)
        {
            throw new BizException("部分选中记录不存在或无权操作", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var pendingDiffLogs = new List<DiffLogEntry>();
        object? result = null;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            var actionCtx = new PageActionContext
            {
                PageCode = page.Code,
                TenantId = tenantId,
                UserId = userId,
                OperatorAccount = currentUser.Account,
                Config = config,
                ActionConfig = customAction,
                Ids = distinctIds,
                Records = records,
                Payload = request.Payload,
                Db = db,
                AddDiffLog = entry => pendingDiffLogs.Add(entry)
            };

            result = await actionImpl.ExecuteAsync(actionCtx, ct);

            if (changeLogRecorder is not null && distinctIds.Count > 0)
            {
                var now = DateTime.UtcNow;
                var operatorName = await changeLogRecorder.ResolveOperatorNameAsync(userId, currentUser.Account, ct);
                var dictLabelMaps = await changeLogRecorder.LoadDictLabelMapsAsync(config, ct);
                var headerFields = config.Header?.Fields ?? [];
                var afterHeaders = await LoadRawHeadersByIdsAsync(page.Code, distinctIds, tenantId, userId);
                var afterById = afterHeaders.ToDictionary(
                    r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture),
                    r => r);

                var actionLabel = string.IsNullOrWhiteSpace(customAction.Label)
                    ? customAction.Code
                    : customAction.Label.Trim();

                var changeLogEntries = new List<LcChangeLog>(records.Count);
                foreach (var beforeHeader in records)
                {
                    var recordId = Convert.ToInt64(beforeHeader["id"], CultureInfo.InvariantCulture);
                    var beforeTyped = ExtractTypedHeaderValues(beforeHeader, headerFields);
                    List<FieldChangeItem> changes;
                    if (afterById.TryGetValue(recordId, out var afterHeader))
                    {
                        var afterTyped = ExtractTypedHeaderValues(afterHeader, headerFields);
                        changes = changeLogRecorder.BuildFieldChanges(
                            headerFields,
                            "header",
                            beforeTyped,
                            afterTyped,
                            "Action",
                            dictLabelMaps);
                    }
                    else
                    {
                        changes = [];
                    }

                    changeLogEntries.Add(BuildChangeLogEntity(
                        page,
                        tenantId,
                        recordId,
                        Guid.NewGuid().ToString("N"),
                        "header",
                        "单头",
                        null,
                        actionLabel,
                        "Action",
                        changes,
                        userId,
                        currentUser.Account ?? string.Empty,
                        operatorName,
                        now));
                }

                await changeLogRecorder.RecordEntriesAsync(changeLogEntries, ct);
            }
        });

        EnqueueDiffLogs(pendingDiffLogs);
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

    private async Task<Dictionary<string, object?>> LoadDetailRecordAsync(
        string pageCode,
        PageConfig config,
        long id,
        long tenantId,
        long userId,
        IReadOnlyDictionary<string, string> fieldPermissions)
    {
        var rawHeader = await LoadRawHeaderRowAsync(pageCode, id, tenantId, userId)
            ?? throw new BizException("单据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var createdById = rawHeader["created_by"] is null or DBNull
            ? (long?)null
            : Convert.ToInt64(rawHeader["created_by"], CultureInfo.InvariantCulture);
        var updatedById = rawHeader["updated_by"] is null or DBNull
            ? (long?)null
            : Convert.ToInt64(rawHeader["updated_by"], CultureInfo.InvariantCulture);

        string? updatedByName = null;
        if (updatedById.HasValue && updatedById.Value > 0)
        {
            var names = await LoadUserNamesByIdsAsync([updatedById.Value], CancellationToken.None);
            names.TryGetValue(updatedById.Value, out updatedByName);
        }

        var hasAudit = IsAuditEnabled(config);
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = Convert.ToInt64(rawHeader["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ["rowVersion"] = Convert.ToInt32(rawHeader["row_version"], CultureInfo.InvariantCulture),
            ["createdBy"] = createdById?.ToString(CultureInfo.InvariantCulture),
            ["createdAt"] = ConvertToUtcDateTime(rawHeader["created_at"]),
            ["updatedBy"] = updatedById?.ToString(CultureInfo.InvariantCulture),
            ["updatedByName"] = updatedByName,
            ["updatedAt"] = ConvertToUtcDateTime(rawHeader["updated_at"])
        };

        if (hasAudit)
        {
            result["docStatus"] = rawHeader["doc_status"] is null or DBNull
                ? 0
                : Convert.ToInt32(rawHeader["doc_status"], CultureInfo.InvariantCulture);
            result["confirmedBy"] = rawHeader["confirmed_by"] is null or DBNull
                ? null
                : Convert.ToInt64(rawHeader["confirmed_by"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            result["confirmedAt"] = ConvertToUtcDateTime(rawHeader["confirmed_at"]);
            result["auditedBy"] = rawHeader["audited_by"] is null or DBNull
                ? null
                : Convert.ToInt64(rawHeader["audited_by"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            result["auditedAt"] = ConvertToUtcDateTime(rawHeader["audited_at"]);
        }

        foreach (var field in config.Header?.Fields ?? [])
        {
            if (LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{field.Code}"))
                continue;

            rawHeader.TryGetValue(field.Code, out var rawVal);
            result[field.Code] = ReadFieldCell(rawVal, field);
        }

        foreach (var detail in config.Details ?? [])
        {
            var rawDetailRows = await LoadRawDetailRowsAsync(pageCode, detail.Code, id, tenantId);
            var visibleDetailFields = (detail.Fields ?? [])
                .Where(f => !LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"details.{detail.Code}.{f.Code}"))
                .ToList();

            var detailList = new List<Dictionary<string, object?>>(rawDetailRows.Count);
            foreach (var rawRow in rawDetailRows)
            {
                var rowDict = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = Convert.ToInt64(rawRow["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    ["headerId"] = Convert.ToInt64(rawRow["header_id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    ["sort"] = Convert.ToInt32(rawRow["sort"], CultureInfo.InvariantCulture)
                };

                foreach (var f in visibleDetailFields)
                {
                    rawRow.TryGetValue(f.Code, out var rawVal);
                    rowDict[f.Code] = ReadFieldCell(rawVal, f);
                }

                detailList.Add(rowDict);
            }

            result[detail.Code] = detailList;
        }

        return result;
    }

    private async Task<Dictionary<string, object?>?> LoadRawHeaderRowAsync(
        string pageCode,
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
        AppendDataScopePredicate(whereBuilder, parameters, userId);

        var sql = $"SELECT * FROM {QuoteIdent($"lc_{pageCode}")} WHERE {whereBuilder}";
        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        return table.Rows.Count == 0 ? null : DataRowToDictionary(table.Rows[0]);
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawHeadersByIdsAsync(
        string pageCode,
        IReadOnlyList<long> ids,
        long tenantId,
        long userId)
    {
        var parameters = new List<SugarParameter>
        {
            new("@sys_tenant_id", tenantId)
        };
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

        var sql = $"SELECT * FROM {QuoteIdent($"lc_{pageCode}")} WHERE {whereBuilder}";
        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        return table.Rows.Cast<DataRow>().Select(DataRowToDictionary).ToList();
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawDetailRowsAsync(
        string pageCode,
        string detailCode,
        long headerId,
        long tenantId)
    {
        var sql =
            $"SELECT * FROM {QuoteIdent($"lc_{pageCode}_{detailCode}")} " +
            "WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 " +
            "ORDER BY \"sort\" ASC, \"id\" ASC";

        var table = await db.Ado.GetDataTableAsync(sql, new[]
        {
            new SugarParameter("@headerId", headerId),
            new SugarParameter("@tenantId", tenantId)
        });

        return table.Rows.Cast<DataRow>().Select(DataRowToDictionary).ToList();
    }

    private async Task<List<Dictionary<string, object?>>> LoadRawDetailRowsByHeaderIdsAsync(
        string pageCode,
        string detailCode,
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
            $"SELECT * FROM {QuoteIdent($"lc_{pageCode}_{detailCode}")} " +
            $"WHERE \"header_id\" IN ({string.Join(", ", idPlaceholders)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";

        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        return table.Rows.Cast<DataRow>().Select(DataRowToDictionary).ToList();
    }

    private async Task ExecuteInsertAsync(string tableName, Dictionary<string, object?> columns)
    {
        var colNames = new List<string>(columns.Count);
        var paramNames = new List<string>(columns.Count);
        var parameters = new List<SugarParameter>(columns.Count);

        var idx = 0;
        foreach (var (key, val) in columns)
        {
            colNames.Add(QuoteIdent(key));
            var pName = $"@p_{idx++}";
            paramNames.Add(pName);
            parameters.Add(new SugarParameter(pName, val ?? DBNull.Value));
        }

        var sql = $"INSERT INTO {QuoteIdent(tableName)} ({string.Join(", ", colNames)}) VALUES ({string.Join(", ", paramNames)})";
        await db.Ado.ExecuteCommandAsync(sql, parameters.ToArray());
    }

    private async Task<int> ExecuteHeaderUpdateAsync(
        string tableName,
        long id,
        long tenantId,
        int expectedRowVersion,
        long userId,
        DateTime now,
        IReadOnlyList<FieldConfig> headerFields,
        IReadOnlyDictionary<string, object?> headerValues)
    {
        var setClauses = new List<string>
        {
            "\"updated_by\" = @updatedBy",
            "\"updated_at\" = @updatedAt",
            "\"row_version\" = \"row_version\" + 1"
        };
        var parameters = new List<SugarParameter>
        {
            new("@updatedBy", userId),
            new("@updatedAt", now),
            new("@id", id),
            new("@tenantId", tenantId),
            new("@expectedRowVersion", expectedRowVersion)
        };

        var idx = 0;
        foreach (var field in headerFields)
        {
            var pName = $"@col_{idx++}";
            setClauses.Add($"{QuoteIdent(field.Code)} = {pName}");
            parameters.Add(new SugarParameter(pName, headerValues.GetValueOrDefault(field.Code) ?? DBNull.Value));
        }

        var sql =
            $"UPDATE {QuoteIdent(tableName)} SET {string.Join(", ", setClauses)} " +
            "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"row_version\" = @expectedRowVersion";

        return await db.Ado.ExecuteCommandAsync(sql, parameters.ToArray());
    }

    private async Task ExecuteDetailUpdateAsync(
        string tableName,
        long detailId,
        long headerId,
        long tenantId,
        int sort,
        long userId,
        DateTime now,
        IReadOnlyList<FieldConfig> detailFields,
        IReadOnlyDictionary<string, object?> detailValues)
    {
        var setClauses = new List<string>
        {
            "\"sort\" = @sort",
            "\"updated_by\" = @updatedBy",
            "\"updated_at\" = @updatedAt",
            "\"row_version\" = \"row_version\" + 1"
        };
        var parameters = new List<SugarParameter>
        {
            new("@sort", sort),
            new("@updatedBy", userId),
            new("@updatedAt", now),
            new("@detailId", detailId),
            new("@headerId", headerId),
            new("@tenantId", tenantId)
        };

        var idx = 0;
        foreach (var field in detailFields)
        {
            var pName = $"@col_{idx++}";
            setClauses.Add($"{QuoteIdent(field.Code)} = {pName}");
            parameters.Add(new SugarParameter(pName, detailValues.GetValueOrDefault(field.Code) ?? DBNull.Value));
        }

        var sql =
            $"UPDATE {QuoteIdent(tableName)} SET {string.Join(", ", setClauses)} " +
            "WHERE \"id\" = @detailId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";

        await db.Ado.ExecuteCommandAsync(sql, parameters.ToArray());
    }

    private async Task ExecuteSoftDeleteByIdsAsync(
        string tableName,
        IReadOnlyList<long> ids,
        long tenantId,
        long userId,
        DateTime now)
    {
        var parameters = new List<SugarParameter>
        {
            new("@updatedAt", now),
            new("@updatedBy", userId),
            new("@tenantId", tenantId)
        };
        var idPlaceholders = new List<string>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var p = $"@del_id_{i}";
            idPlaceholders.Add(p);
            parameters.Add(new SugarParameter(p, ids[i]));
        }

        var sql =
            $"UPDATE {QuoteIdent(tableName)} " +
            "SET \"is_deleted\" = 1, \"updated_at\" = @updatedAt, \"updated_by\" = @updatedBy " +
            $"WHERE \"id\" IN ({string.Join(", ", idPlaceholders)}) AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";

        await db.Ado.ExecuteCommandAsync(sql, parameters.ToArray());
    }

    private void AppendConditionClause(
        StringBuilder whereBuilder,
        List<SugarParameter> parameters,
        FieldConfig field,
        RuntimeQueryCondition cond,
        ref int paramIndex)
    {
        var col = QuoteIdent(field.Code);
        switch (cond.Op)
        {
            case "isEmpty":
                if (field.DataType is "string" or "text")
                {
                    whereBuilder.Append($" AND ({col} IS NULL OR {col} = '')");
                }
                else
                {
                    whereBuilder.Append($" AND {col} IS NULL");
                }
                break;

            case "contains":
            {
                var text = ExtractScalarString(cond.Value);
                if (!string.IsNullOrEmpty(text))
                {
                    var pName = $"@c_{paramIndex++}";
                    parameters.Add(new SugarParameter(pName, $"%{EscapeLike(text)}%"));
                    whereBuilder.Append($" AND {CastToTextExpr(col)} LIKE {pName} ESCAPE '\\'");
                }
                break;
            }

            case "eq":
            {
                var val = ConvertConditionValue(field, cond.Value);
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
                var val = ConvertConditionValue(field, cond.Value);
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
                var val = ConvertConditionValue(field, cond.Value)
                    ?? throw new BizException($"条件字段 '{field.Label}' 的比较值不能为空", 400, 400);
                var pName = $"@c_{paramIndex++}";
                parameters.Add(new SugarParameter(pName, val));
                whereBuilder.Append($" AND {col} > {pName}");
                break;
            }

            case "lt":
            {
                var val = ConvertConditionValue(field, cond.Value)
                    ?? throw new BizException($"条件字段 '{field.Label}' 的比较值不能为空", 400, 400);
                var pName = $"@c_{paramIndex++}";
                parameters.Add(new SugarParameter(pName, val));
                whereBuilder.Append($" AND {col} < {pName}");
                break;
            }

            case "between":
            {
                var startVal = ConvertConditionValue(field, cond.Value);
                var endVal = ConvertConditionValue(field, cond.ValueEnd, isRangeEnd: true);
                if (startVal is null && endVal is null)
                    throw new BizException($"区间查询字段 '{field.Label}' 至少需要提供一个边界值", 400, 400);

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

    private static object? ConvertConditionValue(FieldConfig field, JsonElement? raw, bool isRangeEnd = false)
    {
        if (!raw.HasValue || raw.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        if (!LowCodeRuntimeValidator.TryConvertFieldValue(field, raw.Value, out var converted, out var errMsg))
            throw new BizException(errMsg ?? $"查询条件值格式无效", 400, 400);

        if (isRangeEnd
            && field.DataType == "datetime"
            && converted is DateTime dt
            && raw.Value.ValueKind == JsonValueKind.String
            && raw.Value.GetString()?.Trim().Length <= 10)
        {
            // 若对 datetime 字段传入纯日期作为区间上限，自动扩展至当天最后一刻
            return DateTime.SpecifyKind(dt.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);
        }

        return converted;
    }

    private static string BuildOrderByClause(
        string? sortBy,
        bool? sortDesc,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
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
            _ => ResolveBusinessSortColumn(sortBy, direction, fieldsByCode, fieldPermissions)
        };
    }

    private static string ResolveBusinessSortColumn(
        string sortBy,
        string direction,
        IReadOnlyDictionary<string, FieldConfig> fieldsByCode,
        IReadOnlyDictionary<string, string> fieldPermissions)
    {
        if (!fieldsByCode.TryGetValue(sortBy, out var fieldConfig)
            || fieldConfig.List?.Sortable != true
            || LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"header.{fieldConfig.Code}"))
        {
            throw new BizException($"字段 '{sortBy}' 不允许排序", 400, 400);
        }

        return $"{QuoteIdent(fieldConfig.Code)} {direction}";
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

        if (orClauses.Count == 0)
        {
            whereBuilder.Append(" AND 1 = 0");
        }
        else
        {
            whereBuilder.Append($" AND ({string.Join(" OR ", orClauses)})");
        }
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

    private DiffLogEntry BuildDiffLog(
        long tenantId,
        string tableName,
        string primaryKey,
        string diffType,
        IReadOnlyDictionary<string, object?>? beforeDict,
        IReadOnlyDictionary<string, object?>? afterDict,
        DateTime now) => new()
        {
            TenantId = tenantId,
            TableName = tableName,
            PrimaryKey = primaryKey,
            DiffType = diffType,
            BeforeJson = LogSanitizer.SanitizeDictionary(beforeDict),
            AfterJson = LogSanitizer.SanitizeDictionary(afterDict),
            OperatorId = currentUser.UserId,
            OperatorAccount = currentUser.Account,
            TraceId = TraceContext.CurrentTraceId,
            CreatedAt = now
        };

    private void EnqueueDiffLogs(IReadOnlyList<DiffLogEntry> entries)
    {
        foreach (var entry in entries)
        {
            logQueue.Enqueue(entry);
        }
    }

    private static Dictionary<string, object?> BuildHeaderSystemDict(
        long id,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        int rowVersion,
        bool hasAudit)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["tenant_id"] = tenantId,
            ["org_id"] = orgId,
            ["created_by"] = userId,
            ["created_at"] = now,
            ["updated_by"] = userId,
            ["updated_at"] = now,
            ["is_deleted"] = false,
            ["row_version"] = rowVersion
        };

        if (hasAudit)
        {
            dict["doc_status"] = 0;
            dict["confirmed_by"] = null;
            dict["confirmed_at"] = null;
            dict["audited_by"] = null;
            dict["audited_at"] = null;
        }

        return dict;
    }

    private static Dictionary<string, object?> BuildDetailSystemDict(
        long id,
        long headerId,
        int sort,
        long tenantId,
        long orgId,
        long userId,
        DateTime now,
        int rowVersion) => new(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["header_id"] = headerId,
            ["sort"] = sort,
            ["tenant_id"] = tenantId,
            ["org_id"] = orgId,
            ["created_by"] = userId,
            ["created_at"] = now,
            ["updated_by"] = userId,
            ["updated_at"] = now,
            ["is_deleted"] = false,
            ["row_version"] = rowVersion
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

    private static Dictionary<string, object?> ExtractTypedHeaderValues(
        IReadOnlyDictionary<string, object?> rawRow,
        IReadOnlyList<FieldConfig> fields)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            rawRow.TryGetValue(f.Code, out var rawVal);
            result[f.Code] = ReadRawDbValueForWritePreserve(rawVal, f);
        }
        return result;
    }

    private static Dictionary<string, object?> ExtractTypedDetailValues(
        IReadOnlyDictionary<string, object?> rawRow,
        IReadOnlyList<FieldConfig> fields)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var f in fields)
        {
            rawRow.TryGetValue(f.Code, out var rawVal);
            result[f.Code] = ReadRawDbValueForWritePreserve(rawVal, f);
        }
        return result;
    }

    private static object? ReadRawDbValueForWritePreserve(object? rawVal, FieldConfig field)
    {
        if (rawVal is null or DBNull)
            return null;

        return field.DataType switch
        {
            "int" => Convert.ToInt32(rawVal, CultureInfo.InvariantCulture),
            "decimal" => Convert.ToDecimal(rawVal, CultureInfo.InvariantCulture),
            "bool" => rawVal switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
                _ => Convert.ToInt64(rawVal, CultureInfo.InvariantCulture) != 0
            },
            "date" => ConvertToUtcDateTime(rawVal)?.Date,
            "datetime" => ConvertToUtcDateTime(rawVal),
            _ => Convert.ToString(rawVal, CultureInfo.InvariantCulture)
        };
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

    private static bool TryExtractRowVersion(JsonElement body, out int rowVersion)
    {
        rowVersion = 0;
        if (!TryGetPropertyIgnoreCase(body, "rowVersion", out var el)
            && !TryGetPropertyIgnoreCase(body, "row_version", out el))
        {
            return false;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out rowVersion))
            return true;

        if (el.ValueKind == JsonValueKind.String
            && int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out rowVersion))
        {
            return true;
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? ExtractSerialTemplate(FieldConfig field)
    {
        if (field.Default?.Value is { ValueKind: JsonValueKind.String } el)
            return el.GetString();

        return null;
    }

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

    private static bool IsAuditEnabled(PageConfig config)
        => string.Equals(config.Basic?.Audit, "confirmAudit", StringComparison.Ordinal);

    private static string EscapeLike(string input)
        => input.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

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

    private static LcChangeLog BuildChangeLogEntity(
        LcPage page,
        long tenantId,
        long recordId,
        string batchId,
        string tableCode,
        string tableTitle,
        string? rowKey,
        string action,
        string diffType,
        List<FieldChangeItem> changes,
        long operatorId,
        string operatorAccount,
        string operatorName,
        DateTime now) => new()
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageId = page.Id,
            PageCode = page.Code,
            RecordId = recordId,
            BatchId = batchId,
            TableCode = tableCode,
            TableTitle = tableTitle,
            RowKey = rowKey,
            Action = action,
            DiffType = diffType,
            ChangesJson = JsonSerializer.Serialize(changes, AdminJsonOptions.Default),
            OperatorId = operatorId,
            OperatorAccount = operatorAccount,
            OperatorName = operatorName,
            CreatedBy = operatorId,
            CreatedAt = now,
            UpdatedBy = operatorId,
            UpdatedAt = now
        };

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";
}
