using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Json.Logic;

namespace Admin.Server.Features.LowCode.Rules;

/// <summary>
/// 规则校验失败记录。
/// </summary>
public sealed record RuleValidationViolation(
    string RuleId,
    string Message,
    string ScopeKind,
    string? DetailCode,
    int? RowIndex,
    string? Target);

/// <summary>
/// 低代码 JSON Logic 规则引擎接口（支持自定义运算符、计算规则拓扑执行与校验规则求值）。
/// </summary>
public interface ILowCodeRuleEngine
{
    /// <summary>执行单个 JSON Logic 表达式并返回结果节点。</summary>
    JsonNode? Evaluate(JsonElement logic, JsonNode data, Func<DateOnly>? todayProvider = null);

    /// <summary>执行单个 JSON Logic 表达式并返回布尔结果（空逻辑默认返回 false）。</summary>
    bool EvaluateCondition(JsonElement? logic, JsonNode data, Func<DateOnly>? todayProvider = null);

    /// <summary>检测计算规则中的循环依赖，无环时返回空列表。</summary>
    IReadOnlyList<string> DetectCycles(IReadOnlyList<PageRuleConfig> rules);

    /// <summary>对计算规则执行拓扑排序（先明细、后单头；同作用域内按依赖顺序）。</summary>
    IReadOnlyList<PageRuleConfig> SortComputeRules(IReadOnlyList<PageRuleConfig> computeRules);

    /// <summary>按拓扑顺序执行全部 compute 规则并按目标字段小数位四舍五入。</summary>
    void ApplyComputeRules(
        PageConfig config,
        IDictionary<string, object?> headerValues,
        IDictionary<string, List<Dictionary<string, object?>>> detailRowsByCode,
        Func<DateOnly>? todayProvider = null);

    /// <summary>执行全部匹配的 validate 规则并返回不满足条件的校验错误集合。</summary>
    IReadOnlyList<RuleValidationViolation> EvaluateValidateRules(
        PageConfig config,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> detailRowsByCode,
        string? trigger = null,
        Func<DateOnly>? todayProvider = null);
}

/// <summary>
/// 基于 JsonLogic 6.2.0 的低代码规则引擎实现。
/// </summary>
public sealed class LowCodeRuleEngine : ILowCodeRuleEngine
{
    private static readonly AsyncLocal<Func<DateOnly>?> TodayProviderScope = new();
    private static readonly object InitLock = new();
    private static bool _initialized;

    static LowCodeRuleEngine()
    {
        EnsureOperatorsRegistered();
    }

    public LowCodeRuleEngine()
    {
        EnsureOperatorsRegistered();
    }

    /// <summary>确保自定义 JSON Logic 运算符（round / sum / count / today）已注册。</summary>
    public static void EnsureOperatorsRegistered()
    {
        if (_initialized)
            return;

        lock (InitLock)
        {
            if (_initialized)
                return;

            RuleRegistry.AddRule("round", new RoundOperatorRule());
            RuleRegistry.AddRule("sum", new SumOperatorRule());
            RuleRegistry.AddRule("count", new CountOperatorRule());
            RuleRegistry.AddRule("today", new TodayOperatorRule());
            _initialized = true;
        }
    }

