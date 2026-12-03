using System.Globalization;
using System.Text.Json;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;

namespace Admin.Server.Features.LowCode.Publish;

/// <summary>
/// 对比已发布版本快照与当前草稿的 <see cref="PageConfig"/>，生成字段级/配置级变更列表。
/// </summary>
public static class PageConfigDiffCalculator
{
    public static IReadOnlyList<ConfigChangeItem> Calculate(PageConfig? prevConfig, PageConfig draftConfig)
    {
        ArgumentNullException.ThrowIfNull(draftConfig);
        if (prevConfig is null)
        {
            return [];
        }

        var changes = new List<ConfigChangeItem>();

        DiffBasic(prevConfig, draftConfig, changes);
        DiffFields(
            scope: "header",
            scopePrefix: "单头字段",
            codePrefix: null,
            prevFields: prevConfig.Header?.Fields ?? [],
            nextFields: draftConfig.Header?.Fields ?? [],
            changes: changes);
        DiffDetails(prevConfig.Details ?? [], draftConfig.Details ?? [], changes);
        DiffActions(prevConfig.Actions ?? [], draftConfig.Actions ?? [], changes);
        DiffRules(prevConfig.Rules ?? [], draftConfig.Rules ?? [], changes);

        return changes;
    }

    private static void DiffBasic(PageConfig prev, PageConfig next, List<ConfigChangeItem> changes)
    {
        var prevBasic = prev.Basic ?? new PageBasicConfig();
        var nextBasic = next.Basic ?? new PageBasicConfig();
        var targetCode = string.IsNullOrWhiteSpace(nextBasic.Code) ? prevBasic.Code : nextBasic.Code;
        var targetLabel = string.IsNullOrWhiteSpace(nextBasic.Name) ? prevBasic.Name : nextBasic.Name;

        void AddBasicModify(string fieldLabel, string? before, string? after)
        {
            var normBefore = NormalizeText(before);
            var normAfter = NormalizeText(after);
            if (string.Equals(normBefore, normAfter, StringComparison.Ordinal))
                return;

            changes.Add(new ConfigChangeItem(
                Scope: "basic",
                TargetCode: targetCode,
                TargetLabel: targetLabel,
                ChangeType: "Modify",
                FieldLabel: fieldLabel,
                Before: normBefore,
                After: normAfter,
                Description: $"{fieldLabel}：'{normBefore ?? "（空）"}' → '{normAfter ?? "（空）"}'"));
        }

        AddBasicModify("页面名称", prevBasic.Name, nextBasic.Name);
        AddBasicModify("单据身份", NormalizeDefault(prevBasic.Category, "business"), NormalizeDefault(nextBasic.Category, "business"));
        AddBasicModify("打开方式", prevBasic.OpenMode, nextBasic.OpenMode);
        AddBasicModify("页面描述", prevBasic.Description, nextBasic.Description);
        AddBasicModify("保存即审核", FormatJson(prevBasic.AutoAudit), FormatJson(nextBasic.AutoAudit));
        AddBasicModify("显示本页合计", BoolText(prevBasic.ShowPageSummary ?? true), BoolText(nextBasic.ShowPageSummary ?? true));
        AddBasicModify("显示全部合计", BoolText(prevBasic.ShowTotalSummary ?? true), BoolText(nextBasic.ShowTotalSummary ?? true));
        AddBasicModify("完工判定公式", FormatJson(prevBasic.Progress?.Done), FormatJson(nextBasic.Progress?.Done));

        var prevDrawer = prevBasic.Drawer is null ? null : $"{prevBasic.Drawer.Placement}/{prevBasic.Drawer.Size}%";
        var nextDrawer = nextBasic.Drawer is null ? null : $"{nextBasic.Drawer.Placement}/{nextBasic.Drawer.Size}%";
        AddBasicModify("抽屉配置", prevDrawer, nextDrawer);

        var prevCols = (prev.Header?.Columns ?? 2).ToString(CultureInfo.InvariantCulture);
        var nextCols = (next.Header?.Columns ?? 2).ToString(CultureInfo.InvariantCulture);
        AddBasicModify("表单栅格列数", prevCols, nextCols);

        var prevGroups = SerializeCanonical(prev.Header?.Groups ?? []);
        var nextGroups = SerializeCanonical(next.Header?.Groups ?? []);
        if (!string.Equals(prevGroups, nextGroups, StringComparison.Ordinal))
        {
            AddBasicModify(
                "单头分组",
                string.Join("、", (prev.Header?.Groups ?? []).Select(g => $"{g.Title}({g.Code})")),
                string.Join("、", (next.Header?.Groups ?? []).Select(g => $"{g.Title}({g.Code})")));
        }

        if (!string.Equals(SerializeCanonical(prev.StatusFields ?? []), SerializeCanonical(next.StatusFields ?? []), StringComparison.Ordinal))
        {
            AddBasicModify(
                "自定义状态字段",
                string.Join("、", (prev.StatusFields ?? []).Select(s => $"{s.Label}({s.Code})")),
                string.Join("、", (next.StatusFields ?? []).Select(s => $"{s.Label}({s.Code})")));
        }

        if (!string.Equals(SerializeCanonical(prev.Prints ?? []), SerializeCanonical(next.Prints ?? []), StringComparison.Ordinal))
        {
            AddBasicModify(
                "打印模板绑定",
                string.Join("、", (prev.Prints ?? []).Select(p => p.TemplateCode)),
                string.Join("、", (next.Prints ?? []).Select(p => p.TemplateCode)));
        }

        var prevMenu = prev.Menu;
        var nextMenu = next.Menu;
        if (!string.Equals(SerializeCanonical(prevMenu), SerializeCanonical(nextMenu), StringComparison.Ordinal))
        {
            AddBasicModify(
                "菜单配置",
                prevMenu is null ? null : $"parent={prevMenu.ParentId},icon={prevMenu.Icon},sort={prevMenu.Sort},client={prevMenu.Client}",
                nextMenu is null ? null : $"parent={nextMenu.ParentId},icon={nextMenu.Icon},sort={nextMenu.Sort},client={nextMenu.Client}");
        }
    }

