namespace Admin.Framework.Auth;

/// <summary>
/// 内置标准 9 权限动作元数据定义。
/// </summary>
public sealed record BuiltinPermissionActionDefinition(
    int Sort,
    string Code,
    string Name,
    string Description);

/// <summary>
/// 权限码解析结果（标准动作或 <c>*:action:{code}</c> 独立动作）。
/// </summary>
public sealed record ParsedPermissionCode(
    string Scope,
    string Action,
    bool IsStandalone,
    string? StandaloneCode);

/// <summary>
/// 系统统一 9 权限动作常量与权限码解析工具。
/// </summary>
public static class PermissionActions
{
    public const string Select = "select";
    public const string Create = "create";
    public const string Update = "update";
    public const string Delete = "delete";
    public const string Import = "import";
    public const string Export = "export";
    public const string Audit = "audit";
    public const string Unaudit = "unaudit";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
    [
        Select,
        Create,
        Update,
        Delete,
        Import,
        Export,
        Audit,
        Unaudit,
        Other
    ];

    public static readonly IReadOnlyList<BuiltinPermissionActionDefinition> BuiltinDefinitions =
    [
        new(1, Select, "查询", "菜单可见、可打开列表和详情"),
        new(2, Create, "新增", "新增与拉单新增"),
        new(3, Update, "修改", "编辑与保存"),
        new(4, Delete, "删除", "单条或批量软删除"),
        new(5, Import, "导入", "Excel / CSV 批量导入"),
        new(6, Export, "导出", "导出文件"),
        new(7, Audit, "审核", "确认与审核共用"),
        new(8, Unaudit, "反审核", "取消确认与反审核共用"),
        new(9, Other, "更多功能", "打印、重置密码、租户菜单、日志清理、页面发布及普通自定义操作总开关")
    ];

    private static readonly HashSet<string> StandardSet = new(All, StringComparer.Ordinal);

    /// <summary>判断动作编码是否为标准 9 动作之一。</summary>
    public static bool IsStandardAction(string? action)
        => !string.IsNullOrWhiteSpace(action) && StandardSet.Contains(action.Trim());

    /// <summary>
    /// 解析权限编码：支持 <c>{scope}:{action}</c> 与独立权限 <c>{scope}:action:{standaloneCode}</c>。
    /// </summary>
    public static bool TryParse(string? permissionCode, out ParsedPermissionCode parsed)
    {
        parsed = default!;
        if (string.IsNullOrWhiteSpace(permissionCode))
            return false;

        var trimmed = permissionCode.Trim();
        const string actionMarker = ":action:";
        var actionIdx = trimmed.LastIndexOf(actionMarker, StringComparison.Ordinal);
        if (actionIdx > 0)
        {
            var scope = trimmed[..actionIdx];
            var standaloneCode = trimmed[(actionIdx + actionMarker.Length)..];
            if (!string.IsNullOrWhiteSpace(scope)
                && !string.IsNullOrWhiteSpace(standaloneCode)
                && !standaloneCode.Contains(':', StringComparison.Ordinal))
            {
                parsed = new ParsedPermissionCode(scope, "action", IsStandalone: true, StandaloneCode: standaloneCode);
                return true;
            }
        }

        var lastColon = trimmed.LastIndexOf(':');
        if (lastColon <= 0 || lastColon >= trimmed.Length - 1)
            return false;

        var stdScope = trimmed[..lastColon];
        var stdAction = trimmed[(lastColon + 1)..];
        if (string.IsNullOrWhiteSpace(stdScope) || string.IsNullOrWhiteSpace(stdAction))
            return false;

        parsed = new ParsedPermissionCode(stdScope, stdAction, IsStandalone: false, StandaloneCode: null);
        return true;
    }
}
