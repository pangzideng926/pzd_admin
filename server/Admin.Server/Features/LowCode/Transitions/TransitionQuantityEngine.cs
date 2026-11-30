using System.Data;
using System.Globalization;
using System.Text.Json;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.LowCode.SystemBinding;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单行剩余数量计算明细结果。
/// </summary>
public sealed record RemainingCalculationResult(
    decimal BaseRemaining,
    decimal TotalActiveLinkedQty,
    decimal NetWrittenBackToMinus,
    decimal UnwrittenLinkedQty,
    decimal Remaining);

/// <summary>
/// 叠加 <c>limits[]</c> 上限后的最终可用剩余数量结果。
/// </summary>
public sealed record EffectiveRemainingResult(
    RemainingCalculationResult SourceCalculation,
    IReadOnlyList<decimal> LimitValues,
    decimal EffectiveRemaining);

/// <summary>
/// 多来源顺序分摊的候选来源行。
/// </summary>
public sealed record AllocationCandidate(
    long SourceId,
    long? SourceLineId,
    decimal RemainingQty,
    string? SourcePage = null,
    string? DocNo = null,
    int? RowNo = null);

/// <summary>
/// 多来源顺序分摊后的单条分摊结果。
/// </summary>
public sealed record AllocatedSourceLine(
    long SourceId,
    long? SourceLineId,
    decimal RemainingQty,
    decimal AllocatedQty,
    string? SourcePage = null,
    string? DocNo = null,
    int? RowNo = null);

/// <summary>
/// 多来源顺序分摊总结果。
/// </summary>
public sealed record SequentialAllocationResult(
    IReadOnlyList<AllocatedSourceLine> Lines,
    decimal TotalRequested,
    decimal TotalAllocated,
    decimal UnallocatedQty);

/// <summary>
/// 超额流转评估结果。
/// </summary>
public sealed record OverLimitEvaluationResult(
    bool IsAllowed,
    bool IsOverLimit,
    string Mode,
    decimal RequestedQty,
    decimal AvailableRemaining,
    decimal AllowedMaxQty,
    decimal MainQty,
    decimal SplitQty,
    string? SplitToPage = null,
    bool UsedOverride = false,
    string? OverrideReason = null,
    bool RequiresOverrideReason = false,
    bool MissingOverridePermission = false,
    int HttpStatusCode = StatusCodes.Status200OK,
    string? ErrorMessage = null)
{
    /// <summary>若不允许放行则按结果状态码抛出 <see cref="BizException"/>。</summary>
    public void EnsureAllowed()
    {
        if (!IsAllowed)
        {
            throw new BizException(
                ErrorMessage ?? "申请数量超出剩余可流转数量",
                HttpStatusCode,
                HttpStatusCode);
        }
    }
}

/// <summary>
/// 单据流转剩余数量、上限约束、多来源顺序分摊与超额控制引擎接口（Spec §7.12）。
/// </summary>
public interface ITransitionQuantityEngine
{
    Task<EffectiveRemainingResult> ComputeSourceLineRemainingAsync(
        TransitionRuleConfig rule,
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyList<FieldConfig>? sourceFields = null,
        CancellationToken ct = default);

    Task<EffectiveRemainingResult> ComputeSourceLineRemainingExcludingTargetAsync(
        TransitionRuleConfig rule,
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyList<FieldConfig>? sourceFields,
        string? excludeTargetPage,
        long? excludeTargetId,
        CancellationToken ct = default);

    Task<string?> BuildOccupiedDetailMessageAsync(
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        int rowNo,
        decimal remaining,
        IReadOnlyCollection<string>? ruleCodes = null,
        string actionVerb = "转",
        CancellationToken ct = default);
}