    private static void DiffDetails(
        IReadOnlyList<DetailTableConfig> prevDetails,
        IReadOnlyList<DetailTableConfig> nextDetails,
        List<ConfigChangeItem> changes)
    {
        var prevByCode = prevDetails
            .Where(d => !string.IsNullOrWhiteSpace(d.Code))
            .ToDictionary(d => d.Code.Trim(), StringComparer.OrdinalIgnoreCase);
        var nextByCode = nextDetails
            .Where(d => !string.IsNullOrWhiteSpace(d.Code))
            .ToDictionary(d => d.Code.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var prevDetail in prevDetails)
        {
            var code = prevDetail.Code?.Trim() ?? string.Empty;
            if (!nextByCode.ContainsKey(code))
            {
                changes.Add(new ConfigChangeItem(
                    Scope: "detail",
                    TargetCode: code,
                    TargetLabel: prevDetail.Title,
                    ChangeType: "Remove",
                    FieldLabel: "明细表",
                    Before: prevDetail.Title,
                    After: null,
                    Description: $"移除明细表 '{prevDetail.Title}' ({code})"));
            }
        }

        foreach (var nextDetail in nextDetails)
        {
            var code = nextDetail.Code?.Trim() ?? string.Empty;
            if (!prevByCode.TryGetValue(code, out var prevDetail))
            {
                changes.Add(new ConfigChangeItem(
                    Scope: "detail",
                    TargetCode: code,
                    TargetLabel: nextDetail.Title,
                    ChangeType: "Add",
                    FieldLabel: "明细表",
                    Before: null,
                    After: nextDetail.Title,
                    Description: $"新增明细表 '{nextDetail.Title}' ({code})"));
                continue;
            }

            void AddDetailModify(string propLabel, string? before, string? after)
            {
                var normBefore = NormalizeText(before);
                var normAfter = NormalizeText(after);
                if (string.Equals(normBefore, normAfter, StringComparison.Ordinal))
                    return;

                changes.Add(new ConfigChangeItem(
                    Scope: "detail",
                    TargetCode: code,
                    TargetLabel: nextDetail.Title,
                    ChangeType: "Modify",
                    FieldLabel: propLabel,
                    Before: normBefore,
                    After: normAfter,
                    Description: $"明细表 '{nextDetail.Title}' ({code}) {propLabel}：'{normBefore ?? "（空）"}' → '{normAfter ?? "（空）"}'"));
            }

            AddDetailModify("标题", prevDetail.Title, nextDetail.Title);
            AddDetailModify("明细表类型", NormalizeDefault(prevDetail.Kind, "edit"), NormalizeDefault(nextDetail.Kind, "edit"));
            AddDetailModify("最少行数", (prevDetail.MinRows ?? 0).ToString(CultureInfo.InvariantCulture), (nextDetail.MinRows ?? 0).ToString(CultureInfo.InvariantCulture));
            AddDetailModify("允许新增行", BoolText(prevDetail.AllowAdd), BoolText(nextDetail.AllowAdd));
            AddDetailModify("允许删除行", BoolText(prevDetail.AllowDelete), BoolText(nextDetail.AllowDelete));
            AddDetailModify("默认保留空行", BoolText(prevDetail.BlankRow ?? true), BoolText(nextDetail.BlankRow ?? true));
            AddDetailModify("行唯一键", string.Join(",", prevDetail.UniqueBy ?? []), string.Join(",", nextDetail.UniqueBy ?? []));

            DiffFields(
                scope: "detail",
                scopePrefix: $"明细表 '{nextDetail.Title}' 字段",
                codePrefix: code,
                prevFields: prevDetail.Fields ?? [],
                nextFields: nextDetail.Fields ?? [],
                changes: changes);
        }
    }

