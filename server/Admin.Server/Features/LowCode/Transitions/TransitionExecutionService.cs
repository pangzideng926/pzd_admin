using System.Globalization;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Extensibility;
using Admin.Server.Features.LowCode.Rules;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.Warehouse.Purchase;
using Admin.Server.Features.Warehouse.Purchase.Entities;
using Admin.Server.Features.Warehouse.Purchase.Gates;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转运行时执行服务接口：提供拉单候选、服务端下推与合并拆单、以及上查下查追溯。
/// </summary>
public interface ITransitionExecutionService
{
    Task<PullCandidatesResponse> GetPullCandidatesAsync(
        string targetPageCode,
        PullCandidatesRequest request,
        CancellationToken ct = default);

    Task<TransitionConvertResponse> ConvertAsync(
        string sourcePageCode,
        long sourceId,
        TransitionConvertRequest request,
        CancellationToken ct = default);

    Task<TransitionConvertResponse> ConvertFromActionAsync(
        string sourcePageCode,
        long sourceId,
        PageActionConfig actionConfig,
        RuntimeActionExecuteRequest actionRequest,
        CancellationToken ct = default);

    Task<TraceResponse> TraceAsync(
        string pageCode,
        long recordId,
        string? direction = "both",
        int depth = 3,
        CancellationToken ct = default);
}