    public JsonNode? Evaluate(JsonElement logic, JsonNode data, Func<DateOnly>? todayProvider = null)
    {
        if (logic.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        var ruleNode = JsonNode.Parse(logic.GetRawText());
        if (ruleNode is null)
            return null;

        var normalizedData = NormalizeEvaluationData(data);
        var previous = TodayProviderScope.Value;
        TodayProviderScope.Value = todayProvider;
        try
        {
            return Json.Logic.JsonLogic.Apply(ruleNode, normalizedData);
        }
        finally
        {
            TodayProviderScope.Value = previous;
        }
    }

    public bool EvaluateCondition(JsonElement? logic, JsonNode data, Func<DateOnly>? todayProvider = null)
    {
        if (!logic.HasValue || logic.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return false;

        var result = Evaluate(logic.Value, data, todayProvider);
        return result is not null && result.IsTruthy();
    }

    public IReadOnlyList<string> DetectCycles(IReadOnlyList<PageRuleConfig> rules)
        => DetectComputeCycles(rules);

    /// <summary>静态循环依赖检测方法（供 <see cref="PageConfigValidator"/> 直接调用）。</summary>
    public static IReadOnlyList<string> DetectComputeCycles(IReadOnlyList<PageRuleConfig> rules)
    {
        var computeRules = rules
            .Where(r => string.Equals(r.Type, "compute", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(r.Target)
                        && (r.Scope is null || r.Scope.IsHeader || r.Scope.IsDetail))
            .ToList();

        if (computeRules.Count == 0)
            return [];

        var targetNodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in computeRules)
        {
            targetNodes.Add(GetRuleTargetKey(rule));
        }

        var adjacency = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var rule in computeRules)
        {
            var targetKey = GetRuleTargetKey(rule);
            if (!adjacency.TryGetValue(targetKey, out var deps))
            {
                deps = [];
                adjacency[targetKey] = deps;
            }

            if (!rule.Logic.HasValue)
                continue;

            var refs = new List<string>();
            CollectLogicReferences(rule.Logic.Value, refs);
            foreach (var varRef in refs)
            {
                foreach (var depKey in ResolveDependencyKeys(rule, varRef, targetNodes))
                {
                    if (!deps.Contains(depKey, StringComparer.Ordinal))
                    {
                        deps.Add(depKey);
                    }
                }
            }
        }

        // 三色 DFS 检测有向环（0=未访问, 1=访问中, 2=已完成）
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<string>();

        foreach (var node in targetNodes)
        {
            if (state.GetValueOrDefault(node) != 0)
                continue;

            var cycle = DfsFindCycle(node, adjacency, state, stack);
            if (cycle.Count > 0)
                return cycle;
        }

        return [];
    }

    public IReadOnlyList<PageRuleConfig> SortComputeRules(IReadOnlyList<PageRuleConfig> computeRules)
    {
        var filtered = computeRules
            .Where(r => string.Equals(r.Type, "compute", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(r.Target))
            .ToList();

        var cycle = DetectComputeCycles(filtered);
        if (cycle.Count > 0)
        {
            throw new BizException($"计算规则存在循环依赖: {string.Join(" -> ", cycle)}", 400, 400);
        }

        var detailRules = filtered.Where(r => r.Scope is { IsDetail: true }).ToList();
        var headerRules = filtered.Where(r => r.Scope is null || r.Scope.IsHeader).ToList();

        var sortedDetails = TopologicalSortScopeRules(detailRules);
        var sortedHeaders = TopologicalSortScopeRules(headerRules);

        return [.. sortedDetails, .. sortedHeaders];
    }

    public void ApplyComputeRules(
        PageConfig config,
        IDictionary<string, object?> headerValues,
        IDictionary<string, List<Dictionary<string, object?>>> detailRowsByCode,
        Func<DateOnly>? todayProvider = null)
    {
        var computeRules = (config.Rules ?? [])
            .Where(r => string.Equals(r.Type, "compute", StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(r.Target)
                        && r.Logic.HasValue)
            .ToList();

        if (computeRules.Count == 0)
            return;

        var sortedRules = SortComputeRules(computeRules);
        var headerFieldsByCode = (config.Header?.Fields ?? []).ToDictionary(f => f.Code, StringComparer.Ordinal);
        var detailFieldsByCode = (config.Details ?? [])
            .ToDictionary(
                d => d.Code,
                d => (d.Fields ?? []).ToDictionary(f => f.Code, StringComparer.Ordinal),
                StringComparer.Ordinal);

        // 1. 先按明细作用域逐行执行单身计算规则（保证单头 sum/count 能读取到最新单身值）
        var detailRules = sortedRules.Where(r => r.Scope is { IsDetail: true }).ToList();
        foreach (var rule in detailRules)
        {
            var detailCode = rule.Scope!.Detail!;
            if (!detailRowsByCode.TryGetValue(detailCode, out var rows) || rows.Count == 0)
                continue;

            FieldConfig? targetField = null;
            if (detailFieldsByCode.TryGetValue(detailCode, out var dFields))
            {
                dFields.TryGetValue(rule.Target!, out targetField);
            }

            foreach (var row in rows)
            {
                var evalData = BuildDetailEvalContext(config, headerValues, detailRowsByCode, detailCode, row);
                var rawResult = Evaluate(rule.Logic!.Value, evalData, todayProvider);
                row[rule.Target!] = ConvertComputedValue(rawResult, targetField);
            }
        }

        // 2. 再按单头拓扑顺序执行单头计算规则
        var headerRules = sortedRules.Where(r => r.Scope is null || r.Scope.IsHeader).ToList();
        foreach (var rule in headerRules)
        {
            headerFieldsByCode.TryGetValue(rule.Target!, out var targetField);
            var evalData = BuildHeaderEvalContext(config, headerValues, detailRowsByCode);
            var rawResult = Evaluate(rule.Logic!.Value, evalData, todayProvider);
            headerValues[rule.Target!] = ConvertComputedValue(rawResult, targetField);
        }
    }

    public IReadOnlyList<RuleValidationViolation> EvaluateValidateRules(
        PageConfig config,
        IReadOnlyDictionary<string, object?> headerValues,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> detailRowsByCode,
        string? trigger = null,
        Func<DateOnly>? todayProvider = null)
    {
        var violations = new List<RuleValidationViolation>();
        var validateRules = (config.Rules ?? [])
            .Where(r => string.Equals(r.Type, "validate", StringComparison.Ordinal) && r.Logic.HasValue)
            .ToList();

        if (validateRules.Count == 0)
            return violations;

        foreach (var rule in validateRules)
        {
            if (!string.IsNullOrWhiteSpace(trigger)
                && !string.IsNullOrWhiteSpace(rule.Trigger)
                && !string.Equals(rule.Trigger, trigger, StringComparison.OrdinalIgnoreCase))
            {
                // 当指定 save 时，同时检查 trigger == "change" 或 "save" 的规则以避免绕过校验
                if (!(string.Equals(trigger, "save", StringComparison.OrdinalIgnoreCase)
                      && string.Equals(rule.Trigger, "change", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }

            var message = string.IsNullOrWhiteSpace(rule.Message) ? "业务规则校验未通过" : rule.Message.Trim();

            if (rule.Scope is { IsDetail: true } detailScope && !string.IsNullOrWhiteSpace(detailScope.Detail))
            {
                var detailCode = detailScope.Detail!;
                if (!detailRowsByCode.TryGetValue(detailCode, out var rows) || rows.Count == 0)
                    continue;

                for (var rowIdx = 0; rowIdx < rows.Count; rowIdx++)
                {
                    var evalData = BuildDetailEvalContext(config, headerValues, detailRowsByCode, detailCode, rows[rowIdx]);
                    var passed = EvaluateCondition(rule.Logic, evalData, todayProvider);
                    if (!passed)
                    {
                        violations.Add(new RuleValidationViolation(
                            rule.Id,
                            message,
                            "detail",
                            detailCode,
                            rowIdx,
                            rule.Target));
                    }
                }
            }
            else
            {
                var evalData = BuildHeaderEvalContext(config, headerValues, detailRowsByCode);
                var passed = EvaluateCondition(rule.Logic, evalData, todayProvider);
                if (!passed)
                {
                    violations.Add(new RuleValidationViolation(
                        rule.Id,
                        message,
                        "header",
                        null,
                        null,
                        rule.Target));
                }
            }
        }

        return violations;
    }

    /// <summary>从 JSON Logic 树中递归收集所有 var / sum / count 引用的字段或路径。</summary>
    public static void CollectLogicReferences(JsonElement element, List<string> refs)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "var", StringComparison.Ordinal))
                    {
                        ExtractStringArg(prop.Value, refs);
                    }
                    else if (prop.Name is "sum" or "count")
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            var name = prop.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(name))
                                refs.Add(name);
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in prop.Value.EnumerateArray())
                            {
                                if (item.ValueKind == JsonValueKind.String)
                                {
                                    var name = item.GetString();
                                    if (!string.IsNullOrWhiteSpace(name))
                                        refs.Add(name);
                                }
                                else
                                {
                                    CollectLogicReferences(item, refs);
                                }
                            }
                        }
                        else
                        {
                            CollectLogicReferences(prop.Value, refs);
                        }
                    }
                    else
                    {
                        CollectLogicReferences(prop.Value, refs);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectLogicReferences(item, refs);
                }
                break;
        }
    }

    private static void ExtractStringArg(JsonElement value, List<string> refs)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var name = value.GetString();
            if (!string.IsNullOrWhiteSpace(name))
                refs.Add(name);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            var first = value.EnumerateArray().FirstOrDefault();
            if (first.ValueKind == JsonValueKind.String)
            {
                var name = first.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    refs.Add(name);
            }
        }
    }

    private static List<PageRuleConfig> TopologicalSortScopeRules(List<PageRuleConfig> scopeRules)
    {
        if (scopeRules.Count <= 1)
            return scopeRules;

        var targetNodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in scopeRules)
        {
            targetNodes.Add(GetRuleTargetKey(r));
        }

        var ruleByTarget = new Dictionary<string, List<PageRuleConfig>>(StringComparer.Ordinal);
        foreach (var r in scopeRules)
        {
            var key = GetRuleTargetKey(r);
            if (!ruleByTarget.TryGetValue(key, out var list))
            {
                list = [];
                ruleByTarget[key] = list;
            }
            list.Add(r);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<PageRuleConfig>(scopeRules.Count);

        void Visit(string node)
        {
            if (!visited.Add(node))
                return;

            if (ruleByTarget.TryGetValue(node, out var rulesForNode))
            {
                foreach (var rule in rulesForNode)
                {
                    if (!rule.Logic.HasValue)
                        continue;

                    var refs = new List<string>();
                    CollectLogicReferences(rule.Logic.Value, refs);
                    foreach (var varRef in refs)
                    {
                        foreach (var depKey in ResolveDependencyKeys(rule, varRef, targetNodes))
                        {
                            if (!string.Equals(depKey, node, StringComparison.Ordinal))
                            {
                                Visit(depKey);
                            }
                        }
                    }
                }

                result.AddRange(rulesForNode);
            }
        }

        foreach (var r in scopeRules)
        {
            Visit(GetRuleTargetKey(r));
        }

        return result;
    }

    private static List<string> DfsFindCycle(
        string node,
        Dictionary<string, List<string>> adjacency,
        Dictionary<string, int> state,
        List<string> stack)
    {
        state[node] = 1;
        stack.Add(node);

        if (adjacency.TryGetValue(node, out var deps))
        {
            foreach (var dep in deps)
            {
                var depState = state.GetValueOrDefault(dep);
                if (depState == 1)
                {
                    var idx = stack.IndexOf(dep);
                    var cycle = stack.Skip(idx).ToList();
                    cycle.Add(dep);
                    return cycle;
                }

                if (depState == 0)
                {
                    var nested = DfsFindCycle(dep, adjacency, state, stack);
                    if (nested.Count > 0)
                        return nested;
                }
            }
        }

        stack.RemoveAt(stack.Count - 1);
        state[node] = 2;
        return [];
    }

    private static string GetRuleTargetKey(PageRuleConfig rule)
        => rule.Scope is { IsDetail: true } d && !string.IsNullOrWhiteSpace(d.Detail)
            ? $"details.{d.Detail}.{rule.Target}"
            : $"header.{rule.Target}";

    private static IEnumerable<string> ResolveDependencyKeys(
        PageRuleConfig rule,
        string varRef,
        HashSet<string> targetNodes)
    {
        var parts = varRef.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            yield break;

        if (parts[0] == "header" && parts.Length == 2)
        {
            var key = $"header.{parts[1]}";
            if (targetNodes.Contains(key))
                yield return key;
            yield break;
        }

        if (parts[0] == "details" && parts.Length == 3)
        {
            var key = $"details.{parts[1]}.{parts[2]}";
            if (targetNodes.Contains(key))
                yield return key;
            yield break;
        }

        if (parts.Length == 2)
        {
            var key = $"details.{parts[0]}.{parts[1]}";
            if (targetNodes.Contains(key))
                yield return key;
            yield break;
        }

        if (parts.Length == 1)
        {
            if (rule.Scope is { IsDetail: true } d && !string.IsNullOrWhiteSpace(d.Detail))
            {
                var detailKey = $"details.{d.Detail}.{parts[0]}";
                if (targetNodes.Contains(detailKey))
                {
                    yield return detailKey;
                    yield break;
                }
            }

            var headerKey = $"header.{parts[0]}";
            if (targetNodes.Contains(headerKey))
                yield return headerKey;
        }
    }

    private static JsonObject BuildHeaderEvalContext(
        PageConfig config,
        IEnumerable<KeyValuePair<string, object?>> headerValues,
        IEnumerable<KeyValuePair<string, List<Dictionary<string, object?>>>> detailRowsByCode)
    {
        var headerFields = (config.Header?.Fields ?? []).ToDictionary(f => f.Code, StringComparer.Ordinal);
        var headerObj = new JsonObject();
        var root = new JsonObject();

        foreach (var (key, val) in headerValues)
        {
            headerFields.TryGetValue(key, out var field);
            var node = ValueToJsonNode(val, field);
            headerObj[key] = node?.DeepClone();
            root[key] = node;
        }

        var detailsObj = BuildDetailsJsonObject(config, detailRowsByCode);
        foreach (var (dCode, dArr) in detailsObj)
        {
            root[dCode] = dArr?.DeepClone();
        }

        root["header"] = headerObj;
        root["details"] = detailsObj;
        return root;
    }

    private static JsonObject BuildDetailEvalContext(
        PageConfig config,
        IEnumerable<KeyValuePair<string, object?>> headerValues,
        IEnumerable<KeyValuePair<string, List<Dictionary<string, object?>>>> detailRowsByCode,
        string detailCode,
        IReadOnlyDictionary<string, object?> currentRow)
    {
        var root = BuildHeaderEvalContext(config, headerValues, detailRowsByCode);
        var detailFields = (config.Details ?? [])
            .FirstOrDefault(d => string.Equals(d.Code, detailCode, StringComparison.Ordinal))
            ?.Fields?.ToDictionary(f => f.Code, StringComparer.Ordinal)
            ?? new Dictionary<string, FieldConfig>(StringComparer.Ordinal);

        foreach (var (key, val) in currentRow)
        {
            detailFields.TryGetValue(key, out var field);
            root[key] = ValueToJsonNode(val, field);
        }

        return root;
    }

    private static JsonObject BuildDetailsJsonObject(
        PageConfig config,
        IEnumerable<KeyValuePair<string, List<Dictionary<string, object?>>>> detailRowsByCode)
    {
        var detailsObj = new JsonObject();
        var detailConfigs = (config.Details ?? []).ToDictionary(d => d.Code, StringComparer.Ordinal);

        foreach (var (detailCode, rows) in detailRowsByCode)
        {
            detailConfigs.TryGetValue(detailCode, out var detailCfg);
            var fieldMap = (detailCfg?.Fields ?? []).ToDictionary(f => f.Code, StringComparer.Ordinal);
            var arr = new JsonArray();

            foreach (var row in rows)
            {
                var rowObj = new JsonObject();
                foreach (var (key, val) in row)
                {
                    fieldMap.TryGetValue(key, out var field);
                    rowObj[key] = ValueToJsonNode(val, field);
                }
                arr.Add(rowObj);
            }

            detailsObj[detailCode] = arr;
        }

        return detailsObj;
    }

    private static JsonNode NormalizeEvaluationData(JsonNode? data)
    {
        if (data is not JsonObject obj)
            return data ?? new JsonObject();

        if (!obj.ContainsKey("header") && !obj.ContainsKey("details"))
            return obj;

        var copy = new JsonObject();
        foreach (var (key, val) in obj)
        {
            copy[key] = val?.DeepClone();
        }

        if (obj["header"] is JsonObject headerObj)
        {
            foreach (var (key, val) in headerObj)
            {
                if (!copy.ContainsKey(key))
                    copy[key] = val?.DeepClone();
            }
        }

        if (obj["details"] is JsonObject detailsObj)
        {
            foreach (var (key, val) in detailsObj)
            {
                if (!copy.ContainsKey(key))
                    copy[key] = val?.DeepClone();
            }
        }

        return copy;
    }

    private static JsonNode? ValueToJsonNode(object? val, FieldConfig? field)
    {
        if (val is null or DBNull)
            return null;

        switch (val)
        {
            case DateTime dt:
                return field?.DataType == "date"
                    ? JsonValue.Create(dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    : JsonValue.Create(DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture));
            case DateOnly d:
                return JsonValue.Create(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            case decimal dec:
                return JsonValue.Create(dec);
            case int i:
                return JsonValue.Create(i);
            case long l:
                return JsonValue.Create(l);
            case double dbl:
                return JsonValue.Create(Convert.ToDecimal(dbl, CultureInfo.InvariantCulture));
            case float flt:
                return JsonValue.Create(Convert.ToDecimal(flt, CultureInfo.InvariantCulture));
            case bool b:
                return JsonValue.Create(b);
            case string s:
                return JsonValue.Create(s);
            case JsonElement je:
                return JsonNode.Parse(je.GetRawText());
            default:
                return JsonValue.Create(Convert.ToString(val, CultureInfo.InvariantCulture));
        }
    }

    private static object? ConvertComputedValue(JsonNode? node, FieldConfig? targetField)
    {
        if (node is null)
            return null;

        if (targetField is null)
        {
            var dec = node.Numberify();
            if (dec.HasValue)
                return dec.Value;
            return node.ToString();
        }

        switch (targetField.DataType)
        {
            case "int":
            {
                var num = TryExtractDecimal(node);
                if (!num.HasValue)
                    return null;
                return Convert.ToInt32(Math.Round(num.Value, 0, MidpointRounding.AwayFromZero));
            }

            case "decimal":
            {
                var num = TryExtractDecimal(node);
                if (!num.HasValue)
                    return null;
                var scale = targetField.Scale ?? 2;
                return Math.Round(num.Value, scale, MidpointRounding.AwayFromZero);
            }

            case "bool":
                return node.IsTruthy();

            case "date":
            {
                var text = node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : node.ToString();
                if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    return d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                    return DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);
                return null;
            }

            case "datetime":
            {
                var text = node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : node.ToString();
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt))
                    return dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                return null;
            }

            default:
                return node is JsonValue strVal && strVal.TryGetValue<string>(out var str)
                    ? str
                    : node.Stringify();
        }
    }

    private static decimal? TryExtractDecimal(JsonNode? node)
    {
        if (node is null)
            return null;

        var numberified = node.Numberify();
        if (numberified.HasValue)
            return numberified.Value;

        if (node is JsonValue jv)
        {
            if (jv.TryGetValue<decimal>(out var d))
                return d;
            if (jv.TryGetValue<int>(out var i))
                return i;
            if (jv.TryGetValue<long>(out var l))
                return l;
            if (jv.TryGetValue<double>(out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl))
                return Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
            if (jv.TryGetValue<string>(out var s)
                && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }

        return null;
    }

    private static string? ExtractPathArgument(JsonNode? args)
    {
        if (args is null)
            return null;

        if (args is JsonValue jv && jv.TryGetValue<string>(out var direct))
            return direct;

        if (args is JsonObject obj && obj.TryGetPropertyValue("var", out var varNode))
            return ExtractVarPath(varNode);

        if (args is JsonArray arr && arr.Count > 0)
        {
            var first = arr[0];
            if (first is JsonValue firstVal && firstVal.TryGetValue<string>(out var firstStr))
                return firstStr;
            if (first is JsonObject firstObj && firstObj.TryGetPropertyValue("var", out var nestedVar))
                return ExtractVarPath(nestedVar);
        }

        return null;
    }

    private static string? ExtractVarPath(JsonNode? varNode)
    {
        if (varNode is JsonValue jv && jv.TryGetValue<string>(out var s))
            return s;

        if (varNode is JsonArray arr && arr.Count > 0 && arr[0] is JsonValue first && first.TryGetValue<string>(out var fs))
            return fs;

        return null;
    }

    private static JsonArray? ResolveDetailArray(EvaluationContext context, string detailCode)
    {
        if (context.TryFind(detailCode, out var direct) && direct is JsonArray directArr)
            return directArr;

        if (context.TryFind($"details.{detailCode}", out var nested) && nested is JsonArray nestedArr)
            return nestedArr;

        return null;
    }

    /// <summary>自定义运算符：round(value, digits?)，采用远离零的四舍五入。</summary>
    private sealed class RoundOperatorRule : IRule
    {
        public JsonNode? Apply(JsonNode? args, EvaluationContext context)
        {
            JsonNode? valueExpr;
            JsonNode? digitsExpr = null;

            if (args is JsonArray arr)
            {
                valueExpr = arr.Count > 0 ? arr[0] : null;
                digitsExpr = arr.Count > 1 ? arr[1] : null;
            }
            else
            {
                valueExpr = args;
            }

            if (valueExpr is null)
                return JsonValue.Create(0m);

            var evaluatedVal = Json.Logic.JsonLogic.Apply(valueExpr, context);
            var decVal = TryExtractDecimal(evaluatedVal);
            if (!decVal.HasValue)
                return JsonValue.Create(0m);

            var digits = 0;
            if (digitsExpr is not null)
            {
                var evaluatedDigits = Json.Logic.JsonLogic.Apply(digitsExpr, context);
                var decDigits = TryExtractDecimal(evaluatedDigits);
                if (decDigits.HasValue)
                {
                    digits = Math.Clamp((int)decDigits.Value, 0, 15);
                }
            }

            return JsonValue.Create(Math.Round(decVal.Value, digits, MidpointRounding.AwayFromZero));
        }
    }

    /// <summary>自定义运算符：sum("detail.field" | "details.detail.field")。</summary>
    private sealed class SumOperatorRule : IRule
    {
        public JsonNode? Apply(JsonNode? args, EvaluationContext context)
        {
            var path = ExtractPathArgument(args);
            if (!string.IsNullOrWhiteSpace(path))
            {
                var normalized = path.StartsWith("details.", StringComparison.Ordinal)
                    ? path["details.".Length..]
                    : path;

                var dotIdx = normalized.IndexOf('.', StringComparison.Ordinal);
                if (dotIdx > 0 && dotIdx < normalized.Length - 1)
                {
                    var detailCode = normalized[..dotIdx];
                    var fieldCode = normalized[(dotIdx + 1)..];
                    var rows = ResolveDetailArray(context, detailCode);
                    if (rows is null || rows.Count == 0)
                        return JsonValue.Create(0m);

                    decimal total = 0m;
                    foreach (var row in rows)
                    {
                        if (row is JsonObject rowObj && rowObj.TryGetPropertyValue(fieldCode, out var cell))
                        {
                            var num = TryExtractDecimal(cell);
                            if (num.HasValue)
                                total += num.Value;
                        }
                    }

                    return JsonValue.Create(total);
                }
            }

            // 兜底：若传入的是数组表达式，累加所有数值元素
            var evaluated = args is not null ? Json.Logic.JsonLogic.Apply(args, context) : null;
            if (evaluated is JsonArray evalArr)
            {
                decimal sum = 0m;
                foreach (var item in evalArr)
                {
                    var num = TryExtractDecimal(item);
                    if (num.HasValue)
                        sum += num.Value;
                }
                return JsonValue.Create(sum);
            }

            return JsonValue.Create(0m);
        }
    }

    /// <summary>自定义运算符：count("detail" | "details.detail")。</summary>
    private sealed class CountOperatorRule : IRule
    {
        public JsonNode? Apply(JsonNode? args, EvaluationContext context)
        {
            var path = ExtractPathArgument(args);
            if (!string.IsNullOrWhiteSpace(path))
            {
                var detailCode = path.StartsWith("details.", StringComparison.Ordinal)
                    ? path["details.".Length..]
                    : path;

                var rows = ResolveDetailArray(context, detailCode);
                return JsonValue.Create(rows?.Count ?? 0);
            }

            var evaluated = args is not null ? Json.Logic.JsonLogic.Apply(args, context) : null;
            if (evaluated is JsonArray evalArr)
                return JsonValue.Create(evalArr.Count);

            return JsonValue.Create(0);
        }
    }

    /// <summary>自定义运算符：today([]) 返回当前 UTC 日期（yyyy-MM-dd），支持测试注入覆写。</summary>
    private sealed class TodayOperatorRule : IRule
    {
        public JsonNode Apply(JsonNode? args, EvaluationContext context)
        {
            var provider = TodayProviderScope.Value;
            var date = provider is not null
                ? provider()
                : DateOnly.FromDateTime(DateTime.UtcNow);

            return JsonValue.Create(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
    }
}
