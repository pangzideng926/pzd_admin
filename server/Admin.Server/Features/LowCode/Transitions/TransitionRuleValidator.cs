using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转规则校验器（Spec §7.12）：
/// 校验编码格式、已发布来源/目标页面与明细/数量槽存在性、自动触发环路与单页自环条件、以及唯一写入方约束。
/// </summary>
public static class TransitionRuleValidator
{
    private static readonly HashSet<string> ValidTriggerModes = new(StringComparer.Ordinal)
    {
        "manualPull", "convert", "autoPush", "schedule"
    };

    private static readonly HashSet<string> ValidTriggerOns = new(StringComparer.Ordinal)
    {
        "confirmed", "audited"
    };

    private static readonly HashSet<string> ValidSourceStatuses = new(StringComparer.Ordinal)
    {
        "confirmed", "audited"
    };

    private static readonly HashSet<string> ValidTargetStatuses = new(StringComparer.Ordinal)
    {
        "draft", "confirmed", "audited"
    };

    private static readonly HashSet<string> ValidOnIncomplete = new(StringComparer.Ordinal)
    {
        "fail", "draftWithTask"
    };

    private static readonly HashSet<string> ValidOverLimitModes = new(StringComparer.Ordinal)
    {
        "forbid", "allowPercent", "split"
    };

    private static readonly HashSet<string> ValidWritebackOps = new(StringComparer.Ordinal)
    {
        "add", "subtract", "set"
    };

    private static readonly HashSet<string> ValidWritebackOns = new(StringComparer.Ordinal)
    {
        "saved", "confirmed", "audited"
    };

    private static readonly HashSet<string> ValidFillSources = new(StringComparer.Ordinal)
    {
        "source", "sceneDefault", "targetDefault", "const"
    };

    /// <summary>
    /// 校验流转规则结构、目标页面、触发环路与唯一写入方；失败时抛出 <see cref="ValidationException"/>（400）或 <see cref="BizException"/>（422）。
    /// </summary>
    public static void ValidateAndThrow(
        TransitionRuleConfig rule,
        IReadOnlyDictionary<string, PageConfig> publishedPagesByCode,
        IReadOnlyList<TransitionRuleConfig> existingOtherRules)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(publishedPagesByCode);
        ArgumentNullException.ThrowIfNull(existingOtherRules);