    private static void DiffFields(
        string scope,
        string scopePrefix,
        string? codePrefix,
        IReadOnlyList<FieldConfig> prevFields,
        IReadOnlyList<FieldConfig> nextFields,
        List<ConfigChangeItem> changes)
    {
        var prevByCode = prevFields
            .Where(f => !string.IsNullOrWhiteSpace(f.Code))
            .ToDictionary(f => f.Code.Trim(), StringComparer.OrdinalIgnoreCase);
        var nextByCode = nextFields
            .Where(f => !string.IsNullOrWhiteSpace(f.Code))
            .ToDictionary(f => f.Code.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var prevField in prevFields)
        {
            var rawCode = prevField.Code?.Trim() ?? string.Empty;
            if (!nextByCode.ContainsKey(rawCode))
            {
                var fullCode = string.IsNullOrEmpty(codePrefix) ? rawCode : $"{codePrefix}.{rawCode}";
                changes.Add(new ConfigChangeItem(
                    Scope: scope,
                    TargetCode: fullCode,
                    TargetLabel: prevField.Label,
                    ChangeType: "Remove",
                    FieldLabel: "字段",
                    Before: prevField.Label,
                    After: null,
                    Description: $"移除{scopePrefix} '{prevField.Label}' ({rawCode})"));
            }
        }

        foreach (var nextField in nextFields)
        {
            var rawCode = nextField.Code?.Trim() ?? string.Empty;
            var fullCode = string.IsNullOrEmpty(codePrefix) ? rawCode : $"{codePrefix}.{rawCode}";
            if (!prevByCode.TryGetValue(rawCode, out var prevField))
            {
                changes.Add(new ConfigChangeItem(
                    Scope: scope,
                    TargetCode: fullCode,
                    TargetLabel: nextField.Label,
                    ChangeType: "Add",
                    FieldLabel: "字段",
                    Before: null,
                    After: nextField.Label,
                    Description: $"新增{scopePrefix} '{nextField.Label}' ({rawCode})"));
                continue;
            }

            void AddFieldModify(string propLabel, string? before, string? after)
            {
                var normBefore = NormalizeText(before);
                var normAfter = NormalizeText(after);
                if (string.Equals(normBefore, normAfter, StringComparison.Ordinal))
                    return;

                changes.Add(new ConfigChangeItem(
                    Scope: scope,
                    TargetCode: fullCode,
                    TargetLabel: nextField.Label,
                    ChangeType: "Modify",
                    FieldLabel: propLabel,
                    Before: normBefore,
                    After: normAfter,
                    Description: $"{scopePrefix} '{rawCode}' {propLabel}：'{normBefore ?? "（空）"}' → '{normAfter ?? "（空）"}'"));
            }

            AddFieldModify("标签", prevField.Label, nextField.Label);
            AddFieldModify("控件类型", prevField.Control, nextField.Control);
            AddFieldModify("数据类型", prevField.DataType, nextField.DataType);
            AddFieldModify("长度", prevField.Length?.ToString(CultureInfo.InvariantCulture), nextField.Length?.ToString(CultureInfo.InvariantCulture));
            AddFieldModify("精度", prevField.Precision?.ToString(CultureInfo.InvariantCulture), nextField.Precision?.ToString(CultureInfo.InvariantCulture));
            AddFieldModify("小数位", prevField.Scale?.ToString(CultureInfo.InvariantCulture), nextField.Scale?.ToString(CultureInfo.InvariantCulture));
            AddFieldModify("必填", BoolText(prevField.Required), BoolText(nextField.Required));
            AddFieldModify("唯一", BoolText(prevField.Unique), BoolText(nextField.Unique));
            AddFieldModify("数量槽", prevField.Slot, nextField.Slot);
            AddFieldModify("提示说明", prevField.Help, nextField.Help);
            AddFieldModify("默认值", FormatDefault(prevField.Default), FormatDefault(nextField.Default));
            AddFieldModify("数据源", FormatSource(prevField.Source), FormatSource(nextField.Source));
            AddFieldModify("表单分组", prevField.Form?.Group, nextField.Form?.Group);
            AddFieldModify("栅格列跨度", (prevField.Form?.Span ?? 1).ToString(CultureInfo.InvariantCulture), (nextField.Form?.Span ?? 1).ToString(CultureInfo.InvariantCulture));
            AddFieldModify("只读", BoolText(prevField.Form?.Readonly ?? false), BoolText(nextField.Form?.Readonly ?? false));
            AddFieldModify("只读条件", FormatJson(prevField.Form?.ReadonlyWhen), FormatJson(nextField.Form?.ReadonlyWhen));
            AddFieldModify("隐藏条件", FormatJson(prevField.Form?.HiddenWhen), FormatJson(nextField.Form?.HiddenWhen));
            AddFieldModify("列表展示", BoolText(prevField.List?.Show ?? true), BoolText(nextField.List?.Show ?? true));
            AddFieldModify("列表列宽", prevField.List?.Width?.ToString(CultureInfo.InvariantCulture), nextField.List?.Width?.ToString(CultureInfo.InvariantCulture));
            AddFieldModify("列表排序", BoolText(prevField.List?.Sortable ?? false), BoolText(nextField.List?.Sortable ?? false));
            AddFieldModify("快捷筛选", BoolText(prevField.List?.QuickFilter ?? false), BoolText(nextField.List?.QuickFilter ?? false));
            AddFieldModify("条件筛选", BoolText(prevField.List?.Condition ?? false), BoolText(nextField.List?.Condition ?? false));
            AddFieldModify("表头筛选", BoolText(prevField.List?.ColumnFilter ?? false), BoolText(nextField.List?.ColumnFilter ?? false));
            AddFieldModify("汇总方式", prevField.List?.Summary, nextField.List?.Summary);
        }
    }

