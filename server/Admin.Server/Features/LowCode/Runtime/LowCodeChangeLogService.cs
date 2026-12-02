using System.Collections.Concurrent;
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
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Dicts.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码字段级变更异动记录写入器接口（供运行时写操作在同一事务中记录字段差异）。
/// </summary>
public interface ILowCodeChangeLogRecorder
{
    /// <summary>解析操作人显示姓名（查询 <c>SysUser.Name</c>，不存在时回退 <paramref name="fallbackAccount"/>）。</summary>
    Task<string> ResolveOperatorNameAsync(long userId, string? fallbackAccount, CancellationToken ct = default);

    /// <summary>一次性加载页面配置中涉及的字典数据源标签映射（<c>dictCode -&gt; (value -&gt; label)</c>）。</summary>
    Task<IReadOnlyDictionary<string, Dictionary<string, string>>> LoadDictLabelMapsAsync(
        PageConfig config,
        CancellationToken ct = default);

    /// <summary>在当前数据库事务中持久化异动日志条目。</summary>
    Task RecordEntriesAsync(IReadOnlyList<LcChangeLog> entries, CancellationToken ct = default);

    /// <summary>对比前后字段字典并生成归一化后的字段变更明细（自动填充布尔/选项/字典展示值）。</summary>
    List<FieldChangeItem> BuildFieldChanges(
        IReadOnlyList<FieldConfig> fields,
        string pathPrefix,
        IReadOnlyDictionary<string, object?>? beforeValues,
        IReadOnlyDictionary<string, object?>? afterValues,
        string diffType,
        IReadOnlyDictionary<string, Dictionary<string, string>>? dictLabelMaps = null,
        int? rowNo = null);

    /// <summary>构建单据审核状态变更条目（<c>header.doc_status</c>）。</summary>
    FieldChangeItem BuildStatusChangeItem(int fromStatus, int toStatus);
}

/// <summary>
/// 低代码字段级变更异动日志查询服务接口。
/// </summary>
public interface ILowCodeChangeLogService
{
    /// <summary>查询指定单据的字段级变更异动记录（校验权限与数据归属，按批次倒序分页并裁剪 Hidden 字段）。</summary>
    Task<ChangeLogPageResult> GetRecordChangeLogsAsync(
        string code,
        long recordId,
        ChangeLogQueryRequest request,
        CancellationToken ct = default);

    /// <summary>按页面维度分页查询字段级变更异动记录（受 DataScope 与 Hidden 字段权限约束）。</summary>
    Task<ChangeLogPageResult> GetPageChangeLogsAsync(
        string code,
        ChangeLogQueryRequest request,
        CancellationToken ct = default);
}