/// <summary>
/// 单据流转剩余数量、上限约束、多来源顺序分摊与超额控制引擎实现（Spec §7.12）。
/// </summary>
public sealed class TransitionQuantityEngine(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : ITransitionQuantityEngine
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// 基于来源行字段字典、有效关联占用与已回写净量计算单行剩余数量（纯计算入口）。
    /// </summary>
    public static RemainingCalculationResult CalculateRemaining(
        TransitionRemainingFormula formula,
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyList<FieldConfig>? sourceFields,
        decimal totalActiveLinkedQty,
        decimal netWrittenBackToMinus)
    {
        ArgumentNullException.ThrowIfNull(formula);
        ArgumentNullException.ThrowIfNull(sourceRow);

        var plusSum = SumFormulaTerms(formula.Plus, sourceRow, sourceFields);
        var minusSum = SumFormulaTerms(formula.Minus, sourceRow, sourceFields);
        var baseRemaining = plusSum - minusSum;

        var clampedLinked = Math.Max(0m, totalActiveLinkedQty);
        var clampedWrittenBack = Math.Max(0m, netWrittenBackToMinus);
        var unwrittenLinkedQty = Math.Max(0m, clampedLinked - clampedWrittenBack);
        var remaining = Math.Max(0m, baseRemaining - unwrittenLinkedQty);

        return new RemainingCalculationResult(
            BaseRemaining: baseRemaining,
            TotalActiveLinkedQty: clampedLinked,
            NetWrittenBackToMinus: clampedWrittenBack,
            UnwrittenLinkedQty: unwrittenLinkedQty,
            Remaining: remaining);
    }

    /// <summary>
    /// 基于来源行字典与关联/回写记录集合计算单行剩余数量（自动按规则或共享 <c>Pool</c> 合并过滤）。
    /// </summary>
    public static RemainingCalculationResult CalculateRemaining(
        TransitionRemainingFormula formula,
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyList<FieldConfig>? sourceFields,
        IReadOnlyList<LcDocLink> activeLinks,
        IReadOnlyList<LcWritebackLog> writebackLogs,
        TransitionRuleConfig rule,
        IReadOnlyCollection<string>? poolRuleCodes = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        var effectiveRuleCodes = BuildEffectiveRuleCodeSet(rule, poolRuleCodes);

        var totalActiveLinkedQty = 0m;
        foreach (var link in activeLinks)
        {
            if (link.IsDeleted || !link.IsActive || link.IsSuperseded)
                continue;

            if (!MatchesRuleSet(link.RuleCode, effectiveRuleCodes))
                continue;

            totalActiveLinkedQty += link.Qty;
        }

        var minusFieldNames = ResolveTargetFieldNames(formula.Minus, sourceFields);
        var netWrittenBackToMinus = ComputeNetWritebackSum(writebackLogs, effectiveRuleCodes, minusFieldNames);

        return CalculateRemaining(formula, sourceRow, sourceFields, totalActiveLinkedQty, netWrittenBackToMinus);
    }

    /// <summary>
    /// 在基础剩余数量与全部 <c>limits[]</c> 上限值之间取最小值（不低于 0）。
    /// </summary>
    public static decimal ComputeEffectiveRemaining(decimal baseSourceRemaining, IEnumerable<decimal> limitValues)
    {
        var min = baseSourceRemaining;
        foreach (var limit in limitValues)
        {
            if (limit < min)
            {
                min = limit;
            }
        }

        return Math.Max(0m, min);
    }

    /// <summary>
    /// 多来源按选择顺序依次分摊本次总数量（从前向后逐行扣除）。
    /// </summary>
    public static SequentialAllocationResult AllocateSequentially(
        IReadOnlyList<AllocationCandidate> candidates,
        decimal requestedQty)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var remainingToAllocate = Math.Max(0m, requestedQty);
        var allocatedLines = new List<AllocatedSourceLine>(candidates.Count);
        var totalAllocated = 0m;

        foreach (var candidate in candidates)
        {
            var available = Math.Max(0m, candidate.RemainingQty);
            var take = remainingToAllocate > 0m ? Math.Min(available, remainingToAllocate) : 0m;
            remainingToAllocate -= take;
            totalAllocated += take;

            allocatedLines.Add(new AllocatedSourceLine(
                SourceId: candidate.SourceId,
                SourceLineId: candidate.SourceLineId,
                RemainingQty: available,
                AllocatedQty: take,
                SourcePage: candidate.SourcePage,
                DocNo: candidate.DocNo,
                RowNo: candidate.RowNo));
        }

        return new SequentialAllocationResult(
            Lines: allocatedLines,
            TotalRequested: Math.Max(0m, requestedQty),
            TotalAllocated: totalAllocated,
            UnallocatedQty: remainingToAllocate);
    }

    /// <summary>
    /// 评估超额控制策略：<c>forbid</c> / <c>allowPercent</c>（固定值或参数中心 <c>{ param }</c>）/ <c>split</c> / <c>overrideWithReason</c>。
    /// </summary>
    public static OverLimitEvaluationResult EvaluateOverLimit(
        TransitionRuleConfig rule,
        decimal requestedQty,
        decimal availableRemaining,
        IParamSnapshot? paramSnapshot = null,
        ParamResolveContext? paramContext = null,
        bool hasOverridePermission = false,
        string? overrideReason = null,
        string? occupiedDetailMessage = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        var clampedRemaining = Math.Max(0m, availableRemaining);
        var mode = rule.OverLimit?.Mode?.Trim() ?? "forbid";

        if (requestedQty <= clampedRemaining)
        {
            return new OverLimitEvaluationResult(
                IsAllowed: true,
                IsOverLimit: false,
                Mode: mode,
                RequestedQty: requestedQty,
                AvailableRemaining: clampedRemaining,
                AllowedMaxQty: clampedRemaining,
                MainQty: requestedQty,
                SplitQty: 0m);
        }

        var allowedMax = clampedRemaining;

        if (string.Equals(mode, "allowPercent", StringComparison.Ordinal))
        {
            var percent = ResolveOverLimitPercent(rule.OverLimit?.Percent, paramSnapshot, paramContext);
            if (percent > 0m)
            {
                allowedMax = clampedRemaining * (1m + percent / 100m);
            }

            if (requestedQty <= allowedMax)
            {
                return new OverLimitEvaluationResult(
                    IsAllowed: true,
                    IsOverLimit: true,
                    Mode: mode,
                    RequestedQty: requestedQty,
                    AvailableRemaining: clampedRemaining,
                    AllowedMaxQty: allowedMax,
                    MainQty: requestedQty,
                    SplitQty: 0m);
            }
        }
        else if (string.Equals(mode, "split", StringComparison.Ordinal))
        {
            var mainQty = clampedRemaining;
            var splitQty = requestedQty - mainQty;
            return new OverLimitEvaluationResult(
                IsAllowed: true,
                IsOverLimit: true,
                Mode: mode,
                RequestedQty: requestedQty,
                AvailableRemaining: clampedRemaining,
                AllowedMaxQty: clampedRemaining,
                MainQty: mainQty,
                SplitQty: splitQty,
                SplitToPage: rule.OverLimit?.ToPage);
        }

        if (rule.OverrideWithReason)
        {
            if (!string.IsNullOrWhiteSpace(overrideReason))
            {
                if (!hasOverridePermission)
                {
                    return new OverLimitEvaluationResult(
                        IsAllowed: false,
                        IsOverLimit: true,
                        Mode: mode,
                        RequestedQty: requestedQty,
                        AvailableRemaining: clampedRemaining,
                        AllowedMaxQty: allowedMax,
                        MainQty: 0m,
                        SplitQty: 0m,
                        MissingOverridePermission: true,
                        HttpStatusCode: StatusCodes.Status403Forbidden,
                        ErrorMessage: $"缺少超额放行独立权限 lc:{rule.Target?.Page}:action:override");
                }

                return new OverLimitEvaluationResult(
                    IsAllowed: true,
                    IsOverLimit: true,
                    Mode: mode,
                    RequestedQty: requestedQty,
                    AvailableRemaining: clampedRemaining,
                    AllowedMaxQty: allowedMax,
                    MainQty: requestedQty,
                    SplitQty: 0m,
                    UsedOverride: true,
                    OverrideReason: overrideReason.Trim());
            }

            if (hasOverridePermission)
            {
                return new OverLimitEvaluationResult(
                    IsAllowed: false,
                    IsOverLimit: true,
                    Mode: mode,
                    RequestedQty: requestedQty,
                    AvailableRemaining: clampedRemaining,
                    AllowedMaxQty: allowedMax,
                    MainQty: 0m,
                    SplitQty: 0m,
                    RequiresOverrideReason: true,
                    HttpStatusCode: StatusCodes.Status422UnprocessableEntity,
                    ErrorMessage: string.IsNullOrWhiteSpace(occupiedDetailMessage)
                        ? $"申请数量 {FormatQty(requestedQty)} 超出允许上限 {FormatQty(allowedMax)}，超额放行请填写原因"
                        : $"{occupiedDetailMessage}（超额放行请填写原因）");
            }
        }

        var message = !string.IsNullOrWhiteSpace(occupiedDetailMessage)
            ? occupiedDetailMessage
            : $"申请数量 {FormatQty(requestedQty)} 超出可用上限 {FormatQty(allowedMax)}";

        return new OverLimitEvaluationResult(
            IsAllowed: false,
            IsOverLimit: true,
            Mode: mode,
            RequestedQty: requestedQty,
            AvailableRemaining: clampedRemaining,
            AllowedMaxQty: allowedMax,
            MainQty: 0m,
            SplitQty: 0m,
            HttpStatusCode: StatusCodes.Status422UnprocessableEntity,
            ErrorMessage: message);
    }

    /// <summary>
    /// 构造精准占单提示文案：<c>第 {rowNo} 行剩余可转 {remaining}，已被 {occupierName} 于 {time} 的 {docNo} 引用 {qty}</c>。
    /// </summary>
    public static string FormatOccupiedMessage(
        int rowNo,
        decimal remaining,
        string occupierName,
        DateTime occupiedAt,
        string docNo,
        decimal qty,
        string actionVerb = "转")
    {
        var effectiveTime = occupiedAt.Kind == DateTimeKind.Utc
            ? occupiedAt.ToLocalTime()
            : occupiedAt;
        var timeText = effectiveTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        var safeOccupier = string.IsNullOrWhiteSpace(occupierName) ? "其他用户" : occupierName.Trim();
        var safeDocNo = string.IsNullOrWhiteSpace(docNo) ? "下游单据" : docNo.Trim();
        var safeVerb = string.IsNullOrWhiteSpace(actionVerb) ? "转" : actionVerb.Trim();

        return $"第 {rowNo} 行剩余可{safeVerb} {FormatQty(Math.Max(0m, remaining))}，已被 {safeOccupier} 于 {timeText} 的 {safeDocNo} 引用 {FormatQty(qty)}";
    }

    public Task<EffectiveRemainingResult> ComputeSourceLineRemainingAsync(
        TransitionRuleConfig rule,
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyList<FieldConfig>? sourceFields = null,
        CancellationToken ct = default)
        => ComputeSourceLineRemainingExcludingTargetAsync(
            rule, sourcePage, sourceId, sourceLineId, sourceRow, sourceFields,
            excludeTargetPage: null, excludeTargetId: null, ct);

    public async Task<EffectiveRemainingResult> ComputeSourceLineRemainingExcludingTargetAsync(
        TransitionRuleConfig rule,
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        IReadOnlyDictionary<string, object?> sourceRow,
        IReadOnlyList<FieldConfig>? sourceFields,
        string? excludeTargetPage,
        long? excludeTargetId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(sourceRow);

        var poolRuleCodes = await ResolvePoolRuleCodesAsync(rule, ct);
        var links = await QueryActiveLinksForSourceAsync(sourcePage, sourceId, sourceLineId, ct);
        if (!string.IsNullOrWhiteSpace(excludeTargetPage) && excludeTargetId.HasValue)
        {
            links = links
                .Where(l => !(string.Equals(l.ToPage, excludeTargetPage, StringComparison.OrdinalIgnoreCase)
                              && l.ToId == excludeTargetId.Value))
                .ToList();
        }
        if (rule.Supersede && !string.IsNullOrWhiteSpace(rule.Code))
        {
            links = links
                .Where(l => !string.Equals(l.RuleCode, rule.Code, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var writebacks = await QueryWritebackLogsAsync(sourcePage, sourceId, sourceLineId, ct);

        var srcCalc = CalculateRemaining(
            rule.Remaining,
            sourceRow,
            sourceFields,
            links,
            writebacks,
            rule,
            poolRuleCodes);

        var limitValues = new List<decimal>();
        if (rule.Limits is { Count: > 0 })
        {
            foreach (var limit in rule.Limits)
            {
                var limitValue = await ComputeLimitRemainingAsync(
                    limit,
                    rule,
                    poolRuleCodes,
                    sourcePage,
                    sourceId,
                    sourceLineId,
                    sourceRow,
                    sourceFields,
                    links,
                    writebacks,
                    excludeTargetPage,
                    excludeTargetId,
                    ct);
                if (limitValue.HasValue)
                {
                    limitValues.Add(limitValue.Value);
                }
            }
        }

        var effective = ComputeEffectiveRemaining(srcCalc.Remaining, limitValues);
        return new EffectiveRemainingResult(srcCalc, limitValues, effective);
    }

    public async Task<string?> BuildOccupiedDetailMessageAsync(
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        int rowNo,
        decimal remaining,
        IReadOnlyCollection<string>? ruleCodes = null,
        string actionVerb = "转",
        CancellationToken ct = default)
    {
        var links = await QueryActiveLinksForSourceAsync(sourcePage, sourceId, sourceLineId, ct);
        var filtered = links
            .Where(l => !l.IsDeleted && l.IsActive && !l.IsSuperseded)
            .Where(l => ruleCodes is null || ruleCodes.Count == 0 || MatchesRuleSet(l.RuleCode, ruleCodes))
            .OrderByDescending(l => l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .ToList();

        if (filtered.Count == 0)
        {
            return null;
        }

        var latest = filtered[0];
        var occupierName = await ResolveUserNameAsync(latest.CreatedBy, ct);
        var docNo = await ResolveDocNoAsync(latest.ToPage, latest.ToId, ct);

        return FormatOccupiedMessage(
            rowNo: rowNo,
            remaining: remaining,
            occupierName: occupierName,
            occupiedAt: latest.CreatedAt,
            docNo: docNo,
            qty: latest.Qty,
            actionVerb: actionVerb);
    }

    private async Task<decimal?> ComputeLimitRemainingAsync(
        TransitionLimitSpec limit,
        TransitionRuleConfig rule,
        IReadOnlyCollection<string> poolRuleCodes,
        string currentPage,
        long currentId,
        long? currentLineId,
        IReadOnlyDictionary<string, object?> currentRow,
        IReadOnlyList<FieldConfig>? currentFields,
        IReadOnlyList<LcDocLink> currentLinks,
        IReadOnlyList<LcWritebackLog> currentWritebacks,
        string? excludeTargetPage,
        long? excludeTargetId,
        CancellationToken ct)
    {
        var limitFormula = new TransitionRemainingFormula
        {
            Plus = limit.Plus ?? [],
            Minus = limit.Minus ?? []
        };

        if (string.Equals(limit.Via, "source", StringComparison.OrdinalIgnoreCase))
        {
            var calc = CalculateRemaining(
                limitFormula,
                currentRow,
                currentFields,
                currentLinks,
                currentWritebacks,
                rule,
                poolRuleCodes);
            return calc.Remaining;
        }

        if (limit.Via.StartsWith("origin:", StringComparison.OrdinalIgnoreCase))
        {
            var originPage = limit.Via["origin:".Length..].Trim();
            if (string.IsNullOrWhiteSpace(originPage))
            {
                return null;
            }

            var originRefs = await TraceToOriginAsync(currentPage, currentId, currentLineId, originPage, ct);
            if (originRefs.Count == 0)
            {
                return null;
            }

            var originConfig = await LoadPublishedPageConfigAsync(originPage, ct);
            if (originConfig is null)
            {
                return null;
            }

            var originFields = GetEndpointFields(originConfig, limit.Detail);
            var minusNames = ResolveTargetFieldNames(limitFormula.Minus, originFields);
            HashSet<string> effectiveRuleSet;
            if (!string.IsNullOrWhiteSpace(rule.Pool))
            {
                effectiveRuleSet = new HashSet<string>(poolRuleCodes, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var matchingOriginRules = await LoadRuleCodesAffectingFieldsAsync(originPage, limit.Page, limit.Detail, minusNames, ct);
                effectiveRuleSet = matchingOriginRules.Count > 0
                    ? matchingOriginRules
                    : new HashSet<string>(poolRuleCodes, StringComparer.OrdinalIgnoreCase);
            }

            decimal totalOriginRemaining = 0m;

            foreach (var (originId, originLineId) in originRefs)
            {
                var originRow = await LoadRawRowAsync(originConfig, limit.Detail, originId, originLineId, ct);
                if (originRow is null)
                {
                    continue;
                }

                var originLinks = await QueryActiveLinksForSourceAsync(originPage, originId, originLineId, ct);
                if (!string.IsNullOrWhiteSpace(excludeTargetPage) && excludeTargetId.HasValue)
                {
                    originLinks = originLinks
                        .Where(l => !(string.Equals(l.ToPage, excludeTargetPage, StringComparison.OrdinalIgnoreCase)
                                      && l.ToId == excludeTargetId.Value))
                        .ToList();
                }

                var countedLinks = originLinks
                    .Where(l => !l.IsDeleted && l.IsActive && !l.IsSuperseded && MatchesRuleSet(l.RuleCode, effectiveRuleSet))
                    .ToList();
                var totalActive = countedLinks.Sum(l => l.Qty);

                var originWritebacks = await QueryWritebackLogsAsync(originPage, originId, originLineId, ct);
                var countedTargets = countedLinks
                    .Select(l => (Page: l.ToPage.ToLowerInvariant(), l.ToId))
                    .ToHashSet();
                var scopedWritebacks = countedTargets.Count == 0
                    ? new List<LcWritebackLog>()
                    : originWritebacks
                        .Where(w => countedTargets.Contains((w.TargetPage.ToLowerInvariant(), w.TargetId)))
                        .ToList();
                var netWrittenBack = ComputeNetWritebackSum(scopedWritebacks, effectiveRuleSet, minusNames);

                var calc = CalculateRemaining(limitFormula, originRow, originFields, totalActive, netWrittenBack);
                totalOriginRemaining += calc.Remaining;
            }

            return totalOriginRemaining;
        }

        return null;
    }

    private async Task<HashSet<string>> LoadRuleCodesAffectingFieldsAsync(
        string originPage,
        string targetPage,
        string targetDetail,
        HashSet<string> minusFieldNames,
        CancellationToken ct)
    {
        var enabledRules = await db.Queryable<LcTransition>()
            .Where(t => t.Enabled)
            .ToListAsync(ct);

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in enabledRules)
        {
            if (string.IsNullOrWhiteSpace(entity.ConfigJson))
                continue;

            try
            {
                var parsed = JsonSerializer.Deserialize<TransitionRuleConfig>(entity.ConfigJson, JsonOptions);
                if (parsed is null)
                    continue;

                var isFromOrigin = string.Equals(entity.SourcePage, originPage, StringComparison.OrdinalIgnoreCase)
                    || (parsed.Sources?.Any(s => string.Equals(s.Page, originPage, StringComparison.OrdinalIgnoreCase)) ?? false);
                if (!isFromOrigin)
                    continue;

                var writesToMinus = (parsed.Writebacks ?? []).Any(wb =>
                    string.Equals(wb.Page, targetPage, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(wb.Detail, targetDetail, StringComparison.OrdinalIgnoreCase)
                    && minusFieldNames.Contains(wb.Field));

                if (writesToMinus)
                {
                    set.Add(entity.Code);
                }
            }
            catch (JsonException)
            {
                // ignore
            }
        }

        return set;
    }

    private async Task<List<(long RecordId, long? LineId)>> TraceToOriginAsync(
        string startPage,
        long startId,
        long? startLineId,
        string targetOriginPage,
        CancellationToken ct)
    {
        var results = new List<(long RecordId, long? LineId)>();
        var visited = new HashSet<(string Page, long Id, long? LineId)>();
        var queue = new Queue<(string Page, long Id, long? LineId, int Depth)>();
        queue.Enqueue((startPage, startId, startLineId, 0));

        const int maxDepth = 10;
        while (queue.Count > 0)
        {
            var (page, id, lineId, depth) = queue.Dequeue();
            if (depth >= maxDepth || !visited.Add((page, id, lineId)))
                continue;

            var upstreamLinks = await db.Queryable<LcDocLink>()
                .Where(l => l.IsActive && !l.IsSuperseded && l.ToPage == page && l.ToId == id)
                .WhereIF(lineId.HasValue, l => l.ToLineId == null || l.ToLineId == lineId!.Value)
                .ToListAsync(ct);

            foreach (var link in upstreamLinks)
            {
                if (string.Equals(link.FromPage, targetOriginPage, StringComparison.OrdinalIgnoreCase))
                {
                    var key = (link.FromId, link.FromLineId);
                    if (!results.Contains(key))
                    {
                        results.Add(key);
                    }
                }
                else
                {
                    queue.Enqueue((link.FromPage, link.FromId, link.FromLineId, depth + 1));
                }
            }
        }

        return results;
    }

    private async Task<HashSet<string>> ResolvePoolRuleCodesAsync(TransitionRuleConfig rule, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(rule.Code))
        {
            set.Add(rule.Code.Trim());
        }

        var pool = rule.Pool?.Trim();
        if (string.IsNullOrWhiteSpace(pool))
        {
            return set;
        }

        var enabledRules = await db.Queryable<LcTransition>()
            .Where(t => t.Enabled)
            .ToListAsync(ct);

        foreach (var entity in enabledRules)
        {
            if (string.IsNullOrWhiteSpace(entity.ConfigJson))
                continue;

            try
            {
                var parsed = JsonSerializer.Deserialize<TransitionRuleConfig>(entity.ConfigJson, JsonOptions);
                if (parsed is not null && string.Equals(parsed.Pool?.Trim(), pool, StringComparison.OrdinalIgnoreCase))
                {
                    set.Add(entity.Code);
                }
            }
            catch (JsonException)
            {
                // ignore malformed config
            }
        }

        return set;
    }

    private async Task<HashSet<string>> LoadRuleCodesFromSourcePageAsync(string sourcePage, CancellationToken ct)
    {
        var enabledRules = await db.Queryable<LcTransition>()
            .Where(t => t.Enabled)
            .ToListAsync(ct);

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in enabledRules)
        {
            if (string.Equals(entity.SourcePage, sourcePage, StringComparison.OrdinalIgnoreCase))
            {
                set.Add(entity.Code);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entity.ConfigJson))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<TransitionRuleConfig>(entity.ConfigJson, JsonOptions);
                    if (parsed?.Sources?.Any(s => string.Equals(s.Page, sourcePage, StringComparison.OrdinalIgnoreCase)) == true)
                    {
                        set.Add(entity.Code);
                    }
                }
                catch (JsonException)
                {
                    // ignore
                }
            }
        }

        return set;
    }

    private async Task<List<LcDocLink>> QueryActiveLinksForSourceAsync(
        string sourcePage,
        long sourceId,
        long? sourceLineId,
        CancellationToken ct)
    {
        return await db.Queryable<LcDocLink>()
            .Where(l => l.IsActive && !l.IsSuperseded && l.FromPage == sourcePage && l.FromId == sourceId)
            .WhereIF(sourceLineId.HasValue, l => l.FromLineId == sourceLineId!.Value)
            .WhereIF(!sourceLineId.HasValue, l => l.FromLineId == null)
            .ToListAsync(ct);
    }

    private async Task<List<LcWritebackLog>> QueryWritebackLogsAsync(
        string writebackPage,
        long recordId,
        long? lineId,
        CancellationToken ct)
    {
        return await db.Queryable<LcWritebackLog>()
            .Where(w => w.WritebackPage == writebackPage && w.WritebackRecordId == recordId)
            .WhereIF(lineId.HasValue, w => w.WritebackLineId == lineId!.Value)
            .WhereIF(!lineId.HasValue, w => w.WritebackLineId == null)
            .ToListAsync(ct);
    }

    private async Task<PageConfig?> LoadPublishedPageConfigAsync(string pageCode, CancellationToken ct)
    {
        var page = await db.Queryable<LcPage>()
            .Where(p => p.Code == pageCode && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .FirstAsync(ct);

        if (page is null)
            return null;

        var ver = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == page.Id && v.Version == page.PublishedVersion)
            .FirstAsync(ct);

        var json = !string.IsNullOrWhiteSpace(ver?.ConfigJson) ? ver.ConfigJson : page.DraftJson;
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PageConfig>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<Dictionary<string, object?>?> LoadRawRowAsync(
        PageConfig pageConfig,
        string detailCode,
        long recordId,
        long? lineId,
        CancellationToken ct)
    {
        var tenantId = currentTenant.TenantId ?? 0;
        var isHeader = string.Equals(detailCode, "header", StringComparison.OrdinalIgnoreCase);

        string physicalTable;
        bool isSystemStorage;
        HashSet<string> systemFieldCodes;

        if (isHeader)
        {
            var schema = LowCodeTableSchemaHelper.ResolveHeaderSchema(pageConfig.Basic.Code, pageConfig, systemSourceRegistry);
            physicalTable = schema.PhysicalTable;
            isSystemStorage = schema.IsSystemStorage;
            systemFieldCodes = schema.SystemFieldCodes;
        }
        else
        {
            var schema = LowCodeTableSchemaHelper.ResolveDetailSchema(pageConfig.Basic.Code, detailCode, pageConfig, systemSourceRegistry);
            physicalTable = schema.PhysicalTable;
            isSystemStorage = schema.IsSystemStorage;
            systemFieldCodes = schema.SystemFieldCodes;
        }

        var rowId = isHeader ? recordId : (lineId ?? recordId);
        var pars = new List<SugarParameter>
        {
            new("@id", rowId),
            new("@tenantId", tenantId)
        };

        var sql = $"SELECT * FROM \"{physicalTable.Replace("\"", "\"\"")}\" WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";
        var table = await db.Ado.GetDataTableAsync(sql, pars.ToArray());
        if (table.Rows.Count == 0)
            return null;

        var raw = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var dataRow = table.Rows[0];
        foreach (DataColumn col in table.Columns)
        {
            var val = dataRow[col] is DBNull ? null : dataRow[col];
            raw[col.ColumnName] = val;
        }

        if (isSystemStorage)
        {
            foreach (var field in GetEndpointFields(pageConfig, detailCode))
            {
                var physCol = LowCodeTableSchemaHelper.GetPhysicalColumnName(field.Code, isSystemStorage, systemFieldCodes);
                if (!string.Equals(physCol, field.Code, StringComparison.OrdinalIgnoreCase)
                    && raw.TryGetValue(physCol, out var physVal)
                    && !raw.ContainsKey(field.Code))
                {
                    raw[field.Code] = physVal;
                }
            }
        }

        return raw;
    }

    private async Task<string> ResolveUserNameAsync(long userId, CancellationToken ct)
    {
        if (userId <= 0)
            return "系统用户";

        var user = await db.Queryable<SysUser>()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Name, u.Account })
            .FirstAsync(ct);

        return !string.IsNullOrWhiteSpace(user?.Name)
            ? user.Name
            : !string.IsNullOrWhiteSpace(user?.Account)
                ? user.Account
                : $"用户#{userId}";
    }

    private async Task<string> ResolveDocNoAsync(string pageCode, long recordId, CancellationToken ct)
    {
        var config = await LoadPublishedPageConfigAsync(pageCode, ct);
        if (config is null)
            return $"{pageCode}#{recordId}";

        var serialField = (config.Header?.Fields ?? []).FirstOrDefault(f =>
            string.Equals(f.Control, "serial", StringComparison.OrdinalIgnoreCase))
            ?? (config.Header?.Fields ?? []).FirstOrDefault(f =>
                f.Code.EndsWith("_no", StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.Code, "code", StringComparison.OrdinalIgnoreCase));

        if (serialField is null)
            return $"{pageCode}#{recordId}";

        var row = await LoadRawRowAsync(config, "header", recordId, null, ct);
        if (row is not null && row.TryGetValue(serialField.Code, out var val) && val is not null)
        {
            var str = Convert.ToString(val, CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(str))
                return str;
        }

        return $"{pageCode}#{recordId}";
    }

    private static decimal SumFormulaTerms(
        IReadOnlyList<string>? terms,
        IReadOnlyDictionary<string, object?> row,
        IReadOnlyList<FieldConfig>? fields)
    {
        if (terms is null || terms.Count == 0)
            return 0m;

        var total = 0m;
        foreach (var rawTerm in terms)
        {
            if (string.IsNullOrWhiteSpace(rawTerm))
                continue;

            var term = rawTerm.Trim();
            if (fields is { Count: > 0 })
            {
                var slotMatches = fields
                    .Where(f => string.Equals(f.Slot, term, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (slotMatches.Count > 0)
                {
                    foreach (var match in slotMatches)
                    {
                        total += ReadDecimalFromRow(row, match.Code);
                    }
                    continue;
                }
            }

            total += ReadDecimalFromRow(row, term);
        }

        return total;
    }

    private static decimal ReadDecimalFromRow(IReadOnlyDictionary<string, object?> row, string key)
    {
        if (row.TryGetValue(key, out var val))
        {
            return ToDecimalOrZero(val);
        }

        foreach (var kv in row)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return ToDecimalOrZero(kv.Value);
            }
        }

        return 0m;
    }

    private static decimal ToDecimalOrZero(object? val)
    {
        if (val is null or DBNull)
            return 0m;

        if (val is decimal d)
            return d;

        if (val is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Number && je.TryGetDecimal(out var dec))
                return dec;
            if (je.ValueKind == JsonValueKind.String && decimal.TryParse(je.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var sdec))
                return sdec;
            return 0m;
        }

        return decimal.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;
    }

    private static HashSet<string> BuildEffectiveRuleCodeSet(TransitionRuleConfig rule, IReadOnlyCollection<string>? poolRuleCodes)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(rule.Code))
        {
            set.Add(rule.Code.Trim());
        }

        if (poolRuleCodes is not null)
        {
            foreach (var code in poolRuleCodes)
            {
                if (!string.IsNullOrWhiteSpace(code))
                {
                    set.Add(code.Trim());
                }
            }
        }

        return set;
    }

    private static bool MatchesRuleSet(string? ruleCode, IReadOnlyCollection<string> ruleSet)
        => !string.IsNullOrWhiteSpace(ruleCode) && ruleSet.Contains(ruleCode.Trim(), StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> ResolveTargetFieldNames(IReadOnlyList<string>? terms, IReadOnlyList<FieldConfig>? fields)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (terms is null)
            return set;

        foreach (var raw in terms)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var term = raw.Trim();
            set.Add(term);

            if (fields is { Count: > 0 })
            {
                foreach (var f in fields)
                {
                    if (string.Equals(f.Slot, term, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(f.Code, term, StringComparison.OrdinalIgnoreCase))
                    {
                        set.Add(f.Code);
                    }
                }
            }
        }

        return set;
    }

    private static decimal ComputeNetWritebackSum(
        IReadOnlyList<LcWritebackLog> logs,
        IReadOnlyCollection<string> effectiveRuleCodes,
        HashSet<string> targetFieldNames)
    {
        if (logs.Count == 0 || targetFieldNames.Count == 0)
            return 0m;

        var byId = new Dictionary<long, LcWritebackLog>();
        foreach (var log in logs)
        {
            if (log.Id > 0)
            {
                byId[log.Id] = log;
            }
        }

        decimal sum = 0m;
        foreach (var log in logs)
        {
            if (log.IsDeleted)
                continue;

            if (!MatchesRuleSet(log.RuleCode, effectiveRuleCodes))
                continue;

            if (!targetFieldNames.Contains(log.WritebackField))
                continue;

            if (log.OldValue.HasValue && log.NewValue.HasValue)
            {
                sum += log.NewValue.Value - log.OldValue.Value;
                continue;
            }

            if (!log.IsReversal)
            {
                sum += string.Equals(log.Op, "subtract", StringComparison.OrdinalIgnoreCase)
                    ? -log.DeltaQty
                    : log.DeltaQty;
            }
            else
            {
                if (log.DeltaQty < 0m)
                {
                    sum += log.DeltaQty;
                }
                else if (log.ReversalOfId.HasValue
                    && byId.TryGetValue(log.ReversalOfId.Value, out var orig)
                    && string.Equals(orig.Op, "subtract", StringComparison.OrdinalIgnoreCase))
                {
                    sum += log.DeltaQty;
                }
                else
                {
                    sum -= log.DeltaQty;
                }
            }
        }

        return sum;
    }

    private static decimal ResolveOverLimitPercent(
        JsonElement? percentElement,
        IParamSnapshot? paramSnapshot,
        ParamResolveContext? paramContext)
    {
        if (!percentElement.HasValue)
            return 0m;

        var el = percentElement.Value;
        switch (el.ValueKind)
        {
            case JsonValueKind.Number:
                return el.TryGetDecimal(out var num) ? num : 0m;

            case JsonValueKind.String:
                return decimal.TryParse(el.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var strNum)
                    ? strNum
                    : 0m;

            case JsonValueKind.Object:
                if (el.TryGetProperty("param", out var paramEl) && paramEl.ValueKind == JsonValueKind.String)
                {
                    var key = paramEl.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(key))
                        return 0m;

                    if (paramSnapshot is null)
                    {
                        throw new InvalidOperationException($"超额比例引用了参数 '{key}'，但未提供 IParamSnapshot");
                    }

                    return paramSnapshot.Get<decimal>(key, paramContext);
                }
                return 0m;

            default:
                return 0m;
        }
    }

    private static IReadOnlyList<FieldConfig> GetEndpointFields(PageConfig page, string detailCode)
    {
        if (string.Equals(detailCode, "header", StringComparison.OrdinalIgnoreCase))
            return page.Header?.Fields ?? [];

        return (page.Details ?? [])
            .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.OrdinalIgnoreCase))
            ?.Fields ?? [];
    }

    private static string FormatQty(decimal value)
        => value.ToString("0.####", CultureInfo.InvariantCulture);
}