    private static void DiffActions(
        IReadOnlyList<PageActionConfig> prevActions,
        IReadOnlyList<PageActionConfig> nextActions,
        List<ConfigChangeItem> changes)
    {
        var prevByCode = prevActions
            .Where(a => !string.IsNullOrWhiteSpace(a.Code))
            .ToDictionary(a => a.Code.Trim(), StringComparer.OrdinalIgnoreCase);
        var nextByCode = nextActions
            .Where(a => !string.IsNullOrWhiteSpace(a.Code))
            .ToDictionary(a => a.Code.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var prev in prevActions)
        {
            var code = prev.Code?.Trim() ?? string.Empty;
            if (!nextByCode.ContainsKey(code))
            {
                changes.Add(new ConfigChangeItem(
                    Scope: "action",
                    TargetCode: code,
                    TargetLabel: prev.Label,
                    ChangeType: "Remove",
                    FieldLabel: "操作动作",
                    Before: prev.Label,
                    After: null,
                    Description: $"移除操作 '{prev.Label}' ({code})"));
            }
        }

        foreach (var next in nextActions)
        {
            var code = next.Code?.Trim() ?? string.Empty;
            if (!prevByCode.TryGetValue(code, out var prev))
            {
                changes.Add(new ConfigChangeItem(
                    Scope: "action",
                    TargetCode: code,
                    TargetLabel: next.Label,
                    ChangeType: "Add",
                    FieldLabel: "操作动作",
                    Before: null,
                    After: next.Label,
                    Description: $"新增操作 '{next.Label}' ({code})"));
                continue;
            }

            if (string.Equals(SerializeCanonical(prev), SerializeCanonical(next), StringComparison.Ordinal))
                continue;

            changes.Add(new ConfigChangeItem(
                Scope: "action",
                TargetCode: code,
                TargetLabel: next.Label,
                ChangeType: "Modify",
                FieldLabel: "操作配置",
                Before: $"{prev.Label} (启用:{BoolText(prev.Enabled)}, 位置:{prev.Scope})",
                After: $"{next.Label} (启用:{BoolText(next.Enabled)}, 位置:{next.Scope})",
                Description: $"修改操作 '{next.Label}' ({code})"));
        }
    }