        var failures = new List<ValidationFailure>();
        ValidateStructureAndEndpoints(rule, publishedPagesByCode, failures);

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        ValidateAutoTriggerCycles(rule, existingOtherRules);
        ValidateUniqueWritebacks(rule, existingOtherRules);
    }

    private static void ValidateStructureAndEndpoints(
        TransitionRuleConfig rule,
        IReadOnlyDictionary<string, PageConfig> publishedPagesByCode,
        List<ValidationFailure> failures)
    {
        if (!PageConfigValidator.IsValidCode(rule.Code))
        {
            failures.Add(new ValidationFailure(
                "code",
                $"流转规则编码 '{rule.Code}' 必须以小写字母开头，仅含小写字母、数字或下划线，长度1-30"));
        }

        if (string.IsNullOrWhiteSpace(rule.Name))
        {
            failures.Add(new ValidationFailure("name", "流转规则名称不能为空"));
        }

        if (rule.Sources is null || rule.Sources.Count == 0)
        {
            failures.Add(new ValidationFailure("sources", "至少需要配置一个来源页面"));
        }
        else
        {
            for (var i = 0; i < rule.Sources.Count; i++)
            {
                var src = rule.Sources[i];
                if (string.IsNullOrWhiteSpace(src.Page) || !publishedPagesByCode.TryGetValue(src.Page.Trim(), out var srcConfig))
                {
                    failures.Add(new ValidationFailure($"sources[{i}].page", $"来源页面 '{src.Page}' 不存在或尚未发布"));
                    continue;
                }

                if (!HasEndpoint(srcConfig, src.Detail))
                {
                    failures.Add(new ValidationFailure($"sources[{i}].detail", $"来源页面 '{src.Page}' 中不存在明细或端点 '{src.Detail}'"));
                }
            }
        }

        if (rule.Target is null || string.IsNullOrWhiteSpace(rule.Target.Page)
            || !publishedPagesByCode.TryGetValue(rule.Target.Page.Trim(), out var targetConfig))
        {
            failures.Add(new ValidationFailure("target.page", $"目标页面 '{rule.Target?.Page}' 不存在或尚未发布"));
        }
        else
        {
            if (!HasEndpoint(targetConfig, rule.Target.Detail))
            {
                failures.Add(new ValidationFailure("target.detail", $"目标页面 '{rule.Target.Page}' 中不存在明细或端点 '{rule.Target.Detail}'"));
            }
            else if (string.IsNullOrWhiteSpace(rule.Target.Slot))
            {
                failures.Add(new ValidationFailure("target.slot", "目标数量槽不能为空"));
            }
            else if (!HasSlotField(targetConfig, rule.Target.Detail, rule.Target.Slot.Trim()))
            {
                failures.Add(new ValidationFailure(
                    "target.slot",
                    $"目标页面 '{rule.Target.Page}' 的 '{rule.Target.Detail}' 中不存在数量槽为 '{rule.Target.Slot}' 的字段"));
            }
        }

        var triggerMode = rule.Trigger?.Mode?.Trim() ?? string.Empty;
        if (!ValidTriggerModes.Contains(triggerMode))
        {
            failures.Add(new ValidationFailure("trigger.mode", $"触发方式 '{triggerMode}' 无效，仅支持 manualPull / convert / autoPush / schedule"));
        }
        else if (triggerMode == "autoPush")
        {
            var on = rule.Trigger?.On?.Trim() ?? string.Empty;
            if (!ValidTriggerOns.Contains(on))
            {
                failures.Add(new ValidationFailure("trigger.on", "autoPush 触发时机必须为 confirmed 或 audited"));
            }
        }
        else if (triggerMode == "schedule")
        {
            if (string.IsNullOrWhiteSpace(rule.Trigger?.DateField))
            {
                failures.Add(new ValidationFailure("trigger.dateField", "schedule 触发必须指定日期字段 dateField"));
            }

            if (rule.Trigger?.AfterDays is null or < 0)
            {
                failures.Add(new ValidationFailure("trigger.afterDays", "schedule 触发天数 afterDays 必须大于等于 0"));
            }
        }

        if (!ValidSourceStatuses.Contains(rule.RequireSourceStatus?.Trim() ?? string.Empty))
        {
            failures.Add(new ValidationFailure("requireSourceStatus", "requireSourceStatus 必须为 confirmed 或 audited"));
        }

        if (!ValidTargetStatuses.Contains(rule.TargetStatus?.Trim() ?? string.Empty))
        {
            failures.Add(new ValidationFailure("targetStatus", "targetStatus 必须为 draft、confirmed 或 audited"));
        }

        if (!ValidOnIncomplete.Contains(rule.OnIncomplete?.Trim() ?? string.Empty))
        {
            failures.Add(new ValidationFailure("onIncomplete", "onIncomplete 必须为 fail 或 draftWithTask"));
        }

        var overLimitMode = rule.OverLimit?.Mode?.Trim() ?? "forbid";
        if (!ValidOverLimitModes.Contains(overLimitMode))
        {
            failures.Add(new ValidationFailure("overLimit.mode", "overLimit.mode 必须为 forbid、allowPercent 或 split"));
        }
        else if (overLimitMode == "split")
        {
            var splitPage = rule.OverLimit?.ToPage?.Trim();
            if (string.IsNullOrWhiteSpace(splitPage) || !publishedPagesByCode.ContainsKey(splitPage))
            {
                failures.Add(new ValidationFailure("overLimit.toPage", $"拆单目标页面 '{splitPage}' 不存在或尚未发布"));
            }
        }

        if (rule.Fill is not null)
        {
            foreach (var (field, order) in rule.Fill)
            {
                if (order is null || order.Count == 0)
                {
                    failures.Add(new ValidationFailure($"fill.{field}", $"字段 '{field}' 的补齐优先级列表不能为空"));
                    continue;
                }

                foreach (var item in order)
                {
                    if (!ValidFillSources.Contains(item))
                    {
                        failures.Add(new ValidationFailure($"fill.{field}", $"不支持的补齐来源 '{item}'"));
                    }
                }
            }
        }

        if (rule.Limits is not null)
        {
            for (var i = 0; i < rule.Limits.Count; i++)
            {
                var limit = rule.Limits[i];
                if (string.IsNullOrWhiteSpace(limit.Page) || !publishedPagesByCode.TryGetValue(limit.Page.Trim(), out var limPage))
                {
                    failures.Add(new ValidationFailure($"limits[{i}].page", $"上限页面 '{limit.Page}' 不存在或尚未发布"));
                }
                else if (!HasEndpoint(limPage, limit.Detail))
                {
                    failures.Add(new ValidationFailure($"limits[{i}].detail", $"上限页面 '{limit.Page}' 中不存在明细 '{limit.Detail}'"));
                }

                if (!IsValidVia(limit.Via))
                {
                    failures.Add(new ValidationFailure($"limits[{i}].via", $"上限追溯路径 '{limit.Via}' 无效，仅支持 source 或 origin:<page>"));
                }
            }
        }

        if (rule.Writebacks is not null)
        {
            for (var i = 0; i < rule.Writebacks.Count; i++)
            {
                var wb = rule.Writebacks[i];
                if (string.IsNullOrWhiteSpace(wb.Page) || !publishedPagesByCode.TryGetValue(wb.Page.Trim(), out var wbPage))
                {
                    failures.Add(new ValidationFailure($"writebacks[{i}].page", $"回写页面 '{wb.Page}' 不存在或尚未发布"));
                }
                else if (!HasField(wbPage, wb.Detail, wb.Field))
                {
                    failures.Add(new ValidationFailure($"writebacks[{i}].field", $"回写页面 '{wb.Page}' 的 '{wb.Detail}' 中不存在字段 '{wb.Field}'"));
                }

                if (!IsValidVia(wb.Via))
                {
                    failures.Add(new ValidationFailure($"writebacks[{i}].via", $"回写追溯路径 '{wb.Via}' 无效，仅支持 source 或 origin:<page>"));
                }

                if (!ValidWritebackOps.Contains(wb.Op?.Trim() ?? string.Empty))
                {
                    failures.Add(new ValidationFailure($"writebacks[{i}].op", "回写操作 op 必须为 add、subtract 或 set"));
                }

                if (!ValidWritebackOns.Contains(wb.On?.Trim() ?? string.Empty))
                {
                    failures.Add(new ValidationFailure($"writebacks[{i}].on", "回写时机 on 必须为 saved、confirmed 或 audited"));
                }

                if (string.IsNullOrWhiteSpace(wb.From))
                {
                    failures.Add(new ValidationFailure($"writebacks[{i}].from", "回写来源槽/字段 from 不能为空"));
                }
            }
        }
    }

    /// <summary>
    /// 自动触发（<c>autoPush</c> / <c>schedule</c>）有向图环路与自环校验。
    /// </summary>
    public static void ValidateAutoTriggerCycles(
        TransitionRuleConfig candidateRule,
        IReadOnlyList<TransitionRuleConfig> existingOtherRules)
    {
        var activeAutoRules = new List<TransitionRuleConfig>();
        foreach (var existing in existingOtherRules)
        {
            if (existing.Enabled
                && !string.Equals(existing.Code, candidateRule.Code, StringComparison.OrdinalIgnoreCase)
                && IsAutoTrigger(existing))
            {
                activeAutoRules.Add(existing);
            }
        }

        if (candidateRule.Enabled && IsAutoTrigger(candidateRule))
        {
            activeAutoRules.Add(candidateRule);
        }

        if (activeAutoRules.Count == 0)
        {
            return;
        }

        var adjacency = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in activeAutoRules)
        {
            var targetPage = rule.Target?.Page?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(targetPage))
            {
                continue;
            }

            foreach (var src in rule.Sources ?? [])
            {
                var sourcePage = src.Page?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(sourcePage))
                {
                    continue;
                }

                if (string.Equals(sourcePage, targetPage, StringComparison.OrdinalIgnoreCase))
                {
                    // 单页自环仅当显式配置了 MaxTimes > 0 且存在终止 Condition 时才允许
                    if (rule.MaxTimes is not > 0 || !HasNonEmptyCondition(rule.Condition))
                    {
                        throw new BizException(
                            $"单页自环流转规则「{rule.Code}」必须同时配置大于 0 的 maxTimes 与终止 condition",
                            StatusCodes.Status422UnprocessableEntity,
                            StatusCodes.Status422UnprocessableEntity);
                    }

                    continue;
                }

                if (!adjacency.TryGetValue(sourcePage, out var targets))
                {
                    targets = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    adjacency[sourcePage] = targets;
                }

                targets.Add(targetPage);
            }
        }

        var color = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stack = new List<string>();
        var stackIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in adjacency.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (color.GetValueOrDefault(node) == 0)
            {
                DfsFindCycle(node, adjacency, color, stack, stackIndex);
            }
        }
    }

    /// <summary>
    /// 唯一写入方校验（Spec §7.12）：
    /// 若某条 <c>writeback</c> 目标 <c>(page, detail, field)</c> 已被其他启用规则占用，
    /// 且两者不属于同一非空 <c>Pool</c> 的 <c>add</c> 操作，则拒绝保存（422）。
    /// </summary>
    public static void ValidateUniqueWritebacks(
        TransitionRuleConfig candidateRule,
        IReadOnlyList<TransitionRuleConfig> existingOtherRules)
    {
        if (!candidateRule.Enabled || candidateRule.Writebacks is not { Count: > 0 })
        {
            return;
        }

        // 检查单条规则内部是否对同一目标字段配置了重复回写
        var seenInSelf = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wb in candidateRule.Writebacks)
        {
            var key = BuildWritebackTargetKey(wb);
            if (!seenInSelf.Add(key))
            {
                throw new BizException(
                    $"字段「{wb.Page}.{wb.Detail}.{wb.Field}」已存在其他唯一写入方规则「{candidateRule.Code}」，禁止多个规则重复写入",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity);
            }
        }

        var candidatePool = candidateRule.Pool?.Trim();

        foreach (var wb in candidateRule.Writebacks)
        {
            foreach (var other in existingOtherRules)
            {
                if (!other.Enabled || string.Equals(other.Code, candidateRule.Code, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var otherWb in other.Writebacks ?? [])
                {
                    if (!IsSameWritebackTarget(wb, otherWb))
                    {
                        continue;
                    }

                    var sameNonEmptyPool = !string.IsNullOrWhiteSpace(candidatePool)
                        && string.Equals(candidatePool, other.Pool?.Trim(), StringComparison.OrdinalIgnoreCase);

                    var bothAdd = string.Equals(wb.Op?.Trim(), "add", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(otherWb.Op?.Trim(), "add", StringComparison.OrdinalIgnoreCase);

                    if (sameNonEmptyPool && bothAdd)
                    {
                        continue;
                    }

                    throw new BizException(
                        $"字段「{wb.Page}.{wb.Detail}.{wb.Field}」已存在其他唯一写入方规则「{other.Code}」，禁止多个规则重复写入",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }
            }
        }
    }

    private static void DfsFindCycle(
        string current,
        IReadOnlyDictionary<string, SortedSet<string>> adjacency,
        Dictionary<string, int> color,
        List<string> stack,
        Dictionary<string, int> stackIndex)
    {
        color[current] = 1;
        stackIndex[current] = stack.Count;
        stack.Add(current);

        if (adjacency.TryGetValue(current, out var neighbors))
        {
            foreach (var next in neighbors)
            {
                var nextColor = color.GetValueOrDefault(next);
                if (nextColor == 1)
                {
                    var startIdx = stackIndex[next];
                    var cycle = stack.Skip(startIdx).Append(next).ToList();
                    throw new BizException(
                        $"流转规则存在循环触发链路：{string.Join(" -> ", cycle)}",
                        StatusCodes.Status422UnprocessableEntity,
                        StatusCodes.Status422UnprocessableEntity);
                }

                if (nextColor == 0)
                {
                    DfsFindCycle(next, adjacency, color, stack, stackIndex);
                }
            }
        }

        stack.RemoveAt(stack.Count - 1);
        stackIndex.Remove(current);
        color[current] = 2;
    }

    private static bool IsAutoTrigger(TransitionRuleConfig rule)
        => string.Equals(rule.Trigger?.Mode?.Trim(), "autoPush", StringComparison.OrdinalIgnoreCase)
        || string.Equals(rule.Trigger?.Mode?.Trim(), "schedule", StringComparison.OrdinalIgnoreCase);

    private static bool HasNonEmptyCondition(JsonElement? condition)
    {
        if (!condition.HasValue)
            return false;

        var el = condition.Value;
        return el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => false,
            JsonValueKind.Object => el.EnumerateObject().Any(),
            JsonValueKind.Array => el.GetArrayLength() > 0,
            JsonValueKind.String => !string.IsNullOrWhiteSpace(el.GetString()),
            _ => true
        };
    }

    private static bool HasEndpoint(PageConfig page, string? detailCode)
    {
        if (string.IsNullOrWhiteSpace(detailCode))
            return false;

        var trimmed = detailCode.Trim();
        if (string.Equals(trimmed, "header", StringComparison.OrdinalIgnoreCase))
            return true;

        return (page.Details ?? []).Any(d => string.Equals(d.Code, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasSlotField(PageConfig page, string detailCode, string slot)
    {
        var fields = GetEndpointFields(page, detailCode);
        return fields.Any(f => string.Equals(f.Slot, slot, StringComparison.Ordinal));
    }

    private static bool HasField(PageConfig page, string? detailCode, string? fieldCode)
    {
        if (string.IsNullOrWhiteSpace(detailCode) || string.IsNullOrWhiteSpace(fieldCode))
            return false;

        var fields = GetEndpointFields(page, detailCode.Trim());
        return fields.Any(f => string.Equals(f.Code, fieldCode.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<FieldConfig> GetEndpointFields(PageConfig page, string detailCode)
    {
        if (string.Equals(detailCode, "header", StringComparison.OrdinalIgnoreCase))
            return page.Header?.Fields ?? [];

        return (page.Details ?? [])
            .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.OrdinalIgnoreCase))
            ?.Fields ?? [];
    }

    private static bool IsValidVia(string? via)
    {
        if (string.IsNullOrWhiteSpace(via))
            return false;

        var trimmed = via.Trim();
        return string.Equals(trimmed, "source", StringComparison.Ordinal)
            || (trimmed.StartsWith("origin:", StringComparison.Ordinal) && trimmed.Length > "origin:".Length);
    }

    private static bool IsSameWritebackTarget(TransitionWritebackSpec a, TransitionWritebackSpec b)
        => string.Equals(a.Page?.Trim(), b.Page?.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Detail?.Trim(), b.Detail?.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Field?.Trim(), b.Field?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string BuildWritebackTargetKey(TransitionWritebackSpec wb)
        => $"{wb.Page?.Trim().ToLowerInvariant()}:{wb.Detail?.Trim().ToLowerInvariant()}:{wb.Field?.Trim().ToLowerInvariant()}";
}