/// <summary>
/// 低代码字段级变更异动日志服务实现，同时承担事务内写入与权限裁剪查询职责。
/// </summary>
public sealed class LowCodeChangeLogService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IPermissionProvider permissionProvider,
    IFieldPermissionProvider fieldPermissionProvider,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ILowCodeChangeLogRecorder, ILowCodeChangeLogService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly ConcurrentDictionary<string, byte> InitializedConnections = new(StringComparer.Ordinal);

    public async Task<string> ResolveOperatorNameAsync(
        long userId,
        string? fallbackAccount,
        CancellationToken ct = default)
    {
        var fallback = fallbackAccount ?? string.Empty;
        if (userId <= 0)
            return fallback;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .Select(u => new { u.Name, u.Account })
                .FirstAsync(ct);

            if (user is not null && !string.IsNullOrWhiteSpace(user.Name))
                return user.Name;

            if (user is not null && !string.IsNullOrWhiteSpace(user.Account))
                return user.Account;
        }

        return fallback;
    }

    public async Task<IReadOnlyDictionary<string, Dictionary<string, string>>> LoadDictLabelMapsAsync(
        PageConfig config,
        CancellationToken ct = default)
    {
        var dictCodes = CollectDictCodes(config);
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (dictCodes.Count == 0)
            return result;

        var dictTypes = await db.Queryable<SysDictType>()
            .Where(t => dictCodes.Contains(t.Code) && t.Status == 1)
            .Select(t => new { t.Id, t.Code })
            .ToListAsync(ct);

        if (dictTypes.Count == 0)
            return result;

        var typeIds = dictTypes.Select(t => t.Id).Distinct().ToList();
        var codeByTypeId = dictTypes.ToDictionary(t => t.Id, t => t.Code);

        var dictItems = await db.Queryable<SysDictData>()
            .Where(d => typeIds.Contains(d.DictTypeId) && d.Status == 1)
            .OrderBy(d => d.Sort)
            .OrderBy(d => d.Id)
            .Select(d => new { d.DictTypeId, d.Value, d.Label })
            .ToListAsync(ct);

        foreach (var item in dictItems)
        {
            if (!codeByTypeId.TryGetValue(item.DictTypeId, out var dictCode))
                continue;

            if (!result.TryGetValue(dictCode, out var map))
            {
                map = new Dictionary<string, string>(StringComparer.Ordinal);
                result[dictCode] = map;
            }

            if (!string.IsNullOrEmpty(item.Value))
            {
                map.TryAdd(item.Value, item.Label);
            }
        }

        return result;
    }

    public async Task RecordEntriesAsync(IReadOnlyList<LcChangeLog> entries, CancellationToken ct = default)
    {
        if (entries.Count == 0)
            return;

        EnsureTableInitialized();
        await db.Insertable(entries.ToList()).ExecuteCommandAsync(ct);
    }

    public List<FieldChangeItem> BuildFieldChanges(
        IReadOnlyList<FieldConfig> fields,
        string pathPrefix,
        IReadOnlyDictionary<string, object?>? beforeValues,
        IReadOnlyDictionary<string, object?>? afterValues,
        string diffType,
        IReadOnlyDictionary<string, Dictionary<string, string>>? dictLabelMaps = null,
        int? rowNo = null)
    {
        var changes = new List<FieldChangeItem>();
        if (fields.Count == 0)
            return changes;

        var isDetailWithRowNo = rowNo.HasValue && rowNo.Value > 0 && pathPrefix.StartsWith("details.", StringComparison.Ordinal);
        var effectivePrefix = isDetailWithRowNo ? $"{pathPrefix}.{rowNo!.Value}" : pathPrefix;

        foreach (var field in fields)
        {
            object? rawBefore = null;
            object? rawAfter = null;
            if (beforeValues is not null)
                beforeValues.TryGetValue(field.Code, out rawBefore);
            if (afterValues is not null)
                afterValues.TryGetValue(field.Code, out rawAfter);

            var normBefore = NormalizeFieldValue(field, rawBefore);
            var normAfter = NormalizeFieldValue(field, rawAfter);
            var label = isDetailWithRowNo ? $"第 {rowNo!.Value} 行 {field.Label}" : field.Label;
            var fieldPath = $"{effectivePrefix}.{field.Code}";

            switch (diffType)
            {
                case "Insert":
                    if (normAfter.IsEmpty)
                        continue;
                    changes.Add(new FieldChangeItem
                    {
                        FieldCode = field.Code,
                        FieldLabel = label,
                        FieldPath = fieldPath,
                        OldValue = null,
                        NewValue = normAfter.RawText,
                        OldDisplay = null,
                        NewDisplay = ResolveDisplayValue(normAfter, field, dictLabelMaps)
                    });
                    break;

                case "Delete":
                    if (normBefore.IsEmpty)
                        continue;
                    changes.Add(new FieldChangeItem
                    {
                        FieldCode = field.Code,
                        FieldLabel = label,
                        FieldPath = fieldPath,
                        OldValue = normBefore.RawText,
                        NewValue = null,
                        OldDisplay = ResolveDisplayValue(normBefore, field, dictLabelMaps),
                        NewDisplay = null
                    });
                    break;

                default:
                    if (AreNormalizedValuesEqual(normBefore, normAfter))
                        continue;
                    changes.Add(new FieldChangeItem
                    {
                        FieldCode = field.Code,
                        FieldLabel = label,
                        FieldPath = fieldPath,
                        OldValue = normBefore.RawText,
                        NewValue = normAfter.RawText,
                        OldDisplay = ResolveDisplayValue(normBefore, field, dictLabelMaps),
                        NewDisplay = ResolveDisplayValue(normAfter, field, dictLabelMaps)
                    });
                    break;
            }
        }

        return changes;
    }

    public FieldChangeItem BuildStatusChangeItem(int fromStatus, int toStatus) => new()
    {
        FieldCode = "doc_status",
        FieldLabel = "单据状态",
        FieldPath = "header.doc_status",
        OldValue = fromStatus.ToString(CultureInfo.InvariantCulture),
        NewValue = toStatus.ToString(CultureInfo.InvariantCulture),
        OldDisplay = TranslateDocStatus(fromStatus),
        NewDisplay = TranslateDocStatus(toStatus)
    };

    public async Task<ChangeLogPageResult> GetRecordChangeLogsAsync(
        string code,
        long recordId,
        ChangeLogQueryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        var headerTable = ResolveHeaderPhysicalTable(page.Code, config);
        var exists = await RecordExistsWithinScopeAsync(headerTable, recordId, tenantId, userId);
        if (!exists)
        {
            throw new BizException("单据不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        EnsureTableInitialized();
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        return await QueryChangeLogsInternalAsync(
            page,
            request,
            fixedRecordId: recordId,
            visibleRecordIdsFilter: null,
            operatorUserIdFilter: null,
            fieldPermissions,
            ct);
    }

    public async Task<ChangeLogPageResult> GetPageChangeLogsAsync(
        string code,
        ChangeLogQueryRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId) = RequireAuthenticatedContext();
        await EnsurePermissionAsync(code, PermissionActions.Select, userId, tenantId, ct);

        var (page, config) = await LoadPublishedSnapshotAsync(code, ct);
        EnsureTableInitialized();
        var fieldPermissions = await fieldPermissionProvider.GetFieldPermissionsAsync(page.Id, userId, tenantId, ct);

        List<long>? visibleRecordIds = null;
        long? operatorUserIdFilter = null;
        if (dataScopeContext.IsFilterEnabled && !dataScopeContext.Current.IsAll)
        {
            var headerTable = ResolveHeaderPhysicalTable(page.Code, config);
            visibleRecordIds = await LoadVisibleRecordIdsAsync(headerTable, request.RecordId, tenantId, userId);
            operatorUserIdFilter = userId;
        }

        return await QueryChangeLogsInternalAsync(
            page,
            request,
            fixedRecordId: request.RecordId,
            visibleRecordIdsFilter: visibleRecordIds,
            operatorUserIdFilter: operatorUserIdFilter,
            fieldPermissions,
            ct);
    }

    private async Task<ChangeLogPageResult> QueryChangeLogsInternalAsync(
        LcPage page,
        ChangeLogQueryRequest request,
        long? fixedRecordId,
        List<long>? visibleRecordIdsFilter,
        long? operatorUserIdFilter,
        IReadOnlyDictionary<string, string> fieldPermissions,
        CancellationToken ct)
    {
        var action = request.Action?.Trim();
        var kw = request.Keyword?.Trim();
        var startUtc = NormalizeUtc(request.StartTime);
        var endUtc = NormalizeUtc(request.EndTime);

        var baseQuery = db.Queryable<LcChangeLog>()
            .Where(x => x.PageCode == page.Code)
            .WhereIF(fixedRecordId.HasValue, x => x.RecordId == fixedRecordId!.Value)
            .WhereIF(!string.IsNullOrEmpty(action), x => x.Action == action!)
            .WhereIF(!string.IsNullOrEmpty(kw), x =>
                x.Action.Contains(kw!)
                || x.OperatorName.Contains(kw!)
                || x.OperatorAccount.Contains(kw!)
                || x.TableTitle.Contains(kw!)
                || (x.RowKey != null && x.RowKey.Contains(kw!))
                || x.ChangesJson.Contains(kw!))
            .WhereIF(startUtc.HasValue, x => x.CreatedAt >= startUtc!.Value)
            .WhereIF(endUtc.HasValue, x => x.CreatedAt <= endUtc!.Value);

        if (operatorUserIdFilter.HasValue)
        {
            var opUid = operatorUserIdFilter.Value;
            if (visibleRecordIdsFilter is { Count: > 0 })
            {
                baseQuery = baseQuery.Where(x => visibleRecordIdsFilter.Contains(x.RecordId) || x.OperatorId == opUid);
            }
            else
            {
                baseQuery = baseQuery.Where(x => x.OperatorId == opUid);
            }
        }

        RefAsync<int> totalBatches = 0;
        var batchKeys = await baseQuery
            .GroupBy(x => x.BatchId)
            .Select(x => new BatchGroupKey
            {
                BatchId = x.BatchId,
                LatestAt = SqlFunc.AggregateMax(x.CreatedAt),
                MaxId = SqlFunc.AggregateMax(x.Id)
            })
            .MergeTable()
            .OrderByDescending(x => x.LatestAt)
            .OrderByDescending(x => x.MaxId)
            .ToPageListAsync(request.Page, request.PageSize, totalBatches, ct);

        if (batchKeys.Count == 0)
        {
            return new ChangeLogPageResult
            {
                Items = [],
                Total = totalBatches.Value,
                Page = request.Page,
                PageSize = request.PageSize
            };
        }

        var batchIds = batchKeys.Select(b => b.BatchId).ToList();
        var entriesQuery = db.Queryable<LcChangeLog>()
            .Where(x => x.PageCode == page.Code && batchIds.Contains(x.BatchId))
            .WhereIF(fixedRecordId.HasValue, x => x.RecordId == fixedRecordId!.Value)
            .OrderBy(x => x.Id);

        var rows = await entriesQuery.ToListAsync(ct);
        var rowsByBatch = rows
            .GroupBy(r => r.BatchId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var batches = new List<RecordChangeLogBatchDto>(batchKeys.Count);
        foreach (var key in batchKeys)
        {
            if (!rowsByBatch.TryGetValue(key.BatchId, out var batchRows) || batchRows.Count == 0)
                continue;

            var first = batchRows[0];
            var entryDtos = batchRows.Select(r => new RecordChangeLogEntryDto
            {
                Id = r.Id,
                RecordId = r.RecordId,
                BatchId = r.BatchId,
                Action = r.Action,
                DiffType = r.DiffType,
                TableCode = r.TableCode,
                TableTitle = r.TableTitle,
                RowKey = r.RowKey,
                OperatorId = r.OperatorId,
                OperatorAccount = r.OperatorAccount,
                OperatorName = r.OperatorName,
                CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                Changes = DeserializeAndFilterChanges(r.ChangesJson, fieldPermissions)
            }).ToList();

            batches.Add(new RecordChangeLogBatchDto
            {
                BatchId = first.BatchId,
                RecordId = first.RecordId,
                Action = first.Action,
                OperatorId = first.OperatorId,
                OperatorAccount = first.OperatorAccount,
                OperatorName = first.OperatorName,
                CreatedAt = DateTime.SpecifyKind(first.CreatedAt, DateTimeKind.Utc),
                Entries = entryDtos
            });
        }

        return new ChangeLogPageResult
        {
            Items = batches,
            Total = totalBatches.Value,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    private List<FieldChangeItem> DeserializeAndFilterChanges(
        string changesJson,
        IReadOnlyDictionary<string, string> fieldPermissions)
    {
        if (string.IsNullOrWhiteSpace(changesJson))
            return [];

        List<FieldChangeItem>? items;
        try
        {
            items = JsonSerializer.Deserialize<List<FieldChangeItem>>(changesJson, JsonOptions);
        }
        catch (JsonException)
        {
            return [];
        }

        if (items is null || items.Count == 0)
            return [];

        return items
            .Where(item => !IsFieldPathHidden(fieldPermissions, item.FieldPath))
            .ToList();
    }

    private static bool IsFieldPathHidden(
        IReadOnlyDictionary<string, string> fieldPermissions,
        string fieldPath)
    {
        if (LowCodeRuntimeValidator.IsHidden(fieldPermissions, fieldPath))
            return true;

        // 兼容明细差异键 details.{detailCode}.{rowNo}.{field} -> 映射回权限键 details.{detailCode}.{field}
        var parts = fieldPath.Split('.');
        if (parts.Length == 4 && string.Equals(parts[0], "details", StringComparison.Ordinal)
            && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            return LowCodeRuntimeValidator.IsHidden(fieldPermissions, $"details.{parts[1]}.{parts[3]}");
        }

        return false;
    }

    private string ResolveHeaderPhysicalTable(string pageCode, PageConfig config)
    {
        if (string.Equals(config.Basic?.Storage, "system", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(config.Basic?.SystemSource)
            && systemSourceRegistry is not null)
        {
            var sysSource = systemSourceRegistry.GetSource(config.Basic.SystemSource);
            if (sysSource is not null && !string.IsNullOrWhiteSpace(sysSource.HeaderTable))
            {
                return sysSource.HeaderTable;
            }
        }

        return $"lc_{pageCode}";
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

    private async Task<bool> RecordExistsWithinScopeAsync(
        string physicalTable,
        long recordId,
        long tenantId,
        long userId)
    {
        var parameters = new List<SugarParameter>
        {
            new("@id", recordId),
            new("@sys_tenant_id", tenantId)
        };
        var whereBuilder = new StringBuilder("\"id\" = @id AND \"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        AppendDataScopePredicate(whereBuilder, parameters, userId);

        var sql = $"SELECT COUNT(1) FROM {QuoteIdent(physicalTable)} WHERE {whereBuilder}";
        return await db.Ado.GetIntAsync(sql, parameters.ToArray()) > 0;
    }

    private async Task<List<long>> LoadVisibleRecordIdsAsync(
        string physicalTable,
        long? recordIdFilter,
        long tenantId,
        long userId)
    {
        var parameters = new List<SugarParameter>
        {
            new("@sys_tenant_id", tenantId)
        };
        var whereBuilder = new StringBuilder("\"is_deleted\" = 0 AND \"tenant_id\" = @sys_tenant_id");
        if (recordIdFilter.HasValue)
        {
            whereBuilder.Append(" AND \"id\" = @filter_id");
            parameters.Add(new SugarParameter("@filter_id", recordIdFilter.Value));
        }

        AppendDataScopePredicate(whereBuilder, parameters, userId);

        var sql = $"SELECT \"id\" FROM {QuoteIdent(physicalTable)} WHERE {whereBuilder}";
        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());
        var ids = new List<long>(table.Rows.Count);
        foreach (DataRow row in table.Rows)
        {
            if (row["id"] is not null and not DBNull)
            {
                ids.Add(Convert.ToInt64(row["id"], CultureInfo.InvariantCulture));
            }
        }
        return ids;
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

    private void EnsureTableInitialized()
    {
        var connKey = db.CurrentConnectionConfig.ConnectionString ?? string.Empty;
        if (InitializedConnections.ContainsKey(connKey))
            return;

        if (!db.DbMaintenance.IsAnyTable("lc_change_log", isCache: false))
        {
            db.CodeFirst.InitTables(typeof(LcChangeLog));
        }

        if (db.Ado.Transaction is null)
        {
            InitializedConnections.TryAdd(connKey, 0);
        }
    }

    private static List<string> CollectDictCodes(PageConfig config)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in config.Header?.Fields ?? [])
        {
            if (IsDictSource(field.Source) && !string.IsNullOrWhiteSpace(field.Source!.DictCode))
            {
                codes.Add(field.Source.DictCode.Trim());
            }
        }

        foreach (var detail in config.Details ?? [])
        {
            foreach (var field in detail.Fields ?? [])
            {
                if (IsDictSource(field.Source) && !string.IsNullOrWhiteSpace(field.Source!.DictCode))
                {
                    codes.Add(field.Source.DictCode.Trim());
                }
            }
        }

        return codes.ToList();
    }

    private static bool IsDictSource(DataSourceRef? source)
    {
        if (source is null)
            return false;

        if (!string.IsNullOrWhiteSpace(source.Type))
            return string.Equals(source.Type.Trim(), "dict", StringComparison.OrdinalIgnoreCase);

        return !string.IsNullOrWhiteSpace(source.DictCode);
    }

    private static bool IsOptionsSource(DataSourceRef? source)
    {
        if (source is null)
            return false;

        if (!string.IsNullOrWhiteSpace(source.Type))
            return string.Equals(source.Type.Trim(), "options", StringComparison.OrdinalIgnoreCase);

        return source.Options is { Count: > 0 };
    }

    private static NormalizedValue NormalizeFieldValue(FieldConfig field, object? raw)
    {
        if (raw is null or DBNull)
            return NormalizedValue.Empty;

        if (raw is JsonElement je && je.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return NormalizedValue.Empty;

        if (string.Equals(field.Control, "multiSelect", StringComparison.Ordinal))
        {
            var list = ExtractMultiSelectList(raw);
            if (list is null || list.Count == 0)
                return NormalizedValue.Empty;

            var serialized = JsonSerializer.Serialize(list, AdminJsonOptions.Default);
            return new NormalizedValue(
                ValueKind: NormalizedKind.MultiSelect,
                RawText: serialized,
                DecimalValue: null,
                LongValue: null,
                BoolValue: null,
                MultiSelectValues: list);
        }

        switch (field.DataType)
        {
            case "decimal":
            {
                if (!TryParseDecimal(raw, out var dec))
                {
                    var text = ExtractRawString(raw);
                    return string.IsNullOrEmpty(text)
                        ? NormalizedValue.Empty
                        : new NormalizedValue(NormalizedKind.String, text, null, null, null, null);
                }

                return new NormalizedValue(
                    NormalizedKind.Decimal,
                    dec.ToString(CultureInfo.InvariantCulture),
                    dec,
                    null,
                    null,
                    null);
            }

            case "int":
            {
                if (!TryParseInt64(raw, out var lng))
                {
                    var text = ExtractRawString(raw);
                    return string.IsNullOrEmpty(text)
                        ? NormalizedValue.Empty
                        : new NormalizedValue(NormalizedKind.String, text, null, null, null, null);
                }

                return new NormalizedValue(
                    NormalizedKind.Int,
                    lng.ToString(CultureInfo.InvariantCulture),
                    null,
                    lng,
                    null,
                    null);
            }

            case "bool":
            {
                if (!TryParseBool(raw, out var b))
                    return NormalizedValue.Empty;

                return new NormalizedValue(
                    NormalizedKind.Bool,
                    b ? "true" : "false",
                    null,
                    null,
                    b,
                    null);
            }

            case "date":
            {
                var dateText = NormalizeDateString(raw);
                return string.IsNullOrEmpty(dateText)
                    ? NormalizedValue.Empty
                    : new NormalizedValue(NormalizedKind.String, dateText, null, null, null, null);
            }

            case "datetime":
            {
                var dtText = NormalizeDateTimeString(raw);
                return string.IsNullOrEmpty(dtText)
                    ? NormalizedValue.Empty
                    : new NormalizedValue(NormalizedKind.String, dtText, null, null, null, null);
            }

            default:
            {
                var text = ExtractRawString(raw);
                return string.IsNullOrEmpty(text)
                    ? NormalizedValue.Empty
                    : new NormalizedValue(NormalizedKind.String, text, null, null, null, null);
            }
        }
    }

    private static bool AreNormalizedValuesEqual(NormalizedValue a, NormalizedValue b)
    {
        if (a.IsEmpty && b.IsEmpty)
            return true;
        if (a.IsEmpty || b.IsEmpty)
            return false;

        if (a.ValueKind != b.ValueKind)
            return string.Equals(a.RawText, b.RawText, StringComparison.Ordinal);

        return a.ValueKind switch
        {
            NormalizedKind.Decimal => a.DecimalValue == b.DecimalValue,
            NormalizedKind.Int => a.LongValue == b.LongValue,
            NormalizedKind.Bool => a.BoolValue == b.BoolValue,
            NormalizedKind.MultiSelect => a.MultiSelectValues!.SequenceEqual(b.MultiSelectValues!, StringComparer.Ordinal),
            _ => string.Equals(a.RawText, b.RawText, StringComparison.Ordinal)
        };
    }

    private static string? ResolveDisplayValue(
        NormalizedValue value,
        FieldConfig field,
        IReadOnlyDictionary<string, Dictionary<string, string>>? dictLabelMaps)
    {
        if (value.IsEmpty)
            return null;

        if (value.ValueKind == NormalizedKind.Bool && value.BoolValue.HasValue)
            return value.BoolValue.Value ? "是" : "否";

        if (value.ValueKind == NormalizedKind.MultiSelect && value.MultiSelectValues is { Count: > 0 })
        {
            if (!IsOptionsSource(field.Source) && !IsDictSource(field.Source))
                return null;

            var labels = new List<string>(value.MultiSelectValues.Count);
            var hasAnyTranslated = false;
            foreach (var item in value.MultiSelectValues)
            {
                var mapped = ResolveScalarSourceLabel(item, field, dictLabelMaps);
                if (mapped is not null)
                    hasAnyTranslated = true;
                labels.Add(mapped ?? item);
            }

            return hasAnyTranslated ? string.Join(", ", labels) : null;
        }

        return value.RawText is null
            ? null
            : ResolveScalarSourceLabel(value.RawText, field, dictLabelMaps);
    }

    private static string? ResolveScalarSourceLabel(
        string rawText,
        FieldConfig field,
        IReadOnlyDictionary<string, Dictionary<string, string>>? dictLabelMaps)
    {
        if (IsOptionsSource(field.Source) && field.Source?.Options is { Count: > 0 })
        {
            foreach (var opt in field.Source.Options)
            {
                var optVal = ExtractJsonScalarAsString(opt.Value);
                if (optVal is null)
                    continue;

                if (string.Equals(optVal, rawText, StringComparison.Ordinal))
                    return opt.Label;

                if (decimal.TryParse(optVal, NumberStyles.Any, CultureInfo.InvariantCulture, out var dOpt)
                    && decimal.TryParse(rawText, NumberStyles.Any, CultureInfo.InvariantCulture, out var dRaw)
                    && dOpt == dRaw)
                {
                    return opt.Label;
                }
            }
        }

        if (IsDictSource(field.Source)
            && !string.IsNullOrWhiteSpace(field.Source?.DictCode)
            && dictLabelMaps is not null
            && dictLabelMaps.TryGetValue(field.Source.DictCode.Trim(), out var map)
            && map.TryGetValue(rawText, out var dictLabel))
        {
            return dictLabel;
        }

        return null;
    }

    private static List<string>? ExtractMultiSelectList(object raw)
    {
        if (raw is IEnumerable<string> strSeq && raw is not string)
            return strSeq.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        if (raw is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in je.EnumerateArray())
                {
                    var s = ExtractJsonScalarAsString(item);
                    if (!string.IsNullOrWhiteSpace(s))
                        list.Add(s);
                }
                return list;
            }
            if (je.ValueKind == JsonValueKind.String)
                raw = je.GetString() ?? string.Empty;
            else
                return null;
        }

        var text = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        if (text.StartsWith('['))
        {
            try
            {
                return JsonSerializer.Deserialize<List<string>>(text, AdminJsonOptions.Default);
            }
            catch (JsonException)
            {
                return [text];
            }
        }

        return [text];
    }

    private static bool TryParseDecimal(object raw, out decimal value)
    {
        value = 0m;
        switch (raw)
        {
            case decimal d:
                value = d;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case double dbl:
                value = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
                return true;
            case float flt:
                value = Convert.ToDecimal(flt, CultureInfo.InvariantCulture);
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                return je.TryGetDecimal(out value);
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                return decimal.TryParse(je.GetString()?.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
            case string s:
                return decimal.TryParse(s.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
            default:
                var str = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim();
                return !string.IsNullOrEmpty(str)
                    && decimal.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }
    }

    private static bool TryParseInt64(object raw, out long value)
    {
        value = 0;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case decimal d when Math.Truncate(d) == d && d >= long.MinValue && d <= long.MaxValue:
                value = (long)d;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                if (je.TryGetInt64(out value))
                    return true;
                if (je.TryGetDecimal(out var jd) && Math.Truncate(jd) == jd)
                {
                    value = (long)jd;
                    return true;
                }
                return false;
            default:
                var str = ExtractRawString(raw)?.Trim();
                if (string.IsNullOrEmpty(str))
                    return false;
                if (long.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                    return true;
                if (decimal.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec)
                    && Math.Truncate(dec) == dec
                    && dec >= long.MinValue
                    && dec <= long.MaxValue)
                {
                    value = (long)dec;
                    return true;
                }
                return false;
        }
    }

    private static bool TryParseBool(object raw, out bool value)
    {
        value = false;
        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case int i:
                value = i != 0;
                return true;
            case long l:
                value = l != 0;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.True:
                value = true;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.False:
                value = false;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetInt64(out var jl):
                value = jl != 0;
                return true;
            default:
                var str = ExtractRawString(raw)?.Trim();
                if (string.IsNullOrEmpty(str))
                    return false;
                if (str.Equals("true", StringComparison.OrdinalIgnoreCase) || str == "1" || str == "是")
                {
                    value = true;
                    return true;
                }
                if (str.Equals("false", StringComparison.OrdinalIgnoreCase) || str == "0" || str == "否")
                {
                    value = false;
                    return true;
                }
                if (long.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
                {
                    value = parsedLong != 0;
                    return true;
                }
                return false;
        }
    }

    private static string? NormalizeDateString(object raw)
    {
        if (raw is DateTime dt)
            return dt.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (raw is DateOnly dOnly)
            return dOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var str = ExtractRawString(raw)?.Trim();
        if (string.IsNullOrEmpty(str))
            return null;

        if (DateOnly.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDateOnly))
            return parsedDateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDt))
            return parsedDt.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        return str;
    }

    private static string? NormalizeDateTimeString(object raw)
    {
        if (raw is DateTime dt)
        {
            var utc = dt.Kind == DateTimeKind.Local
                ? dt.ToUniversalTime()
                : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            return utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        var str = ExtractRawString(raw)?.Trim();
        if (string.IsNullOrEmpty(str))
            return null;

        if (DateTime.TryParse(str, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            var utc = parsed.Kind == DateTimeKind.Local
                ? parsed.ToUniversalTime()
                : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        return str;
    }

    private static string? ExtractRawString(object raw) => raw switch
    {
        JsonElement je => ExtractJsonScalarAsString(je),
        string s => s,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => raw.ToString()
    };

    private static string? ExtractJsonScalarAsString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.ToString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    private static DateTime? NormalizeUtc(DateTime? dt)
    {
        if (!dt.HasValue)
            return null;

        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => dt.Value,
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc)
        };
    }

    private static string TranslateDocStatus(int status) => status switch
    {
        0 => "待确认",
        1 => "已确认",
        2 => "已审核",
        _ => status.ToString(CultureInfo.InvariantCulture)
    };

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private sealed class BatchGroupKey
    {
        public string BatchId { get; set; } = string.Empty;
        public DateTime LatestAt { get; set; }
        public long MaxId { get; set; }
    }

    private enum NormalizedKind
    {
        Empty,
        String,
        Decimal,
        Int,
        Bool,
        MultiSelect
    }

    private readonly record struct NormalizedValue(
        NormalizedKind ValueKind,
        string? RawText,
        decimal? DecimalValue,
        long? LongValue,
        bool? BoolValue,
        List<string>? MultiSelectValues)
    {
        public static NormalizedValue Empty => new(NormalizedKind.Empty, null, null, null, null, null);
        public bool IsEmpty => ValueKind == NormalizedKind.Empty;
    }
}