/// <summary>
/// 单据流转运行时执行服务实现（Spec §7.12）。
/// </summary>
public sealed class TransitionExecutionService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IDataScopeContext dataScopeContext,
    IPermissionProvider permissionProvider,
    ITransitionQuantityEngine quantityEngine,
    ILowCodeRuleEngine ruleEngine,
    IRuleReferenceLoader referenceLoader,
    IParamResolver paramResolver,
    ISceneDefaultResolver sceneDefaultResolver,
    IServiceProvider serviceProvider,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ITransitionExecutionService
{
    public async Task<PullCandidatesResponse> GetPullCandidatesAsync(
        string targetPageCode,
        PullCandidatesRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId, orgId) = RequireAuthContext();
        await EnsurePermissionAsync(userId, tenantId, targetPageCode, PermissionActions.Create, ct);

        var targetLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, targetPageCode, ct)
            ?? throw new BizException($"低代码页面 '{targetPageCode}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        var targetConfig = targetLoaded.Config;

        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);
        var pullRules = rules
            .Where(r => string.Equals(r.Target?.Page?.Trim(), targetPageCode, StringComparison.OrdinalIgnoreCase))
            .Where(r => string.Equals(r.Trigger?.Mode?.Trim(), "manualPull", StringComparison.OrdinalIgnoreCase))
            .Where(r => string.IsNullOrWhiteSpace(request.RuleCode)
                     || string.Equals(r.Code, request.RuleCode.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (pullRules.Count == 0)
        {
            return new PullCandidatesResponse
            {
                Items = [],
                Total = 0,
                Page = request.Page,
                PageSize = request.PageSize
            };
        }

        var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);
        var keyword = request.Keyword?.Trim();
        var candidates = new List<(PullCandidateItemDto Item, IReadOnlyList<FieldConfig> SrcFields)>();

        foreach (var rule in pullRules)
        {
            foreach (var src in rule.Sources ?? [])
            {
                var srcPage = src.Page?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(srcPage))
                    continue;
                if (!string.IsNullOrWhiteSpace(request.SourcePage)
                    && !string.Equals(srcPage, request.SourcePage.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                var srcLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, srcPage, ct);
                if (srcLoaded is null)
                    continue;

                var srcConfig = srcLoaded.Value.Config;
                var hdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(srcConfig.Basic.Code, srcConfig, systemSourceRegistry);
                var hasDocStatus = LowCodeTableSchemaHelper.HasDocStatusColumn(srcConfig, hdrSchema.SystemSource);

                var pars = new List<SugarParameter> { new("@sys_tenant_id", tenantId) };
                var whereBuilder = new global::System.Text.StringBuilder("\"tenant_id\" = @sys_tenant_id AND \"is_deleted\" = 0");
                LowCodeTableSchemaHelper.AppendDataScopePredicate(whereBuilder, pars, dataScopeContext, userId);

                if (hasDocStatus)
                {
                    if (string.Equals(rule.RequireSourceStatus, "audited", StringComparison.OrdinalIgnoreCase))
                    {
                        whereBuilder.Append(" AND \"doc_status\" = 2");
                    }
                    else
                    {
                        whereBuilder.Append(" AND \"doc_status\" IN (1, 2)");
                    }
                }

                var headerTable = await db.Ado.GetDataTableAsync(
                    $"SELECT * FROM {LowCodeTableSchemaHelper.QuoteIdent(hdrSchema.PhysicalTable)} WHERE {whereBuilder} ORDER BY \"id\" DESC",
                    pars.ToArray());

                foreach (global::System.Data.DataRow hRow in headerTable.Rows)
                {
                    var rawHeader = TransitionMetadataHelper.DataRowToDictionary(hRow);
                    var srcId = Convert.ToInt64(rawHeader["id"], CultureInfo.InvariantCulture);
                    var typedHeader = TransitionMetadataHelper.ReadTypedHeaderValues(srcConfig, rawHeader, systemSourceRegistry);
                    var docNo = TransitionMetadataHelper.ResolveDocNo(srcConfig, typedHeader, srcId);
                    var docStatus = rawHeader.TryGetValue("doc_status", out var ds) && ds is not null and not DBNull
                        ? Convert.ToInt32(ds, CultureInfo.InvariantCulture)
                        : 0;

                    if (!string.IsNullOrEmpty(keyword) && !MatchesKeyword(docNo, typedHeader, keyword))
                        continue;

                    var isHeaderSrc = string.Equals(src.Detail, "header", StringComparison.OrdinalIgnoreCase);
                    var srcDetailCode = isHeaderSrc ? "header" : src.Detail.Trim();
                    var srcFields = TransitionMetadataHelper.GetEndpointFields(srcConfig, srcDetailCode);

                    var allDetails = await LoadAllTypedDetailsAsync(srcConfig, srcId, tenantId);
                    var srcRows = isHeaderSrc
                        ? new List<(long? LineId, Dictionary<string, object?> Values)> { (null, typedHeader) }
                        : allDetails.GetValueOrDefault(srcDetailCode, [])
                            .Select(r => (LineId: (long?)Convert.ToInt64(r["id"], CultureInfo.InvariantCulture), Values: r))
                            .ToList();

                    foreach (var (srcLineId, typedLine) in srcRows)
                    {
                        var condOk = await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                            rule, srcConfig, typedHeader, allDetails, typedLine, db, referenceLoader, paramSnapshot, ruleEngine, tenantId, ct);
                        if (!condOk)
                            continue;

                        var effective = await quantityEngine.ComputeSourceLineRemainingAsync(
                            rule, srcPage, srcId, srcLineId, typedLine, srcFields, ct);
                        effective = await ApplyPurchaseCrossPathRemainingAsync(
                            rule, srcPage, srcLineId, effective, tenantId, ct);
                        if (effective.EffectiveRemaining <= 0m)
                            continue;

                        var previewHead = await TransitionMetadataHelper.BuildTargetHeaderMapAsync(
                            rule, srcConfig, targetConfig, typedHeader, typedLine, sceneDefaultResolver, currentUser, orgId, ct);
                        var previewLine = await TransitionMetadataHelper.BuildTargetLineMapAsync(
                            rule, srcConfig, targetConfig, typedHeader, typedLine, effective.EffectiveRemaining, sceneDefaultResolver, currentUser, orgId, ct);

                        var limitSummary = effective.LimitValues.Count > 0
                            ? $"来源余量 {effective.SourceCalculation.Remaining:0.####}，叠加 limits[] 约束最小值 {effective.EffectiveRemaining:0.####}"
                            : null;

                        var candidate = new PullCandidateItemDto
                        {
                            RuleCode = rule.Code,
                            RuleName = rule.Name,
                            Pool = rule.Pool,
                            SourcePage = srcPage,
                            SourceDetail = srcDetailCode,
                            SourceId = srcId,
                            SourceLineId = srcLineId,
                            SourceDocNo = docNo,
                            DocStatus = docStatus,
                            SourceHeader = typedHeader,
                            SourceLine = typedLine,
                            BaseRemaining = effective.SourceCalculation.Remaining,
                            LimitValues = effective.LimitValues,
                            EffectiveRemaining = effective.EffectiveRemaining,
                            LimitSummary = limitSummary,
                            PreviewHead = previewHead,
                            PreviewLine = previewLine
                        };
                        candidates.Add((candidate, srcFields));
                    }
                }
            }
        }

        var total = candidates.Count;
        var pagedWithMeta = candidates
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToList();

        await EnrichPullCandidateLabelsAsync(pagedWithMeta, ct);

        return new PullCandidatesResponse
        {
            Items = pagedWithMeta.Select(x => x.Item).ToList(),
            Total = total,
            Page = request.Page,
            PageSize = request.PageSize
        };
    }

    private static readonly Dictionary<string, string> StandardLineFieldTitleFallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["material_id"] = "品号",
        ["uom_id"] = "单位",
        ["warehouse_id"] = "仓库",
        ["location_id"] = "库位",
        ["to_warehouse_id"] = "调入仓库",
        ["to_location_id"] = "调入库位",
        ["lot_no"] = "批号",
        ["qty"] = "数量",
        ["unit_price"] = "单价",
        ["amount"] = "金额",
        ["remark"] = "备注",
        ["delivery_date"] = "交期",
    };

    private async Task EnrichPullCandidateLabelsAsync(
        IReadOnlyList<(PullCandidateItemDto Item, IReadOnlyList<FieldConfig> SrcFields)> items,
        CancellationToken ct)
    {
        if (items.Count == 0)
            return;

        // 1. 填充字段中文标题
        foreach (var (item, srcFields) in items)
        {
            foreach (var f in srcFields)
            {
                if (!string.IsNullOrWhiteSpace(f.Code) && !string.IsNullOrWhiteSpace(f.Label))
                {
                    item.SourceFieldTitles[f.Code] = f.Label;
                }
            }

            foreach (var key in item.SourceLine.Keys)
            {
                if (!item.SourceFieldTitles.ContainsKey(key)
                    && StandardLineFieldTitleFallbacks.TryGetValue(key, out var fallbackLabel))
                {
                    item.SourceFieldTitles[key] = fallbackLabel;
                }
            }
        }

        // 2. 按来源字段数据源批量回显枚举/关联名称
        var optionsService = serviceProvider.GetService<ILowCodeOptionsService>();
        if (optionsService is null)
            return;

        var lookupBuckets = new Dictionary<string, (DataSourceRef Source, HashSet<string> RawValues, List<(PullCandidateItemDto Item, string FieldCode, string RawKey)> Targets)>(StringComparer.Ordinal);
        foreach (var (item, srcFields) in items)
        {
            var fieldMap = srcFields
                .Where(f => !string.IsNullOrWhiteSpace(f.Code) && f.Source is not null)
                .ToDictionary(f => f.Code, f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var (fieldCode, rawVal) in item.SourceLine)
            {
                if (rawVal is null || !fieldMap.TryGetValue(fieldCode, out var field) || field.Source is null)
                    continue;

                var rawStr = rawVal switch
                {
                    DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    _ => Convert.ToString(rawVal, CultureInfo.InvariantCulture)?.Trim()
                };
                if (string.IsNullOrEmpty(rawStr))
                    continue;

                var sanitizedSource = new DataSourceRef
                {
                    Type = field.Source.Type,
                    DictCode = field.Source.DictCode,
                    Options = field.Source.Options,
                    PageCode = field.Source.PageCode,
                    ValueField = field.Source.ValueField,
                    LabelField = field.Source.LabelField,
                    Entity = field.Source.Entity,
                    DatasourceCode = field.Source.DatasourceCode,
                };
                var sourceKey = JsonSerializer.Serialize(sanitizedSource, AdminJsonOptions.Default);
                if (!lookupBuckets.TryGetValue(sourceKey, out var bucket))
                {
                    bucket = (sanitizedSource, new HashSet<string>(StringComparer.Ordinal), []);
                    lookupBuckets[sourceKey] = bucket;
                }
                bucket.RawValues.Add(rawStr);
                bucket.Targets.Add((item, fieldCode, rawStr));
            }
        }

        foreach (var bucket in lookupBuckets.Values)
        {
            if (bucket.RawValues.Count == 0)
                continue;

            try
            {
                var valueJsonList = bucket.RawValues
                    .Select(v => JsonDocument.Parse(JsonSerializer.Serialize(v, AdminJsonOptions.Default)).RootElement)
                    .ToList();
                var resp = await optionsService.QueryOptionsAsync(
                    new RuntimeOptionsQueryRequest
                    {
                        Source = bucket.Source,
                        Values = valueJsonList,
                        Page = 1,
                        PageSize = Math.Min(200, Math.Max(20, valueJsonList.Count))
                    },
                    ct);

                var labelByValue = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var opt in resp.Items)
                {
                    var optVal = Convert.ToString(opt.Value, CultureInfo.InvariantCulture)?.Trim();
                    if (!string.IsNullOrEmpty(optVal) && !string.IsNullOrWhiteSpace(opt.Label))
                    {
                        labelByValue[optVal] = opt.Label;
                    }
                }

                foreach (var (item, fieldCode, rawKey) in bucket.Targets)
                {
                    if (labelByValue.TryGetValue(rawKey, out var resolvedLabel))
                    {
                        item.SourceLineLabels[fieldCode] = resolvedLabel;
                    }
                }
            }
            catch
            {
                // 单一数据源解析失败不影响拉单候选清单返回，回退原始值显示
            }
        }
    }

    public async Task<TransitionConvertResponse> ConvertAsync(
        string sourcePageCode,
        long sourceId,
        TransitionConvertRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId, orgId) = RequireAuthContext();
        await EnsurePermissionAsync(userId, tenantId, sourcePageCode, PermissionActions.Select, ct);

        var rule = await ResolveConvertRuleAsync(sourcePageCode, request.TransitionRule, request.TargetPage, ct);
        await EnsurePermissionAsync(userId, tenantId, rule.Target.Page, PermissionActions.Create, ct);

        return await dbLockManager.ExecuteImmediateAsync(db, () =>
            ExecuteConvertCoreAsync(
                sourcePageCode,
                sourceId,
                rule,
                request,
                userId,
                tenantId,
                orgId,
                ct),
            ct);
    }

    public async Task<TransitionConvertResponse> ConvertFromActionAsync(
        string sourcePageCode,
        long sourceId,
        PageActionConfig actionConfig,
        RuntimeActionExecuteRequest actionRequest,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actionConfig);
        ArgumentNullException.ThrowIfNull(actionRequest);

        var (userId, tenantId, orgId) = RequireAuthContext();
        var request = ParseConvertRequestFromAction(actionConfig, actionRequest);
        var rule = await ResolveConvertRuleAsync(sourcePageCode, request.TransitionRule, request.TargetPage, ct);
        await EnsurePermissionAsync(userId, tenantId, rule.Target.Page, PermissionActions.Create, ct);

        // 已在命令管线事务锁内执行
        return await ExecuteConvertCoreAsync(
            sourcePageCode,
            sourceId,
            rule,
            request,
            userId,
            tenantId,
            orgId,
            ct);
    }

    private async Task<TransitionConvertResponse> ExecuteConvertCoreAsync(
        string sourcePageCode,
        long primarySourceId,
        TransitionRuleConfig rule,
        TransitionConvertRequest request,
        long userId,
        long tenantId,
        long orgId,
        CancellationToken ct)
    {
        var srcLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, sourcePageCode, ct)
            ?? throw new BizException($"来源页面 '{sourcePageCode}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        var targetLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, rule.Target.Page, ct)
            ?? throw new BizException($"目标页面 '{rule.Target.Page}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var srcConfig = srcLoaded.Config;
        var targetConfig = targetLoaded.Config;
        var srcEndpoint = (rule.Sources ?? []).FirstOrDefault(s => string.Equals(s.Page?.Trim(), sourcePageCode, StringComparison.OrdinalIgnoreCase))
            ?? throw new BizException($"流转规则 '{rule.Code}' 不支持来源页面 '{sourcePageCode}'", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        var srcDetailCode = string.IsNullOrWhiteSpace(srcEndpoint.Detail) ? "header" : srcEndpoint.Detail.Trim();
        var isHeaderSrc = string.Equals(srcDetailCode, "header", StringComparison.OrdinalIgnoreCase);

        var srcHdrSchema = LowCodeTableSchemaHelper.ResolveHeaderSchema(srcConfig.Basic.Code, srcConfig, systemSourceRegistry);
        var sourceIdsToLoad = (request.SelectedLines is { Count: > 0 }
                ? request.SelectedLines.Select(s => s.SourceId ?? primarySourceId)
                : [primarySourceId])
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        await dbLockManager.LockRowsAsync(db, srcHdrSchema.PhysicalTable, sourceIdsToLoad, ct);
        if (!isHeaderSrc && request.SelectedLines is { Count: > 0 })
        {
            var selLineIds = request.SelectedLines.Where(s => s.SourceLineId.HasValue).Select(s => s.SourceLineId!.Value).ToList();
            if (selLineIds.Count > 0)
            {
                var srcDSchema = LowCodeTableSchemaHelper.ResolveDetailSchema(srcConfig.Basic.Code, srcDetailCode, srcConfig, systemSourceRegistry);
                await dbLockManager.LockRowsAsync(db, srcDSchema.PhysicalTable, selLineIds, ct);
            }
        }

        var paramSnapshot = await paramResolver.CreateSnapshotAsync(ct);
        var srcFields = TransitionMetadataHelper.GetEndpointFields(srcConfig, srcDetailCode);

        var loadedHeaders = new Dictionary<long, Dictionary<string, object?>>();
        var loadedDetails = new Dictionary<long, Dictionary<string, List<Dictionary<string, object?>>>>();
        var candidateLines = new List<(long SourceId, long? SourceLineId, int RowNo, string DocNo, Dictionary<string, object?> Header, Dictionary<string, object?> Line, EffectiveRemainingResult Remaining, decimal? ExplicitQty)>();

        foreach (var srcId in sourceIdsToLoad)
        {
            var rawHdr = await TransitionMetadataHelper.LoadRawHeaderAsync(db, srcConfig, srcId, tenantId, systemSourceRegistry)
                ?? throw new BizException($"来源单据 {sourcePageCode}#{srcId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (LowCodeTableSchemaHelper.HasDocStatusColumn(srcConfig, srcHdrSchema.SystemSource))
            {
                var docStatus = rawHdr.TryGetValue("doc_status", out var ds) && ds is not null and not DBNull
                    ? Convert.ToInt32(ds, CultureInfo.InvariantCulture)
                    : 0;
                if (string.Equals(rule.RequireSourceStatus, "audited", StringComparison.OrdinalIgnoreCase))
                {
                    if (docStatus != (int)DocStatus.Audited)
                        throw new BizException("来源单据尚未终审，不允许下推", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }
                else if (docStatus < (int)DocStatus.Confirmed || docStatus == (int)DocStatus.Closed)
                {
                    throw new BizException("来源单据状态不允许下推", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
                }
            }

            var typedHdr = TransitionMetadataHelper.ReadTypedHeaderValues(srcConfig, rawHdr, systemSourceRegistry);
            var allDet = await LoadAllTypedDetailsAsync(srcConfig, srcId, tenantId);
            loadedHeaders[srcId] = typedHdr;
            loadedDetails[srcId] = allDet;
        }

        if (request.SelectedLines is { Count: > 0 })
        {
            foreach (var sel in request.SelectedLines)
            {
                var srcId = sel.SourceId ?? primarySourceId;
                var typedHdr = loadedHeaders[srcId];
                var allDet = loadedDetails[srcId];
                var docNo = TransitionMetadataHelper.ResolveDocNo(srcConfig, typedHdr, srcId);

                Dictionary<string, object?> typedLine;
                int rowNo = 1;
                if (isHeaderSrc)
                {
                    typedLine = typedHdr;
                }
                else
                {
                    var rows = allDet.GetValueOrDefault(srcDetailCode, []);
                    var idx = sel.SourceLineId.HasValue
                        ? rows.FindIndex(r => Convert.ToInt64(r["id"], CultureInfo.InvariantCulture) == sel.SourceLineId.Value)
                        : 0;
                    if (idx < 0)
                        throw new BizException($"来源明细行 {sel.SourceLineId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
                    rowNo = idx + 1;
                    typedLine = rows[idx];
                }

                var condOk = await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                    rule, srcConfig, typedHdr, allDet, typedLine, db, referenceLoader, paramSnapshot, ruleEngine, tenantId, ct);
                if (!condOk)
                    throw new BizException("选中来源行不满足流转条件", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);

                var eff = await quantityEngine.ComputeSourceLineRemainingAsync(
                    rule, sourcePageCode, srcId, sel.SourceLineId, typedLine, srcFields, ct);
                eff = await ApplyPurchaseCrossPathRemainingAsync(
                    rule, sourcePageCode, sel.SourceLineId, eff, tenantId, ct);
                candidateLines.Add((srcId, sel.SourceLineId, rowNo, docNo, typedHdr, typedLine, eff, sel.Qty));
            }
        }
        else
        {
            var typedHdr = loadedHeaders[primarySourceId];
            var allDet = loadedDetails[primarySourceId];
            var docNo = TransitionMetadataHelper.ResolveDocNo(srcConfig, typedHdr, primarySourceId);
            var rows = isHeaderSrc ? [typedHdr] : allDet.GetValueOrDefault(srcDetailCode, []);

            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var lineId = isHeaderSrc ? (long?)null : Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
                var condOk = await TransitionMetadataHelper.EvaluateTransitionConditionAsync(
                    rule, srcConfig, typedHdr, allDet, row, db, referenceLoader, paramSnapshot, ruleEngine, tenantId, ct);
                if (!condOk)
                    continue;

                var eff = await quantityEngine.ComputeSourceLineRemainingAsync(
                    rule, sourcePageCode, primarySourceId, lineId, row, srcFields, ct);
                eff = await ApplyPurchaseCrossPathRemainingAsync(
                    rule, sourcePageCode, lineId, eff, tenantId, ct);
                if (eff.EffectiveRemaining <= 0m)
                    continue;

                candidateLines.Add((primarySourceId, lineId, i + 1, docNo, typedHdr, row, eff, null));
            }
        }

        if (candidateLines.Count == 0)
        {
            throw new BizException("当前没有可下推的来源明细行（余量为 0 或不满足条件）", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var hasOverridePerm = await HasPermissionAsync(userId, tenantId, $"lc:{rule.Target.Page}:action:override", ct);
        var allocatedLines = new List<(long SourceId, long? SourceLineId, Dictionary<string, object?> Header, Dictionary<string, object?> Line, decimal Qty)>();
        decimal splitQty = 0m;

        if (request.TotalQty.HasValue)
        {
            var reqTotal = request.TotalQty.Value;
            if (reqTotal <= 0m)
                throw new BizException("下推总数量必须大于 0", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);

            var allocCandidates = candidateLines
                .Select(c => new AllocationCandidate(c.SourceId, c.SourceLineId, c.Remaining.EffectiveRemaining, sourcePageCode, c.DocNo, c.RowNo))
                .ToList();
            var seqResult = TransitionQuantityEngine.AllocateSequentially(allocCandidates, reqTotal);
            var totalAvailable = allocCandidates.Sum(c => c.RemainingQty);

            string? occMsg = null;
            if (reqTotal > totalAvailable)
            {
                var last = candidateLines[^1];
                occMsg = await quantityEngine.BuildOccupiedDetailMessageAsync(
                    sourcePageCode, last.SourceId, last.SourceLineId, last.RowNo, last.Remaining.EffectiveRemaining, ct: ct);
            }

            var eval = TransitionQuantityEngine.EvaluateOverLimit(
                rule, reqTotal, totalAvailable, paramSnapshot, null, hasOverridePerm, request.OverrideReason, occMsg);
            eval.EnsureAllowed();

            for (var i = 0; i < seqResult.Lines.Count; i++)
            {
                var al = seqResult.Lines[i];
                var cand = candidateLines[i];
                var qty = al.AllocatedQty;
                if (i == seqResult.Lines.Count - 1 && seqResult.UnallocatedQty > 0m && eval.SplitQty == 0m)
                {
                    qty += seqResult.UnallocatedQty;
                }
                if (qty > 0m)
                {
                    allocatedLines.Add((cand.SourceId, cand.SourceLineId, cand.Header, cand.Line, qty));
                }
            }
            splitQty = eval.SplitQty;
        }
        else
        {
            foreach (var cand in candidateLines)
            {
                var reqQty = cand.ExplicitQty ?? cand.Remaining.EffectiveRemaining;
                if (reqQty <= 0m)
                    continue;

                string? occMsg = null;
                if (reqQty > cand.Remaining.EffectiveRemaining)
                {
                    occMsg = await quantityEngine.BuildOccupiedDetailMessageAsync(
                        sourcePageCode, cand.SourceId, cand.SourceLineId, cand.RowNo, cand.Remaining.EffectiveRemaining, ct: ct);
                }

                var eval = TransitionQuantityEngine.EvaluateOverLimit(
                    rule, reqQty, cand.Remaining.EffectiveRemaining, paramSnapshot, null, hasOverridePerm, request.OverrideReason, occMsg);
                eval.EnsureAllowed();

                if (eval.MainQty > 0m)
                {
                    allocatedLines.Add((cand.SourceId, cand.SourceLineId, cand.Header, cand.Line, eval.MainQty));
                }
                splitQty += eval.SplitQty;
            }
        }

        if (allocatedLines.Count == 0 && splitQty <= 0m)
        {
            throw new BizException("可下推数量为 0", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        // 组装目标单据载荷
        var primary = allocatedLines.Count > 0 ? allocatedLines[0] : (candidateLines[0].SourceId, candidateLines[0].SourceLineId, candidateLines[0].Header, candidateLines[0].Line, 0m);
        var headMap = await TransitionMetadataHelper.BuildTargetHeaderMapAsync(
            rule, srcConfig, targetConfig, primary.Header, primary.Line, sceneDefaultResolver, currentUser, orgId, ct);

        if (request.HeadOverrides is not null)
        {
            foreach (var kv in request.HeadOverrides)
            {
                headMap[kv.Key] = JsonSerializer.Deserialize<object>(kv.Value.GetRawText(), TransitionMetadataHelper.JsonOptions);
            }
        }

        var detailList = new List<Dictionary<string, object?>>(allocatedLines.Count);
        var lineLinks = new List<SourceLineLinkInput>(allocatedLines.Count);

        for (var i = 0; i < allocatedLines.Count; i++)
        {
            var item = allocatedLines[i];
            var lineMap = await TransitionMetadataHelper.BuildTargetLineMapAsync(
                rule, srcConfig, targetConfig, item.Header, item.Line, item.Qty, sceneDefaultResolver, currentUser, orgId, ct);

            if (request.LineOverrides is not null && i < request.LineOverrides.Count)
            {
                foreach (var kv in request.LineOverrides[i])
                {
                    lineMap[kv.Key] = JsonSerializer.Deserialize<object>(kv.Value.GetRawText(), TransitionMetadataHelper.JsonOptions);
                }
            }

            detailList.Add(lineMap);
            lineLinks.Add(new SourceLineLinkInput(item.SourceId, item.SourceLineId, TargetRowIndex: i, Qty: item.Qty));
        }

        var createBodyDict = new Dictionary<string, object?>(headMap, StringComparer.Ordinal);
        if (!string.Equals(rule.Target.Detail, "header", StringComparison.OrdinalIgnoreCase))
        {
            createBodyDict[rule.Target.Detail] = detailList;
        }
        var createBodyJson = JsonSerializer.SerializeToElement(createBodyDict, AdminJsonOptions.Default);

        var pipeline = serviceProvider.GetRequiredService<LowCodeCommandPipeline>();
        var execState = new TransitionRuntimeExecutionState
        {
            OverrideReason = request.OverrideReason,
            Depth = TransitionRuntimeExecutionScope.Current?.Depth ?? 1,
            SkipPermissionCheck = true
        };

        long targetId;
        string? targetDocNo;
        int targetDocStatus = 0;

        using (TransitionRuntimeExecutionScope.Push(execState))
        {
            var createRes = await pipeline.ExecuteCreateAsync(
                rule.Target.Page,
                createBodyJson,
                new RuntimeCreateOptions
                {
                    ActionName = "下推生成",
                    UseExistingTransaction = true,
                    SkipPermissionCheck = true,
                    IdempotencyKey = request.IdempotencyKey,
                    SourceLink = new SourceLinkInput(
                        FromPage: sourcePageCode,
                        FromId: primary.SourceId,
                        FromLineId: lineLinks.Count == 1 ? lineLinks[0].FromLineId : null,
                        Qty: lineLinks.Sum(x => x.Qty),
                        RuleCode: rule.Code,
                        Action: "convert",
                        LineLinks: lineLinks)
                },
                LoadRecordAfterCommandInternalAsync,
                ct);

            targetId = createRes.RecordId ?? 0;
            targetDocNo = createRes.DocNo;

            if (LowCodeTableSchemaHelper.IsAuditEnabled(targetConfig))
            {
                if (string.Equals(rule.TargetStatus, "confirmed", StringComparison.OrdinalIgnoreCase))
                {
                    await pipeline.ExecuteStatusAsync(rule.Target.Page, new RuntimeStatusChangeRequest { Ids = [targetId], To = 1 }, ct);
                    targetDocStatus = 1;
                }
                else if (string.Equals(rule.TargetStatus, "audited", StringComparison.OrdinalIgnoreCase))
                {
                    await pipeline.ExecuteStatusAsync(rule.Target.Page, new RuntimeStatusChangeRequest { Ids = [targetId], To = 1 }, ct);
                    await pipeline.ExecuteStatusAsync(rule.Target.Page, new RuntimeStatusChangeRequest { Ids = [targetId], To = 2 }, ct);
                    targetDocStatus = 2;
                }
            }
        }

        string? splitPage = null;
        long? splitId = null;
        string? splitDocNo = null;

        if (splitQty > 0m && !string.IsNullOrWhiteSpace(rule.OverLimit?.ToPage))
        {
            splitPage = rule.OverLimit.ToPage.Trim();
            var splitLoaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, splitPage, ct)
                ?? throw new BizException($"拆单目标页面 '{splitPage}' 不存在或尚未发布", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            var splitConfig = splitLoaded.Config;

            var splitBodyDict = BuildSplitDocumentPayload(splitConfig, primary.Header, primary.Line, splitQty);
            var splitBodyJson = JsonSerializer.SerializeToElement(splitBodyDict, AdminJsonOptions.Default);

            var splitRes = await pipeline.ExecuteCreateAsync(
                splitPage,
                splitBodyJson,
                new RuntimeCreateOptions
                {
                    ActionName = "超额拆单",
                    UseExistingTransaction = true,
                    SkipPermissionCheck = true,
                    SourceLink = new SourceLinkInput(
                        FromPage: sourcePageCode,
                        FromId: primary.SourceId,
                        FromLineId: primary.SourceLineId,
                        Qty: splitQty,
                        RuleCode: null,
                        Action: "split",
                        LineLinks: [new SourceLineLinkInput(primary.SourceId, primary.SourceLineId, TargetRowIndex: 0, Qty: splitQty)])
                },
                LoadRecordAfterCommandInternalAsync,
                ct);

            splitId = splitRes.RecordId;
            splitDocNo = splitRes.DocNo;
        }

        return new TransitionConvertResponse
        {
            RuleCode = rule.Code,
            TargetPage = rule.Target.Page,
            TargetId = targetId,
            TargetDocNo = targetDocNo,
            TargetDocStatus = targetDocStatus,
            SplitTargetPage = splitPage,
            SplitTargetId = splitId,
            SplitTargetDocNo = splitDocNo
        };
    }

    public async Task<TraceResponse> TraceAsync(
        string pageCode,
        long recordId,
        string? direction = "both",
        int depth = 3,
        CancellationToken ct = default)
    {
        var (userId, tenantId, _) = RequireAuthContext();
        await EnsurePermissionAsync(userId, tenantId, pageCode, PermissionActions.Select, ct);

        var normDir = direction?.Trim().ToLowerInvariant() switch
        {
            "up" => "up",
            "down" => "down",
            _ => "both"
        };
        var maxDepth = Math.Clamp(depth, 1, 10);

        var rootNode = await LoadTraceNodeAsync(pageCode, recordId, tenantId, depth: 0, direction: "root", qty: 0m, isSuperseded: false, ct)
            ?? throw new BizException($"单据 {pageCode}#{recordId} 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var nodesByKey = new Dictionary<string, TraceNodeDto>(StringComparer.OrdinalIgnoreCase)
        {
            [rootNode.NodeKey] = rootNode
        };
        var edgeSet = new HashSet<string>(StringComparer.Ordinal);
        var edges = new List<TraceEdgeDto>();

        if (normDir is "up" or "both")
        {
            await TraverseTraceAsync(pageCode, recordId, tenantId, maxDepth, goUp: true, nodesByKey, edgeSet, edges, ct);
        }
        if (normDir is "down" or "both")
        {
            await TraverseTraceAsync(pageCode, recordId, tenantId, maxDepth, goUp: false, nodesByKey, edgeSet, edges, ct);
        }

        var allNodes = nodesByKey.Values.OrderBy(n => n.Depth).ThenBy(n => n.PageCode).ThenBy(n => n.RecordId).ToList();
        var groups = allNodes
            .GroupBy(n => n.PageCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new TracePageGroupDto
                {
                    PageCode = g.Key,
                    PageName = g.First().PageName,
                    Count = g.Count(),
                    Items = g.ToList()
                },
                StringComparer.OrdinalIgnoreCase);

        return new TraceResponse
        {
            Root = rootNode,
            IsNoSource = rootNode.NoSource,
            Nodes = allNodes,
            Edges = edges,
            GroupsByPage = groups
        };
    }

    private async Task TraverseTraceAsync(
        string startPage,
        long startId,
        long tenantId,
        int maxDepth,
        bool goUp,
        Dictionary<string, TraceNodeDto> nodesByKey,
        HashSet<string> edgeSet,
        List<TraceEdgeDto> edges,
        CancellationToken ct)
    {
        var visited = new HashSet<(string Page, long Id)>();
        var queue = new Queue<(string Page, long Id, int Depth)>();
        queue.Enqueue((startPage, startId, 0));

        var startKey = $"{startPage}:{startId}";
        while (queue.Count > 0)
        {
            var (curPage, curId, curDepth) = queue.Dequeue();
            if (curDepth >= maxDepth || !visited.Add((curPage.ToLowerInvariant(), curId)))
                continue;

            var links = goUp
                ? await db.Queryable<LcDocLink>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && (l.IsActive || l.IsSuperseded)
                             && l.ToPage == curPage && l.ToId == curId)
                    .OrderBy(l => l.Id)
                    .ToListAsync(ct)
                : await db.Queryable<LcDocLink>()
                    .Where(l => l.TenantId == tenantId && !l.IsDeleted && (l.IsActive || l.IsSuperseded)
                             && l.FromPage == curPage && l.FromId == curId)
                    .OrderBy(l => l.Id)
                    .ToListAsync(ct);

            foreach (var link in links)
            {
                var edgeKey = $"{link.FromPage}:{link.FromId}:{link.FromLineId ?? 0}->{link.ToPage}:{link.ToId}:{link.ToLineId ?? 0}:{link.RuleCode}:{link.IsSuperseded}";
                var addedEdge = edgeSet.Add(edgeKey);
                if (addedEdge)
                {
                    edges.Add(new TraceEdgeDto
                    {
                        FromPage = link.FromPage,
                        FromId = link.FromId,
                        FromLineId = link.FromLineId,
                        ToPage = link.ToPage,
                        ToId = link.ToId,
                        ToLineId = link.ToLineId,
                        Qty = link.Qty,
                        RuleCode = link.RuleCode,
                        Action = link.Action,
                        IsActive = link.IsActive,
                        IsSuperseded = link.IsSuperseded
                    });
                }

                var nextPage = goUp ? link.FromPage : link.ToPage;
                var nextId = goUp ? link.FromId : link.ToId;
                var nextKey = $"{nextPage}:{nextId}";

                if (!nodesByKey.TryGetValue(nextKey, out var existingNode))
                {
                    var node = await LoadTraceNodeAsync(
                        nextPage, nextId, tenantId, curDepth + 1, goUp ? "up" : "down",
                        link.Qty, link.IsSuperseded, ct);
                    if (node is not null)
                    {
                        nodesByKey[nextKey] = node;
                        queue.Enqueue((nextPage, nextId, curDepth + 1));
                    }
                }
                else if (addedEdge && !string.Equals(nextKey, startKey, StringComparison.OrdinalIgnoreCase))
                {
                    existingNode.Qty += link.Qty;
                    existingNode.IsSuperseded = existingNode.IsSuperseded && link.IsSuperseded;
                }
            }
        }
    }

    private async Task<TraceNodeDto?> LoadTraceNodeAsync(
        string pageCode,
        long recordId,
        long tenantId,
        int depth,
        string direction,
        decimal qty,
        bool isSuperseded,
        CancellationToken ct)
    {
        var loaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, pageCode, ct);
        if (loaded is null)
            return null;

        var (page, config) = loaded.Value;
        var rawHeader = await TransitionMetadataHelper.LoadRawHeaderAsync(db, config, recordId, tenantId, systemSourceRegistry);
        if (rawHeader is null)
            return null;

        var typed = TransitionMetadataHelper.ReadTypedHeaderValues(config, rawHeader, systemSourceRegistry);
        var docNo = TransitionMetadataHelper.ResolveDocNo(config, typed, recordId);
        var docStatus = typed.TryGetValue("doc_status", out var ds) ? Convert.ToInt32(ds, CultureInfo.InvariantCulture) : 0;
        var progress = typed.TryGetValue("progress", out var pr) ? Convert.ToInt32(pr, CultureInfo.InvariantCulture) : 0;
        var noSource = typed.TryGetValue("no_source", out var ns) && ns is bool b && b;

        return new TraceNodeDto
        {
            NodeKey = $"{page.Code}:{recordId}",
            PageCode = page.Code,
            PageName = string.IsNullOrWhiteSpace(config.Basic.Name) ? page.Name : config.Basic.Name,
            RecordId = recordId,
            DocNo = docNo,
            Title = $"{(string.IsNullOrWhiteSpace(config.Basic.Name) ? page.Name : config.Basic.Name)} {docNo}",
            DocStatus = docStatus,
            Progress = progress,
            NoSource = noSource,
            IsSuperseded = isSuperseded,
            Qty = qty,
            Depth = depth,
            Direction = direction
        };
    }

    private async Task<Dictionary<string, object?>> LoadRecordAfterCommandInternalAsync(string pageCode, long id)
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var loaded = await TransitionMetadataHelper.TryLoadPublishedPageAsync(db, pageCode, CancellationToken.None);
        if (loaded is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var rawHeader = await TransitionMetadataHelper.LoadRawHeaderAsync(db, loaded.Value.Config, id, tenantId, systemSourceRegistry);
        if (rawHeader is null)
            return new Dictionary<string, object?>(StringComparer.Ordinal);

        var typed = TransitionMetadataHelper.ReadTypedHeaderValues(loaded.Value.Config, rawHeader, systemSourceRegistry);
        typed["id"] = id.ToString(CultureInfo.InvariantCulture);
        return typed;
    }

    private async Task<Dictionary<string, List<Dictionary<string, object?>>>> LoadAllTypedDetailsAsync(
        PageConfig config,
        long headerId,
        long tenantId)
    {
        var dict = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        foreach (var detail in config.Details ?? [])
        {
            var rawRows = await TransitionMetadataHelper.LoadRawDetailsAsync(
                db, config, detail.Code, headerId, tenantId, systemSourceRegistry);
            var list = new List<Dictionary<string, object?>>(rawRows.Count);
            foreach (var rawRow in rawRows)
            {
                list.Add(TransitionMetadataHelper.ReadTypedDetailValues(config, detail.Code, rawRow, systemSourceRegistry));
            }
            dict[detail.Code] = list;
        }
        return dict;
    }

    private async Task<TransitionRuleConfig> ResolveConvertRuleAsync(
        string sourcePageCode,
        string? ruleCode,
        string? targetPageCode,
        CancellationToken ct)
    {
        var rules = await TransitionMetadataHelper.LoadEnabledRulesAsync(db, ct);

        TransitionRuleConfig? matched;
        if (!string.IsNullOrWhiteSpace(ruleCode))
        {
            matched = rules.FirstOrDefault(r => string.Equals(r.Code, ruleCode.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            matched = rules.FirstOrDefault(r =>
                string.Equals(r.Trigger?.Mode?.Trim(), "convert", StringComparison.OrdinalIgnoreCase)
                && (r.Sources?.Any(s => string.Equals(s.Page?.Trim(), sourcePageCode, StringComparison.OrdinalIgnoreCase)) ?? false)
                && (string.IsNullOrWhiteSpace(targetPageCode)
                    || string.Equals(r.Target?.Page?.Trim(), targetPageCode.Trim(), StringComparison.OrdinalIgnoreCase)));
        }

        return matched ?? throw new BizException("未找到匹配的启用下推流转规则", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
    }

    private static TransitionConvertRequest ParseConvertRequestFromAction(
        PageActionConfig actionConfig,
        RuntimeActionExecuteRequest actionRequest)
    {
        var req = new TransitionConvertRequest
        {
            TransitionRule = actionConfig.TransitionRule,
            TargetPage = actionConfig.TargetPage,
            OverrideReason = actionRequest.OverrideReason ?? actionRequest.Reason,
            IdempotencyKey = actionRequest.IdempotencyKey
        };

        if (actionRequest.Payload is null)
            return req;

        if (actionRequest.Payload.TryGetValue("transitionRule", out var trEl) && trEl.ValueKind == JsonValueKind.String)
            req.TransitionRule = trEl.GetString();
        if (actionRequest.Payload.TryGetValue("ruleCode", out var rcEl) && rcEl.ValueKind == JsonValueKind.String)
            req.TransitionRule ??= rcEl.GetString();
        if (actionRequest.Payload.TryGetValue("targetPage", out var tpEl) && tpEl.ValueKind == JsonValueKind.String)
            req.TargetPage = tpEl.GetString();
        if (actionRequest.Payload.TryGetValue("overrideReason", out var orEl) && orEl.ValueKind == JsonValueKind.String)
            req.OverrideReason ??= orEl.GetString();
        if (actionRequest.Payload.TryGetValue("totalQty", out var tqEl) && tqEl.TryGetDecimal(out var tq))
            req.TotalQty = tq;
        if (actionRequest.Payload.TryGetValue("selectedLines", out var slEl) && slEl.ValueKind == JsonValueKind.Array)
            req.SelectedLines = JsonSerializer.Deserialize<List<ConvertLineSelection>>(slEl.GetRawText(), TransitionMetadataHelper.JsonOptions);
        if (actionRequest.Payload.TryGetValue("headOverrides", out var hoEl) && hoEl.ValueKind == JsonValueKind.Object)
            req.HeadOverrides = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(hoEl.GetRawText(), TransitionMetadataHelper.JsonOptions);
        if (actionRequest.Payload.TryGetValue("lineOverrides", out var loEl) && loEl.ValueKind == JsonValueKind.Array)
            req.LineOverrides = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(loEl.GetRawText(), TransitionMetadataHelper.JsonOptions);

        return req;
    }

    private static Dictionary<string, object?> BuildSplitDocumentPayload(
        PageConfig splitConfig,
        IReadOnlyDictionary<string, object?> sourceHeader,
        IReadOnlyDictionary<string, object?> sourceLine,
        decimal splitQty)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var hf in splitConfig.Header?.Fields ?? [])
        {
            if (LowCodeRuntimeValidator.IsSerialField(hf))
                continue;
            if (sourceHeader.TryGetValue(hf.Code, out var hv) && hv is not null)
                result[hf.Code] = hv;
        }

        var detail = (splitConfig.Details ?? []).FirstOrDefault(d => !string.Equals(d.Kind, "record", StringComparison.OrdinalIgnoreCase));
        if (detail is not null)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var df in detail.Fields ?? [])
            {
                if (string.Equals(df.Slot, "plan", StringComparison.OrdinalIgnoreCase))
                {
                    row[df.Code] = df.DataType == "int" ? (int)Math.Round(splitQty, 0, MidpointRounding.AwayFromZero) : splitQty;
                }
                else if (sourceLine.TryGetValue(df.Code, out var lv) && lv is not null)
                {
                    row[df.Code] = lv;
                }
            }

            var detailFields = detail.Fields ?? [];
            if (!row.Keys.Any(k => detailFields.Any(f => f.Code == k && string.Equals(f.Slot, "plan", StringComparison.OrdinalIgnoreCase))))
            {
                var qtyField = detailFields.FirstOrDefault(f => f.Code is "qty" or "plan_qty");
                if (qtyField is not null)
                {
                    row[qtyField.Code] = qtyField.DataType == "int" ? (int)Math.Round(splitQty, 0, MidpointRounding.AwayFromZero) : splitQty;
                }
            }

            result[detail.Code] = new List<Dictionary<string, object?>> { row };
        }

        return result;
    }

    private static bool MatchesKeyword(string docNo, IReadOnlyDictionary<string, object?> header, string keyword)
    {
        if (docNo.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var kv in header)
        {
            if (kv.Value is string str && str.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private (long UserId, long TenantId, long OrgId) RequireAuthContext()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        if (tenantId <= 0)
            throw new BizException("租户上下文缺失", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);

        return (currentUser.UserId.Value, tenantId, currentUser.OrgId ?? 0);
    }

    private async Task<bool> HasPermissionAsync(long userId, long tenantId, string permissionCode, CancellationToken ct)
    {
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return true;

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        return perms.Contains(permissionCode);
    }

    private async Task EnsurePermissionAsync(long userId, long tenantId, string pageCode, string action, CancellationToken ct)
    {
        if (!await HasPermissionAsync(userId, tenantId, $"lc:{pageCode}:{action}", ct))
        {
            throw new BizException($"没有操作权限 lc:{pageCode}:{action}", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }
    }

    private async Task<EffectiveRemainingResult> ApplyPurchaseCrossPathRemainingAsync(
        TransitionRuleConfig rule,
        string srcPage,
        long? srcLineId,
        EffectiveRemainingResult current,
        long tenantId,
        CancellationToken ct)
    {
        if (srcLineId is not > 0 || string.IsNullOrWhiteSpace(srcPage))
        {
            return current;
        }

        var sp = srcPage.Trim().ToLowerInvariant();
        var tp = rule.Target?.Page?.Trim().ToLowerInvariant() ?? string.Empty;

        decimal? customRemaining = sp switch
        {
            PurchaseDocTypes.Iqc when tp == PurchaseDocTypes.Receipt
                => await PurchaseGateHelper.ComputeIqcLinePullRemainingAsync(db, tenantId, srcLineId.Value, ct),
            PurchaseDocTypes.Order when tp is PurchaseDocTypes.Delivery or PurchaseDocTypes.Receive or PurchaseDocTypes.Receipt
                => await PurchaseGateHelper.ComputeOrderLinePullRemainingAsync(db, tenantId, srcLineId.Value, ct),
            PurchaseDocTypes.Delivery when tp is PurchaseDocTypes.Receive or PurchaseDocTypes.Receipt
                => await PurchaseGateHelper.ComputeDeliveryLinePullRemainingAsync(db, tenantId, srcLineId.Value, ct),
            PurchaseDocTypes.Receive when tp is PurchaseDocTypes.TempReceipt or PurchaseDocTypes.Receipt
                => await PurchaseGateHelper.ComputeReceiveLinePullRemainingAsync(db, tenantId, srcLineId.Value, ct),
            _ => null
        };

        if (!customRemaining.HasValue)
        {
            return current;
        }

        var remaining = Math.Max(0m, customRemaining.Value);
        var effectiveRemaining = current.LimitValues.Count > 0
            ? Math.Max(0m, Math.Min(remaining, current.LimitValues.Min()))
            : remaining;

        var calc = current.SourceCalculation with { Remaining = remaining };
        return new EffectiveRemainingResult(calc, current.LimitValues, effectiveRemaining);
    }
}