    private static void DiffRules(
        IReadOnlyList<PageRuleConfig> prevRules,
        IReadOnlyList<PageRuleConfig> nextRules,
        List<ConfigChangeItem> changes)
    {
        var prevById = prevRules
            .Where(r => !string.IsNullOrWhiteSpace(r.Id))
            .ToDictionary(r => r.Id.Trim(), StringComparer.OrdinalIgnoreCase);
        var nextById = nextRules
            .Where(r => !string.IsNullOrWhiteSpace(r.Id))
            .ToDictionary(r => r.Id.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var prev in prevRules)
        {
            var id = prev.Id?.Trim() ?? string.Empty;
            if (!nextById.ContainsKey(id))
            {
                var label = string.IsNullOrWhiteSpace(prev.Message) ? id : prev.Message!;
                changes.Add(new ConfigChangeItem(
                    Scope: "rule",
                    TargetCode: id,
                    TargetLabel: label,
                    ChangeType: "Remove",
                    FieldLabel: "校验规则",
                    Before: $"{prev.Type}: {label}",
                    After: null,
                    Description: $"移除规则 '{id}' ({prev.Type})"));
            }
        }

        foreach (var next in nextRules)
        {
            var id = next.Id?.Trim() ?? string.Empty;
            var label = string.IsNullOrWhiteSpace(next.Message) ? id : next.Message!;
            if (!prevById.TryGetValue(id, out var prev))
            {
                changes.Add(new ConfigChangeItem(
                    Scope: "rule",
                    TargetCode: id,
                    TargetLabel: label,
                    ChangeType: "Add",
                    FieldLabel: "校验规则",
                    Before: null,
                    After: $"{next.Type}: {label}",
                    Description: $"新增规则 '{id}' ({next.Type})"));
                continue;
            }

            if (string.Equals(SerializeCanonical(prev), SerializeCanonical(next), StringComparison.Ordinal))
                continue;

            changes.Add(new ConfigChangeItem(
                Scope: "rule",
                TargetCode: id,
                TargetLabel: label,
                ChangeType: "Modify",
                FieldLabel: "规则定义",
                Before: prev.Message ?? prev.Target ?? prev.Type,
                After: next.Message ?? next.Target ?? next.Type,
                Description: $"修改规则 '{id}' ({next.Type})"));
        }
    }

    private static string BoolText(bool value) => value ? "是" : "否";

    private static string? NormalizeText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NormalizeDefault(string? value, string defaultValue)
        => string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();

    private static string? FormatDefault(FieldDefaultConfig? def)
        => def is null ? null : $"{def.Type}:{FormatJson(def.Value) ?? string.Empty}";

    private static string? FormatSource(DataSourceRef? source)
        => source is null ? null : SerializeCanonical(source);

    private static string? FormatJson(JsonElement? element)
    {
        if (!element.HasValue || element.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        return element.Value.GetRawText();
    }

    private static string SerializeCanonical<T>(T value)
        => JsonSerializer.Serialize(value, AdminJsonOptions.Default);
}
