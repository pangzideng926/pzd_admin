using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Designs;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Dicts.Entities;
using FluentValidation;
using Microsoft.Data.Sqlite;
using SqlSugar;
using DbType = SqlSugar.DbType;

namespace Admin.Server.Features.LowCode.Runtime;

public interface ILowCodeRuntimeService
{
    Task<LowCodeRuntimeMetaDto> GetMetaAsync(string code, CancellationToken ct = default);
    Task<PagedResult<Dictionary<string, object?>>> GetPageAsync(string code, LowCodePageRequest request, CancellationToken ct = default);
    Task<Dictionary<string, object?>> GetByIdAsync(string code, long id, CancellationToken ct = default);
    Task<LowCodeCreateResultDto> CreateAsync(string code, Dictionary<string, JsonElement> payload, CancellationToken ct = default);
    Task UpdateAsync(string code, long id, Dictionary<string, JsonElement> payload, CancellationToken ct = default);
    Task DeleteAsync(string code, LowCodeDeleteRequest request, CancellationToken ct = default);
}

public sealed partial class LowCodeRuntimeService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider,
    IDataScopeContext dataScopeContext,
    IFieldPermissionProvider fieldPermissionProvider,
    IBackgroundLogQueue logQueue) : ILowCodeRuntimeService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [GeneratedRegex("^[a-z][a-z0-9_]{0,127}$", RegexOptions.Compiled)]
    private static partial Regex SafeIdentRegex();

    private sealed record FieldListFlags(bool Show, bool Search, bool Sortable, int? Width);

    private sealed record PublishedFormContext(
        LcForm Form,
        LcTable MainTable,
        IReadOnlyList<LcColumn> MainColumns,
        IReadOnlyList<(LcTable Table, IReadOnlyList<LcColumn> Columns)> DetailTables,
        IReadOnlyDictionary<string, FieldListFlags> MainListFlags,
        IReadOnlyDictionary<string, string> FieldPermissions);

    private sealed class ListConfigJsonModel
    {
        public List<ListColumnJsonModel>? Columns { get; set; }
        public List<ListSearchFieldJsonModel>? SearchFields { get; set; }
    }

    private sealed class ListColumnJsonModel
    {
        public string Code { get; set; } = string.Empty;
        public bool Search { get; set; }
        public bool Sortable { get; set; }
        public int? Width { get; set; }
    }

    private sealed class ListSearchFieldJsonModel
    {
        public string Code { get; set; } = string.Empty;
    }

    public async Task<LowCodeRuntimeMetaDto> GetMetaAsync(string code, CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{code}:view", ct);
        var ctx = await LoadPublishedFormContextAsync(code, ct);

        var tableDtos = new List<LowCodeRuntimeTableMetaDto>(1 + ctx.DetailTables.Count)
        {
            MapTableMetaDto(ctx.MainTable, ctx.MainColumns, ctx.MainListFlags)
        };

        foreach (var (detailTable, detailCols) in ctx.DetailTables)
        {
            tableDtos.Add(MapTableMetaDto(detailTable, detailCols, null));
        }

        return new LowCodeRuntimeMetaDto
        {
            FormId = ctx.Form.Id,
            Code = ctx.Form.Code,
            Name = ctx.Form.Name,
            Version = ctx.Form.Version,
            DesignJson = ctx.Form.DesignJson,
            SchemaJson = ctx.Form.SchemaJson,
            ListJson = ctx.Form.ListJson,
            Tables = tableDtos,
            FieldPermissions = ctx.FieldPermissions
        };
    }

    public async Task<PagedResult<Dictionary<string, object?>>> GetPageAsync(
        string code,
        LowCodePageRequest request,
        CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{code}:view", ct);
        var ctx = await LoadPublishedFormContextAsync(code, ct);
        var tenantId = ResolveTenantId();

        var mainColMap = ctx.MainColumns.ToDictionary(c => c.Code, StringComparer.Ordinal);
        var visibleMainCols = ctx.MainColumns
            .Where(c => LowCodeRuntimeValidator.ResolveMainFieldPermission(ctx.FieldPermissions, c.Code) != FieldPermissionMode.Hidden)
            .ToList();

        var parameters = new List<SugarParameter>();
        var pIdx = 0;

        var whereClauses = new List<string>
        {
            $"{QuoteIdent("is_deleted")} = 0",
            $"{QuoteIdent("tenant_id")} = {AddParam(parameters, ref pIdx, tenantId)}"
        };

        var dataScopeSql = BuildDataScopePredicate(parameters, ref pIdx);
        if (!string.IsNullOrEmpty(dataScopeSql))
        {
            whereClauses.Add(dataScopeSql);
        }

        // Validate & apply filters
        if (request.Filters is not null)
        {
            foreach (var (filterKey, filterVal) in request.Filters)
            {
                if (!mainColMap.TryGetValue(filterKey, out var col)
                    || LowCodeRuntimeValidator.ResolveMainFieldPermission(ctx.FieldPermissions, col.Code) == FieldPermissionMode.Hidden
                    || !ctx.MainListFlags.TryGetValue(col.Code, out var flags)
                    || !flags.Search)
                {
                    throw new BizException($"字段 '{filterKey}' 不允许作为筛选条件");
                }

                if (filterVal.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    continue;

                if (filterVal.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(filterVal.GetString()))
                    continue;

                AppendFilterCondition(col, filterVal, whereClauses, parameters, ref pIdx);
            }
        }

        // Apply keyword search across visible string/text main columns
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var kw = $"%{request.Keyword.Trim()}%";
            var kwCols = visibleMainCols
                .Where(c => c.DataType is "string" or "text" or "dict")
                .ToList();

            if (kwCols.Count > 0)
            {
                var kwParam = AddParam(parameters, ref pIdx, kw);
                var orParts = kwCols.Select(c => $"{QuoteIdent(c.Code)} LIKE {kwParam}");
                whereClauses.Add($"({string.Join(" OR ", orParts)})");
            }
        }

        // Validate & build ORDER BY
        string orderBySql;
        var sortBy = request.SortBy?.Trim();
        var sortDir = request.SortDesc ? "DESC" : "ASC";

        if (string.IsNullOrEmpty(sortBy))
        {
            orderBySql = $"{QuoteIdent("created_at")} DESC, {QuoteIdent("id")} DESC";
        }
        else if (string.Equals(sortBy, "id", StringComparison.Ordinal))
        {
            orderBySql = $"{QuoteIdent("id")} {sortDir}";
        }
        else if (string.Equals(sortBy, "createdAt", StringComparison.Ordinal))
        {
            orderBySql = $"{QuoteIdent("created_at")} {sortDir}, {QuoteIdent("id")} {sortDir}";
        }
        else
        {
            if (!mainColMap.TryGetValue(sortBy, out var sortCol)
                || LowCodeRuntimeValidator.ResolveMainFieldPermission(ctx.FieldPermissions, sortCol.Code) == FieldPermissionMode.Hidden
                || !ctx.MainListFlags.TryGetValue(sortCol.Code, out var sortFlags)
                || !sortFlags.Sortable)
            {
                throw new BizException($"字段 '{sortBy}' 不允许用于排序");
            }

            orderBySql = $"{QuoteIdent(sortCol.Code)} {sortDir}, {QuoteIdent("id")} DESC";
        }

        var physicalMain = QuoteIdent(ctx.MainTable.PhysicalName);
        var whereSql = string.Join(" AND ", whereClauses);

        var countSql = $"SELECT COUNT(1) FROM {physicalMain} WHERE {whereSql}";
        var scalar = await db.Ado.GetScalarAsync(countSql, CloneParameters(parameters));
        var total = Convert.ToInt32(scalar ?? 0, CultureInfo.InvariantCulture);

        var items = new List<Dictionary<string, object?>>();
        if (total > 0)
        {
            var selectCols = BuildMainSelectColumnList(visibleMainCols);
            var offset = (request.Page - 1) * request.PageSize;
            var limitParam = AddParam(parameters, ref pIdx, request.PageSize);
            var offsetParam = AddParam(parameters, ref pIdx, offset);

            var dataSql = BuildPagedSelectSql(selectCols, physicalMain, whereSql, orderBySql, limitParam, offsetParam);
            var table = await db.Ado.GetDataTableAsync(dataSql, CloneParameters(parameters));

            foreach (DataRow row in table.Rows)
            {
                items.Add(MapMainDataRow(row, visibleMainCols));
            }
        }

        return new PagedResult<Dictionary<string, object?>>
        {
            Items = items,
            Total = total,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    public async Task<Dictionary<string, object?>> GetByIdAsync(string code, long id, CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{code}:view", ct);
        var ctx = await LoadPublishedFormContextAsync(code, ct);
        var tenantId = ResolveTenantId();

        var visibleMainCols = ctx.MainColumns
            .Where(c => LowCodeRuntimeValidator.ResolveMainFieldPermission(ctx.FieldPermissions, c.Code) != FieldPermissionMode.Hidden)
            .ToList();

        var mainRow = await QueryMainRowByIdAsync(ctx.MainTable, visibleMainCols, id, tenantId, applyDataScope: true)
            ?? throw new BizException("数据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var result = MapMainDataRow(mainRow, visibleMainCols);

        foreach (var (detailTable, detailCols) in ctx.DetailTables)
        {
            var tablePerm = LowCodeRuntimeValidator.ResolveDetailTablePermission(ctx.FieldPermissions, detailTable.Code);
            if (tablePerm == FieldPermissionMode.Hidden)
            {
                result[detailTable.Code] = new List<Dictionary<string, object?>>();
                continue;
            }

            var visibleDetailCols = detailCols
                .Where(c => LowCodeRuntimeValidator.ResolveDetailColumnPermission(ctx.FieldPermissions, detailTable.Code, c.Code) != FieldPermissionMode.Hidden)
                .ToList();

            var detailDataTable = await QueryDetailRowsByMainIdAsync(detailTable, visibleDetailCols, id, tenantId);
            var detailList = new List<Dictionary<string, object?>>(detailDataTable.Rows.Count);

            foreach (DataRow row in detailDataTable.Rows)
            {
                detailList.Add(MapDetailDataRow(row, visibleDetailCols));
            }

            result[detailTable.Code] = detailList;
        }

        return result;
    }

    public async Task<LowCodeCreateResultDto> CreateAsync(
        string code,
        Dictionary<string, JsonElement> payload,
        CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{code}:add", ct);
        ArgumentNullException.ThrowIfNull(payload);

        var ctx = await LoadPublishedFormContextAsync(code, ct);
        var tenantId = ResolveTenantId();
        var orgId = currentUser.OrgId ?? 0;
        var userId = currentUser.UserId ?? 0;

        var dictValues = await LoadDictValuesAsync(ctx, ct);

        var validated = await LowCodeRuntimeValidator.ValidateAndConvertAsync(
            payload,
            ctx.MainTable,
            ctx.MainColumns,
            ctx.DetailTables,
            ctx.FieldPermissions,
            dictValues,
            (tbl, col, val, excludedIds, innerCt) => ExistsUniqueValueAsync(tbl, col, val, tenantId, excludedIds),
            existingMainId: null,
            existingDetailIdsByTable: null,
            ct);

        var mainId = SnowFlakeSingle.Instance.NextId();
        var now = DateTime.UtcNow;
        var pendingDiffLogs = new List<DiffLogEntry>();

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            try
            {
                // Insert main row
                var mainInsertCols = new List<string>
                {
                    "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted"
                };
                var mainInsertVals = new List<object?>
                {
                    mainId, tenantId, orgId, userId, now, userId, now, 0
                };
                var mainDiffSnapshot = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = mainId,
                    ["tenant_id"] = tenantId,
                    ["org_id"] = orgId,
                    ["created_by"] = userId,
                    ["created_at"] = now,
                    ["updated_by"] = userId,
                    ["updated_at"] = now,
                    ["is_deleted"] = false
                };

                foreach (var col in ctx.MainColumns)
                {
                    if (validated.MainValues.TryGetValue(col.Code, out var val))
                    {
                        mainInsertCols.Add(col.Code);
                        mainInsertVals.Add(val);
                        mainDiffSnapshot[col.Code] = val;
                    }
                }

                await ExecuteInsertAsync(ctx.MainTable.PhysicalName, mainInsertCols, mainInsertVals);

                pendingDiffLogs.Add(BuildDiffLogEntry(
                    tenantId,
                    ctx.MainTable.PhysicalName,
                    mainId.ToString(CultureInfo.InvariantCulture),
                    "Insert",
                    beforeRow: null,
                    afterRow: mainDiffSnapshot,
                    now));

                // Insert detail rows
                foreach (var detailSub in validated.DetailTables)
                {
                    if (detailSub.IsReadOnlyOrHidden || detailSub.Rows.Count == 0)
                        continue;

                    foreach (var detailRow in detailSub.Rows)
                    {
                        var detailId = SnowFlakeSingle.Instance.NextId();
                        var detailCols = new List<string>
                        {
                            "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
                            "main_id", "sort"
                        };
                        var detailVals = new List<object?>
                        {
                            detailId, tenantId, orgId, userId, now, userId, now, 0,
                            mainId, detailRow.Sort
                        };
                        var detailSnapshot = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["id"] = detailId,
                            ["tenant_id"] = tenantId,
                            ["org_id"] = orgId,
                            ["main_id"] = mainId,
                            ["sort"] = detailRow.Sort,
                            ["is_deleted"] = false
                        };

                        foreach (var col in detailSub.ActiveColumns)
                        {
                            if (detailRow.Values.TryGetValue(col.Code, out var val))
                            {
                                detailCols.Add(col.Code);
                                detailVals.Add(val);
                                detailSnapshot[col.Code] = val;
                            }
                        }

                        await ExecuteInsertAsync(detailSub.Table.PhysicalName, detailCols, detailVals);

                        pendingDiffLogs.Add(BuildDiffLogEntry(
                            tenantId,
                            detailSub.Table.PhysicalName,
                            detailId.ToString(CultureInfo.InvariantCulture),
                            "Insert",
                            beforeRow: null,
                            afterRow: detailSnapshot,
                            now));
                    }
                }
            }
            catch (Exception ex) when (IsUniqueConstraintException(ex))
            {
                throw new ValidationException(
                [
                    new FluentValidation.Results.ValidationFailure(string.Empty, "数据唯一性或约束冲突，保存失败")
                ]);
            }
        });

        EnqueueDiffLogs(pendingDiffLogs);
        return new LowCodeCreateResultDto { Id = mainId.ToString(CultureInfo.InvariantCulture) };
    }

    public async Task UpdateAsync(
        string code,
        long id,
        Dictionary<string, JsonElement> payload,
        CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{code}:edit", ct);
        ArgumentNullException.ThrowIfNull(payload);

        var ctx = await LoadPublishedFormContextAsync(code, ct);
        var tenantId = ResolveTenantId();
        var userId = currentUser.UserId ?? 0;
        var orgId = currentUser.OrgId ?? 0;

        var existingMainRow = await QueryMainRowByIdAsync(ctx.MainTable, ctx.MainColumns, id, tenantId, applyDataScope: true)
            ?? throw new BizException("数据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var beforeMainSnapshot = ExtractRawColumnDictionary(existingMainRow, ctx.MainColumns, isDetail: false);

        var existingDetailIdsByTable = new Dictionary<long, HashSet<long>>();
        var beforeDetailSnapshots = new Dictionary<(long TableId, long RowId), Dictionary<string, object?>>();

        foreach (var (detailTable, detailCols) in ctx.DetailTables)
        {
            var detailData = await QueryDetailRowsByMainIdAsync(detailTable, detailCols, id, tenantId);
            var idSet = new HashSet<long>();
            foreach (DataRow row in detailData.Rows)
            {
                var rowId = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                idSet.Add(rowId);
                beforeDetailSnapshots[(detailTable.Id, rowId)] = ExtractRawColumnDictionary(row, detailCols, isDetail: true);
            }
            existingDetailIdsByTable[detailTable.Id] = idSet;
        }

        var dictValues = await LoadDictValuesAsync(ctx, ct);

        var validated = await LowCodeRuntimeValidator.ValidateAndConvertAsync(
            payload,
            ctx.MainTable,
            ctx.MainColumns,
            ctx.DetailTables,
            ctx.FieldPermissions,
            dictValues,
            (tbl, col, val, excludedIds, innerCt) => ExistsUniqueValueAsync(tbl, col, val, tenantId, excludedIds),
            existingMainId: id,
            existingDetailIdsByTable: existingDetailIdsByTable,
            ct);

        var now = DateTime.UtcNow;
        var pendingDiffLogs = new List<DiffLogEntry>();

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            try
            {
                // 1. Update main row
                var updateCols = new List<string> { "updated_by", "updated_at" };
                var updateVals = new List<object?> { userId, now };
                var afterMainSnapshot = new Dictionary<string, object?>(beforeMainSnapshot, StringComparer.Ordinal)
                {
                    ["updated_by"] = userId,
                    ["updated_at"] = now
                };

                foreach (var col in validated.EditableMainColumns)
                {
                    if (validated.MainValues.TryGetValue(col.Code, out var val))
                    {
                        updateCols.Add(col.Code);
                        updateVals.Add(val);
                        afterMainSnapshot[col.Code] = val;
                    }
                }

                await ExecuteUpdateMainByIdAsync(ctx.MainTable.PhysicalName, id, tenantId, updateCols, updateVals);

                pendingDiffLogs.Add(BuildDiffLogEntry(
                    tenantId,
                    ctx.MainTable.PhysicalName,
                    id.ToString(CultureInfo.InvariantCulture),
                    "Update",
                    beforeMainSnapshot,
                    afterMainSnapshot,
                    now));

                // 2. Reconcile each detail table: soft-delete missing -> update existing -> insert new
                foreach (var detailSub in validated.DetailTables)
                {
                    if (detailSub.IsReadOnlyOrHidden)
                        continue;

                    if (detailSub.DeletedRowIds.Count > 0)
                    {
                        await ExecuteSoftDeleteByIdsAsync(
                            detailSub.Table.PhysicalName,
                            detailSub.DeletedRowIds,
                            tenantId,
                            userId,
                            now,
                            extraMainId: id);

                        foreach (var deletedId in detailSub.DeletedRowIds)
                        {
                            beforeDetailSnapshots.TryGetValue((detailSub.Table.Id, deletedId), out var beforeDetail);
                            var afterDeleted = beforeDetail is not null
                                ? new Dictionary<string, object?>(beforeDetail, StringComparer.Ordinal) { ["is_deleted"] = true, ["updated_by"] = userId, ["updated_at"] = now }
                                : null;

                            pendingDiffLogs.Add(BuildDiffLogEntry(
                                tenantId,
                                detailSub.Table.PhysicalName,
                                deletedId.ToString(CultureInfo.InvariantCulture),
                                "Delete",
                                beforeDetail,
                                afterDeleted,
                                now));
                        }
                    }

                    foreach (var detailRow in detailSub.Rows)
                    {
                        if (detailRow.ExistingId.HasValue)
                        {
                            var detailId = detailRow.ExistingId.Value;
                            beforeDetailSnapshots.TryGetValue((detailSub.Table.Id, detailId), out var beforeDetail);
                            var afterDetail = beforeDetail is not null
                                ? new Dictionary<string, object?>(beforeDetail, StringComparer.Ordinal)
                                : new Dictionary<string, object?>(StringComparer.Ordinal);

                            var dCols = new List<string> { "sort", "updated_by", "updated_at" };
                            var dVals = new List<object?> { detailRow.Sort, userId, now };
                            afterDetail["sort"] = detailRow.Sort;
                            afterDetail["updated_by"] = userId;
                            afterDetail["updated_at"] = now;

                            foreach (var col in detailSub.EditableColumns)
                            {
                                if (detailRow.Values.TryGetValue(col.Code, out var val))
                                {
                                    dCols.Add(col.Code);
                                    dVals.Add(val);
                                    afterDetail[col.Code] = val;
                                }
                            }

                            await ExecuteUpdateDetailByIdAsync(
                                detailSub.Table.PhysicalName,
                                detailId,
                                id,
                                tenantId,
                                dCols,
                                dVals);

                            pendingDiffLogs.Add(BuildDiffLogEntry(
                                tenantId,
                                detailSub.Table.PhysicalName,
                                detailId.ToString(CultureInfo.InvariantCulture),
                                "Update",
                                beforeDetail,
                                afterDetail,
                                now));
                        }
                        else
                        {
                            var detailId = SnowFlakeSingle.Instance.NextId();
                            var dCols = new List<string>
                            {
                                "id", "tenant_id", "org_id", "created_by", "created_at", "updated_by", "updated_at", "is_deleted",
                                "main_id", "sort"
                            };
                            var dVals = new List<object?>
                            {
                                detailId, tenantId, orgId, userId, now, userId, now, 0,
                                id, detailRow.Sort
                            };
                            var afterDetail = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["id"] = detailId,
                                ["tenant_id"] = tenantId,
                                ["org_id"] = orgId,
                                ["main_id"] = id,
                                ["sort"] = detailRow.Sort,
                                ["is_deleted"] = false
                            };

                            foreach (var col in detailSub.ActiveColumns)
                            {
                                if (detailRow.Values.TryGetValue(col.Code, out var val))
                                {
                                    dCols.Add(col.Code);
                                    dVals.Add(val);
                                    afterDetail[col.Code] = val;
                                }
                            }

                            await ExecuteInsertAsync(detailSub.Table.PhysicalName, dCols, dVals);

                            pendingDiffLogs.Add(BuildDiffLogEntry(
                                tenantId,
                                detailSub.Table.PhysicalName,
                                detailId.ToString(CultureInfo.InvariantCulture),
                                "Insert",
                                beforeRow: null,
                                afterRow: afterDetail,
                                now));
                        }
                    }
                }
            }
            catch (Exception ex) when (IsUniqueConstraintException(ex))
            {
                throw new ValidationException(
                [
                    new FluentValidation.Results.ValidationFailure(string.Empty, "数据唯一性或约束冲突，更新失败")
                ]);
            }
        });

        EnqueueDiffLogs(pendingDiffLogs);
    }

    public async Task DeleteAsync(string code, LowCodeDeleteRequest request, CancellationToken ct = default)
    {
        await EnsurePermissionAsync($"lc:{code}:delete", ct);

        var ids = request?.Ids?
            .Where(id => id > 0)
            .Distinct()
            .ToArray() ?? [];

        if (ids.Length == 0)
        {
            throw new BizException("请选择要删除的数据");
        }

        var ctx = await LoadPublishedFormContextAsync(code, ct);
        var tenantId = ResolveTenantId();
        var userId = currentUser.UserId ?? 0;
        var now = DateTime.UtcNow;
        var pendingDiffLogs = new List<DiffLogEntry>();

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            var matchedMainData = await QueryMainRowsByIdsAsync(ctx.MainTable, ctx.MainColumns, ids, tenantId, applyDataScope: true);
            if (matchedMainData.Rows.Count == 0)
            {
                throw new BizException("数据不存在或无权删除", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
            }

            var authorizedMainIds = new List<long>(matchedMainData.Rows.Count);
            foreach (DataRow row in matchedMainData.Rows)
            {
                var mainId = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                authorizedMainIds.Add(mainId);

                var beforeMain = ExtractRawColumnDictionary(row, ctx.MainColumns, isDetail: false);
                var afterMain = new Dictionary<string, object?>(beforeMain, StringComparer.Ordinal)
                {
                    ["is_deleted"] = true,
                    ["updated_by"] = userId,
                    ["updated_at"] = now
                };

                pendingDiffLogs.Add(BuildDiffLogEntry(
                    tenantId,
                    ctx.MainTable.PhysicalName,
                    mainId.ToString(CultureInfo.InvariantCulture),
                    "Delete",
                    beforeMain,
                    afterMain,
                    now));
            }

            await ExecuteSoftDeleteByIdsAsync(
                ctx.MainTable.PhysicalName,
                authorizedMainIds,
                tenantId,
                userId,
                now);

            foreach (var (detailTable, detailCols) in ctx.DetailTables)
            {
                var detailData = await QueryDetailRowsByMainIdsAsync(detailTable, detailCols, authorizedMainIds, tenantId);
                if (detailData.Rows.Count == 0)
                    continue;

                var detailIds = new List<long>(detailData.Rows.Count);
                foreach (DataRow row in detailData.Rows)
                {
                    var detailId = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                    detailIds.Add(detailId);

                    var beforeDetail = ExtractRawColumnDictionary(row, detailCols, isDetail: true);
                    var afterDetail = new Dictionary<string, object?>(beforeDetail, StringComparer.Ordinal)
                    {
                        ["is_deleted"] = true,
                        ["updated_by"] = userId,
                        ["updated_at"] = now
                    };

                    pendingDiffLogs.Add(BuildDiffLogEntry(
                        tenantId,
                        detailTable.PhysicalName,
                        detailId.ToString(CultureInfo.InvariantCulture),
                        "Delete",
                        beforeDetail,
                        afterDetail,
                        now));
                }

                await ExecuteSoftDeleteByIdsAsync(
                    detailTable.PhysicalName,
                    detailIds,
                    tenantId,
                    userId,
                    now);
            }
        });

        EnqueueDiffLogs(pendingDiffLogs);
    }

    private async Task EnsurePermissionAsync(string permissionCode, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        }

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return;

        var tenantId = ResolveTenantId();
        var permissions = await permissionProvider.GetPermissionsAsync(currentUser.UserId.Value, tenantId, ct);
        if (!permissions.Contains(permissionCode))
        {
            throw new BizException("没有访问权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    private async Task<PublishedFormContext> LoadPublishedFormContextAsync(string code, CancellationToken ct)
    {
        if (!LowCodeMetaValidator.IsValidCode(code))
        {
            throw new BizException($"低代码表单 '{code}' 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var form = await db.Queryable<LcForm>()
            .Where(f => f.Code == code && f.Status == LcFormStatus.Published)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码表单 '{code}' 不存在或未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var tables = await db.Queryable<LcTable>()
            .Where(t => t.FormId == form.Id && t.Status == LcMetaStatus.Active)
            .OrderBy(t => t.Sort)
            .ToListAsync(ct);

        var mainTable = tables.FirstOrDefault(t => t.Role == LcTableRole.Main)
            ?? throw new BizException("表单主表元数据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        ValidateSafeIdent(mainTable.PhysicalName);

        var tableIds = tables.Select(t => t.Id).ToList();
        var allColumns = tableIds.Count > 0
            ? await db.Queryable<LcColumn>()
                .Where(c => tableIds.Contains(c.TableId) && c.Status == LcMetaStatus.Active)
                .OrderBy(c => c.Sort)
                .ToListAsync(ct)
            : [];

        foreach (var col in allColumns)
        {
            ValidateSafeIdent(col.Code);
        }

        var colsByTable = allColumns
            .GroupBy(c => c.TableId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<LcColumn>)g.ToList());

        var mainCols = colsByTable.GetValueOrDefault(mainTable.Id, []);
        var detailTables = new List<(LcTable Table, IReadOnlyList<LcColumn> Columns)>();

        foreach (var tbl in tables.Where(t => t.Role == LcTableRole.Detail).OrderBy(t => t.Sort))
        {
            ValidateSafeIdent(tbl.PhysicalName);
            detailTables.Add((tbl, colsByTable.GetValueOrDefault(tbl.Id, [])));
        }

        var mainListFlags = ParseMainListFlags(form.DesignJson, form.ListJson);
        var tenantId = ResolveTenantId();
        var userId = currentUser.UserId ?? 0;
        var fieldPerms = await fieldPermissionProvider.GetFieldPermissionsAsync(form.Id, userId, tenantId, ct);

        return new PublishedFormContext(form, mainTable, mainCols, detailTables, mainListFlags, fieldPerms);
    }

    private static Dictionary<string, FieldListFlags> ParseMainListFlags(string designJson, string? listJson)
    {
        var flags = new Dictionary<string, FieldListFlags>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(designJson))
        {
            try
            {
                var design = JsonSerializer.Deserialize<FormDesignModel>(designJson, JsonOptions);
                if (design?.Main?.Fields is not null)
                {
                    foreach (var f in design.Main.Fields)
                    {
                        if (string.IsNullOrWhiteSpace(f.Code))
                            continue;

                        flags[f.Code] = new FieldListFlags(
                            Show: f.List?.Show ?? false,
                            Search: f.List?.Search ?? false,
                            Sortable: f.List?.Sortable ?? false,
                            Width: f.List?.Width);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed design json fallback
            }
        }

        if (!string.IsNullOrWhiteSpace(listJson))
        {
            try
            {
                var listCfg = JsonSerializer.Deserialize<ListConfigJsonModel>(listJson, JsonOptions);
                if (listCfg?.Columns is not null)
                {
                    foreach (var col in listCfg.Columns)
                    {
                        if (string.IsNullOrWhiteSpace(col.Code))
                            continue;

                        flags.TryGetValue(col.Code, out var existing);
                        flags[col.Code] = new FieldListFlags(
                            Show: true,
                            Search: col.Search || (existing?.Search ?? false),
                            Sortable: col.Sortable || (existing?.Sortable ?? false),
                            Width: col.Width ?? existing?.Width);
                    }
                }

                if (listCfg?.SearchFields is not null)
                {
                    foreach (var sf in listCfg.SearchFields)
                    {
                        if (string.IsNullOrWhiteSpace(sf.Code))
                            continue;

                        flags.TryGetValue(sf.Code, out var existing);
                        flags[sf.Code] = new FieldListFlags(
                            Show: existing?.Show ?? false,
                            Search: true,
                            Sortable: existing?.Sortable ?? false,
                            Width: existing?.Width);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed list json fallback
            }
        }

        return flags;
    }

    private static LowCodeRuntimeTableMetaDto MapTableMetaDto(
        LcTable table,
        IReadOnlyList<LcColumn> columns,
        IReadOnlyDictionary<string, FieldListFlags>? listFlags) => new()
    {
        Id = table.Id,
        Role = table.Role,
        Code = table.Code,
        PhysicalName = table.PhysicalName,
        Name = table.Name,
        Sort = table.Sort,
        Columns = columns.Select(c =>
        {
            FieldListFlags? lf = null;
            listFlags?.TryGetValue(c.Code, out lf);
            return new LowCodeRuntimeColumnMetaDto
            {
                Id = c.Id,
                Code = c.Code,
                Name = c.Name,
                DataType = c.DataType,
                Length = c.Length,
                Precision = c.Precision,
                Scale = c.Scale,
                Required = c.Required,
                Unique = c.Unique,
                DefaultValue = c.DefaultValue,
                DictCode = c.DictCode,
                Sort = c.Sort,
                ListShow = lf?.Show ?? false,
                ListSearch = lf?.Search ?? false,
                ListSortable = lf?.Sortable ?? false,
                ListWidth = lf?.Width
            };
        }).ToList()
    };

    private async Task<Dictionary<string, HashSet<string>>> LoadDictValuesAsync(
        PublishedFormContext ctx,
        CancellationToken ct)
    {
        var dictCodes = ctx.MainColumns
            .Concat(ctx.DetailTables.SelectMany(d => d.Columns))
            .Where(c => c.DataType == "dict" && !string.IsNullOrWhiteSpace(c.DictCode))
            .Select(c => c.DictCode!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (dictCodes.Count == 0)
            return result;

        var types = await db.Queryable<SysDictType>()
            .Where(t => dictCodes.Contains(t.Code) && t.Status == 1)
            .ToListAsync(ct);

        if (types.Count == 0)
            return result;

        var typeIds = types.Select(t => t.Id).ToList();
        var dataRows = await db.Queryable<SysDictData>()
            .Where(d => typeIds.Contains(d.DictTypeId) && d.Status == 1)
            .ToListAsync(ct);

        var valuesByTypeId = dataRows
            .GroupBy(d => d.DictTypeId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.Value).ToHashSet(StringComparer.Ordinal));

        foreach (var dictType in types)
        {
            if (valuesByTypeId.TryGetValue(dictType.Id, out var set))
            {
                result[dictType.Code] = set;
            }
            else
            {
                result[dictType.Code] = new HashSet<string>(StringComparer.Ordinal);
            }
        }

        return result;
    }

    private async Task<bool> ExistsUniqueValueAsync(
        LcTable table,
        LcColumn col,
        object value,
        long tenantId,
        IReadOnlyCollection<long> excludedIds)
    {
        var parameters = new List<SugarParameter>();
        var pIdx = 0;

        var whereParts = new List<string>
        {
            $"{QuoteIdent("is_deleted")} = 0",
            $"{QuoteIdent("tenant_id")} = {AddParam(parameters, ref pIdx, tenantId)}",
            $"{QuoteIdent(col.Code)} = {AddParam(parameters, ref pIdx, value)}"
        };

        if (excludedIds.Count > 0)
        {
            var idPlaceholders = excludedIds
                .Select(exId => AddParam(parameters, ref pIdx, exId))
                .ToArray();
            whereParts.Add($"{QuoteIdent("id")} NOT IN ({string.Join(", ", idPlaceholders)})");
        }

        var sql = $"SELECT COUNT(1) FROM {QuoteIdent(table.PhysicalName)} WHERE {string.Join(" AND ", whereParts)}";
        var count = Convert.ToInt32(await db.Ado.GetScalarAsync(sql, CloneParameters(parameters)) ?? 0, CultureInfo.InvariantCulture);
        return count > 0;
    }

    private void AppendFilterCondition(
        LcColumn col,
        JsonElement filterVal,
        List<string> whereClauses,
        List<SugarParameter> parameters,
        ref int pIdx)
    {
        var quotedCol = QuoteIdent(col.Code);

        if (filterVal.ValueKind == JsonValueKind.Array && col.DataType is "date" or "datetime" or "int" or "decimal")
        {
            var items = filterVal.EnumerateArray().ToList();
            if (items.Count >= 1 && items[0].ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
            {
                var startVal = LowCodeRuntimeValidator.ConvertFilterScalar(col, items[0]);
                if (startVal is not null)
                {
                    whereClauses.Add($"{quotedCol} >= {AddParam(parameters, ref pIdx, startVal)}");
                }
            }

            if (items.Count >= 2 && items[1].ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
            {
                var endVal = LowCodeRuntimeValidator.ConvertFilterScalar(col, items[1]);
                if (endVal is not null)
                {
                    if (col.DataType == "datetime" && endVal is DateTime dt && dt.TimeOfDay == TimeSpan.Zero)
                    {
                        endVal = dt.AddDays(1).AddTicks(-1);
                    }
                    whereClauses.Add($"{quotedCol} <= {AddParam(parameters, ref pIdx, endVal)}");
                }
            }

            return;
        }

        if (col.DataType is "string" or "text")
        {
            var str = filterVal.ValueKind == JsonValueKind.String
                ? filterVal.GetString()
                : filterVal.GetRawText();

            if (!string.IsNullOrWhiteSpace(str))
            {
                var pName = AddParam(parameters, ref pIdx, $"%{str.Trim()}%");
                whereClauses.Add($"{quotedCol} LIKE {pName}");
            }
            return;
        }

        var scalarVal = LowCodeRuntimeValidator.ConvertFilterScalar(col, filterVal);
        if (scalarVal is not null)
        {
            whereClauses.Add($"{quotedCol} = {AddParam(parameters, ref pIdx, scalarVal)}");
        }
    }

    private string BuildDataScopePredicate(List<SugarParameter> parameters, ref int pIdx)
    {
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return string.Empty;

        var scope = dataScopeContext.Current;
        if (scope.IsAll)
            return string.Empty;

        var clauses = new List<string>(2);
        if (scope.AllowedOrgIds.Count > 0)
        {
            var orgParams = new List<string>(scope.AllowedOrgIds.Count);
            foreach (var orgId in scope.AllowedOrgIds)
            {
                orgParams.Add(AddParam(parameters, ref pIdx, orgId));
            }
            clauses.Add($"{QuoteIdent("org_id")} IN ({string.Join(", ", orgParams)})");
        }

        if (scope.IncludeSelf && currentUser.UserId.HasValue)
        {
            clauses.Add($"{QuoteIdent("created_by")} = {AddParam(parameters, ref pIdx, currentUser.UserId.Value)}");
        }

        return clauses.Count == 0
            ? "1 = 0"
            : $"({string.Join(" OR ", clauses)})";
    }

    private async Task<DataRow?> QueryMainRowByIdAsync(
        LcTable mainTable,
        IReadOnlyList<LcColumn> columns,
        long id,
        long tenantId,
        bool applyDataScope)
    {
        var parameters = new List<SugarParameter>();
        var pIdx = 0;

        var whereParts = new List<string>
        {
            $"{QuoteIdent("id")} = {AddParam(parameters, ref pIdx, id)}",
            $"{QuoteIdent("is_deleted")} = 0",
            $"{QuoteIdent("tenant_id")} = {AddParam(parameters, ref pIdx, tenantId)}"
        };

        if (applyDataScope)
        {
            var ds = BuildDataScopePredicate(parameters, ref pIdx);
            if (!string.IsNullOrEmpty(ds))
                whereParts.Add(ds);
        }

        var selectCols = BuildMainSelectColumnList(columns);
        var sql = $"SELECT {selectCols} FROM {QuoteIdent(mainTable.PhysicalName)} WHERE {string.Join(" AND ", whereParts)}";
        var dt = await db.Ado.GetDataTableAsync(sql, CloneParameters(parameters));
        return dt.Rows.Count > 0 ? dt.Rows[0] : null;
    }

    private async Task<DataTable> QueryMainRowsByIdsAsync(
        LcTable mainTable,
        IReadOnlyList<LcColumn> columns,
        IReadOnlyCollection<long> ids,
        long tenantId,
        bool applyDataScope)
    {
        var parameters = new List<SugarParameter>();
        var pIdx = 0;

        var idParams = ids.Select(id => AddParam(parameters, ref pIdx, id)).ToArray();
        var whereParts = new List<string>
        {
            $"{QuoteIdent("id")} IN ({string.Join(", ", idParams)})",
            $"{QuoteIdent("is_deleted")} = 0",
            $"{QuoteIdent("tenant_id")} = {AddParam(parameters, ref pIdx, tenantId)}"
        };

        if (applyDataScope)
        {
            var ds = BuildDataScopePredicate(parameters, ref pIdx);
            if (!string.IsNullOrEmpty(ds))
                whereParts.Add(ds);
        }

        var selectCols = BuildMainSelectColumnList(columns);
        var sql = $"SELECT {selectCols} FROM {QuoteIdent(mainTable.PhysicalName)} WHERE {string.Join(" AND ", whereParts)}";
        return await db.Ado.GetDataTableAsync(sql, CloneParameters(parameters));
    }

    private async Task<DataTable> QueryDetailRowsByMainIdAsync(
        LcTable detailTable,
        IReadOnlyList<LcColumn> columns,
        long mainId,
        long tenantId)
    {
        var parameters = new List<SugarParameter>();
        var pIdx = 0;

        var whereSql =
            $"{QuoteIdent("main_id")} = {AddParam(parameters, ref pIdx, mainId)} AND " +
            $"{QuoteIdent("is_deleted")} = 0 AND " +
            $"{QuoteIdent("tenant_id")} = {AddParam(parameters, ref pIdx, tenantId)}";

        var selectCols = BuildDetailSelectColumnList(columns);
        var sql =
            $"SELECT {selectCols} FROM {QuoteIdent(detailTable.PhysicalName)} WHERE {whereSql} " +
            $"ORDER BY {QuoteIdent("sort")} ASC, {QuoteIdent("id")} ASC";

        return await db.Ado.GetDataTableAsync(sql, CloneParameters(parameters));
    }

    private async Task<DataTable> QueryDetailRowsByMainIdsAsync(
        LcTable detailTable,
        IReadOnlyList<LcColumn> columns,
        IReadOnlyCollection<long> mainIds,
        long tenantId)
    {
        var parameters = new List<SugarParameter>();
        var pIdx = 0;

        var mainIdParams = mainIds.Select(id => AddParam(parameters, ref pIdx, id)).ToArray();
        var whereSql =
            $"{QuoteIdent("main_id")} IN ({string.Join(", ", mainIdParams)}) AND " +
            $"{QuoteIdent("is_deleted")} = 0 AND " +
            $"{QuoteIdent("tenant_id")} = {AddParam(parameters, ref pIdx, tenantId)}";

        var selectCols = BuildDetailSelectColumnList(columns);
        var sql =
            $"SELECT {selectCols} FROM {QuoteIdent(detailTable.PhysicalName)} WHERE {whereSql} " +
            $"ORDER BY {QuoteIdent("sort")} ASC, {QuoteIdent("id")} ASC";

        return await db.Ado.GetDataTableAsync(sql, CloneParameters(parameters));
    }

    private async Task ExecuteInsertAsync(
        string physicalTableName,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?> values)
    {
        var parameters = new List<SugarParameter>(columns.Count);
        var pIdx = 0;
        var quotedCols = columns.Select(QuoteIdent).ToArray();
        var paramNames = values.Select(v => AddParam(parameters, ref pIdx, v)).ToArray();

        var sql =
            $"INSERT INTO {QuoteIdent(physicalTableName)} ({string.Join(", ", quotedCols)}) " +
            $"VALUES ({string.Join(", ", paramNames)})";

        await db.Ado.ExecuteCommandAsync(sql, CloneParameters(parameters));
    }

    private async Task ExecuteUpdateMainByIdAsync(
        string physicalTableName,
        long id,
        long tenantId,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?> values)
    {
        var parameters = new List<SugarParameter>(columns.Count + 2);
        var pIdx = 0;

        var setClauses = new List<string>(columns.Count);
        for (var i = 0; i < columns.Count; i++)
        {
            setClauses.Add($"{QuoteIdent(columns[i])} = {AddParam(parameters, ref pIdx, values[i])}");
        }

        var idParam = AddParam(parameters, ref pIdx, id);
        var tenantParam = AddParam(parameters, ref pIdx, tenantId);

        var sql =
            $"UPDATE {QuoteIdent(physicalTableName)} SET {string.Join(", ", setClauses)} " +
            $"WHERE {QuoteIdent("id")} = {idParam} AND {QuoteIdent("tenant_id")} = {tenantParam} AND {QuoteIdent("is_deleted")} = 0";

        await db.Ado.ExecuteCommandAsync(sql, CloneParameters(parameters));
    }

    private async Task ExecuteUpdateDetailByIdAsync(
        string physicalTableName,
        long detailId,
        long mainId,
        long tenantId,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?> values)
    {
        var parameters = new List<SugarParameter>(columns.Count + 3);
        var pIdx = 0;

        var setClauses = new List<string>(columns.Count);
        for (var i = 0; i < columns.Count; i++)
        {
            setClauses.Add($"{QuoteIdent(columns[i])} = {AddParam(parameters, ref pIdx, values[i])}");
        }

        var idParam = AddParam(parameters, ref pIdx, detailId);
        var mainIdParam = AddParam(parameters, ref pIdx, mainId);
        var tenantParam = AddParam(parameters, ref pIdx, tenantId);

        var sql =
            $"UPDATE {QuoteIdent(physicalTableName)} SET {string.Join(", ", setClauses)} " +
            $"WHERE {QuoteIdent("id")} = {idParam} AND {QuoteIdent("main_id")} = {mainIdParam} " +
            $"AND {QuoteIdent("tenant_id")} = {tenantParam} AND {QuoteIdent("is_deleted")} = 0";

        await db.Ado.ExecuteCommandAsync(sql, CloneParameters(parameters));
    }

    private async Task ExecuteSoftDeleteByIdsAsync(
        string physicalTableName,
        IReadOnlyCollection<long> ids,
        long tenantId,
        long updatedBy,
        DateTime updatedAt,
        long? extraMainId = null)
    {
        if (ids.Count == 0)
            return;

        var parameters = new List<SugarParameter>(ids.Count + 4);
        var pIdx = 0;

        var updatedByParam = AddParam(parameters, ref pIdx, updatedBy);
        var updatedAtParam = AddParam(parameters, ref pIdx, updatedAt);
        var idParams = ids.Select(id => AddParam(parameters, ref pIdx, id)).ToArray();
        var tenantParam = AddParam(parameters, ref pIdx, tenantId);

        var whereParts = new List<string>
        {
            $"{QuoteIdent("id")} IN ({string.Join(", ", idParams)})",
            $"{QuoteIdent("tenant_id")} = {tenantParam}",
            $"{QuoteIdent("is_deleted")} = 0"
        };

        if (extraMainId.HasValue)
        {
            whereParts.Add($"{QuoteIdent("main_id")} = {AddParam(parameters, ref pIdx, extraMainId.Value)}");
        }

        var sql =
            $"UPDATE {QuoteIdent(physicalTableName)} " +
            $"SET {QuoteIdent("is_deleted")} = 1, {QuoteIdent("updated_by")} = {updatedByParam}, {QuoteIdent("updated_at")} = {updatedAtParam} " +
            $"WHERE {string.Join(" AND ", whereParts)}";

        await db.Ado.ExecuteCommandAsync(sql, CloneParameters(parameters));
    }

    private string BuildMainSelectColumnList(IReadOnlyList<LcColumn> columns)
    {
        var cols = new List<string>(6 + columns.Count)
        {
            QuoteIdent("id"),
            QuoteIdent("tenant_id"),
            QuoteIdent("org_id"),
            QuoteIdent("created_by"),
            QuoteIdent("created_at"),
            QuoteIdent("updated_at")
        };

        foreach (var col in columns)
        {
            cols.Add(QuoteIdent(col.Code));
        }

        return string.Join(", ", cols);
    }

    private string BuildDetailSelectColumnList(IReadOnlyList<LcColumn> columns)
    {
        var cols = new List<string>(8 + columns.Count)
        {
            QuoteIdent("id"),
            QuoteIdent("tenant_id"),
            QuoteIdent("org_id"),
            QuoteIdent("main_id"),
            QuoteIdent("sort"),
            QuoteIdent("created_by"),
            QuoteIdent("created_at"),
            QuoteIdent("updated_at")
        };

        foreach (var col in columns)
        {
            cols.Add(QuoteIdent(col.Code));
        }

        return string.Join(", ", cols);
    }

    private string BuildPagedSelectSql(
        string selectCols,
        string physicalMain,
        string whereSql,
        string orderBySql,
        string limitParam,
        string offsetParam)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.SqlServer)
        {
            return $"SELECT {selectCols} FROM {physicalMain} WHERE {whereSql} " +
                   $"ORDER BY {orderBySql} OFFSET {offsetParam} ROWS FETCH NEXT {limitParam} ROWS ONLY";
        }

        return $"SELECT {selectCols} FROM {physicalMain} WHERE {whereSql} " +
               $"ORDER BY {orderBySql} LIMIT {limitParam} OFFSET {offsetParam}";
    }

    private static Dictionary<string, object?> MapMainDataRow(DataRow row, IReadOnlyList<LcColumn> columns)
    {
        var dict = new Dictionary<string, object?>(4 + columns.Count, StringComparer.Ordinal)
        {
            ["id"] = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ["orgId"] = Convert.ToInt64(row["org_id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ["createdAt"] = NormalizeDbDateTime(row["created_at"]),
            ["updatedAt"] = NormalizeDbDateTime(row["updated_at"])
        };

        foreach (var col in columns)
        {
            dict[col.Code] = NormalizeDbValue(row[col.Code], col.DataType);
        }

        return dict;
    }

    private static Dictionary<string, object?> MapDetailDataRow(DataRow row, IReadOnlyList<LcColumn> columns)
    {
        var dict = new Dictionary<string, object?>(3 + columns.Count, StringComparer.Ordinal)
        {
            ["id"] = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ["mainId"] = Convert.ToInt64(row["main_id"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            ["sort"] = Convert.ToInt32(row["sort"], CultureInfo.InvariantCulture)
        };

        foreach (var col in columns)
        {
            dict[col.Code] = NormalizeDbValue(row[col.Code], col.DataType);
        }

        return dict;
    }

    private static Dictionary<string, object?> ExtractRawColumnDictionary(
        DataRow row,
        IReadOnlyList<LcColumn> columns,
        bool isDetail)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture),
            ["tenant_id"] = Convert.ToInt64(row["tenant_id"], CultureInfo.InvariantCulture),
            ["org_id"] = Convert.ToInt64(row["org_id"], CultureInfo.InvariantCulture),
            ["created_by"] = Convert.ToInt64(row["created_by"], CultureInfo.InvariantCulture),
            ["created_at"] = NormalizeDbDateTime(row["created_at"]),
            ["updated_at"] = NormalizeDbDateTime(row["updated_at"]),
            ["is_deleted"] = false
        };

        if (isDetail)
        {
            dict["main_id"] = Convert.ToInt64(row["main_id"], CultureInfo.InvariantCulture);
            dict["sort"] = Convert.ToInt32(row["sort"], CultureInfo.InvariantCulture);
        }

        foreach (var col in columns)
        {
            dict[col.Code] = NormalizeDbValue(row[col.Code], col.DataType);
        }

        return dict;
    }

    private static object? NormalizeDbValue(object? raw, string dataType)
    {
        if (raw is null || raw == DBNull.Value)
            return null;

        return dataType switch
        {
            "int" => Convert.ToInt32(raw, CultureInfo.InvariantCulture),
            "decimal" => Convert.ToDecimal(raw, CultureInfo.InvariantCulture),
            "bool" => raw switch
            {
                bool b => b,
                string s when bool.TryParse(s, out var bs) => bs,
                _ => Convert.ToInt64(raw, CultureInfo.InvariantCulture) != 0
            },
            "date" => raw switch
            {
                DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                    => parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => Convert.ToString(raw, CultureInfo.InvariantCulture)
            },
            "datetime" => NormalizeDbDateTime(raw),
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture)
        };
    }

    private static object? NormalizeDbDateTime(object? raw)
    {
        if (raw is null || raw == DBNull.Value)
            return null;

        if (raw is DateTime dt)
            return dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt;

        if (raw is string s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return parsed.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc) : parsed;

        return raw;
    }

    private DiffLogEntry BuildDiffLogEntry(
        long tenantId,
        string tableName,
        string primaryKey,
        string diffType,
        IReadOnlyDictionary<string, object?>? beforeRow,
        IReadOnlyDictionary<string, object?>? afterRow,
        DateTime now) => new()
    {
        TenantId = tenantId,
        TableName = tableName,
        PrimaryKey = primaryKey,
        DiffType = diffType,
        BeforeJson = LogSanitizer.SanitizeDictionary(beforeRow),
        AfterJson = LogSanitizer.SanitizeDictionary(afterRow),
        OperatorId = currentUser.UserId,
        OperatorAccount = currentUser.Account,
        CreatedAt = now
    };

    private void EnqueueDiffLogs(IReadOnlyList<DiffLogEntry> entries)
    {
        foreach (var entry in entries)
        {
            logQueue.Enqueue(entry);
        }
    }

    private string QuoteIdent(string ident)
    {
        ValidateSafeIdent(ident);
        return db.CurrentConnectionConfig.DbType switch
        {
            DbType.MySql or DbType.MySqlConnector => $"`{ident}`",
            DbType.SqlServer => $"[{ident}]",
            _ => $"\"{ident}\""
        };
    }

    private static void ValidateSafeIdent(string ident)
    {
        if (string.IsNullOrWhiteSpace(ident) || !SafeIdentRegex().IsMatch(ident))
        {
            throw new InvalidOperationException($"Invalid low-code SQL identifier '{ident}'.");
        }
    }

    private static bool IsUniqueConstraintException(Exception ex)
        => ex is SqliteException { SqliteErrorCode: 19 }
           || ex.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static string AddParam(List<SugarParameter> parameters, ref int index, object? value)
    {
        var name = $"@p{index++}";
        parameters.Add(new SugarParameter(name, value ?? DBNull.Value));
        return name;
    }

    private static SugarParameter[] CloneParameters(IReadOnlyList<SugarParameter> parameters)
    {
        var cloned = new SugarParameter[parameters.Count];
        for (var i = 0; i < parameters.Count; i++)
        {
            cloned[i] = new SugarParameter(parameters[i].ParameterName, parameters[i].Value);
        }
        return cloned;
    }
}
