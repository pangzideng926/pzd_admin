namespace Admin.Server.Features.Warehouse.PutawayReplenish.Entities;

/// <summary>
/// 上架策略与补货管理物理表名常量（S2 B2-01 / B2-02）。
/// </summary>
public static class PutawayReplenishTables
{
    public const string PutawayRule = "wms_putaway_rule";
    public const string PutawayLog = "wms_putaway_log";
    public const string ReplenishRule = "wms_replenish_rule";
    public const string ReplenishTask = "wms_replenish_task";
}

/// <summary>
/// 补货任务单号编号规则常量。
/// </summary>
public static class PutawayReplenishNumberRules
{
    public const string ReplenishTask = "wms_replenish_task_no";
    public const string DefaultReplenishTaskPattern = "RP-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 补货任务单状态常量。
/// </summary>
public static class ReplenishTaskStatuses
{
    public const string Open = "Open";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Open,
        InProgress,
        Completed,
        Cancelled
    };

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Open
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim();
}

/// <summary>
/// 上架策略与补货管理权限码常量。
/// </summary>
public static class PutawayReplenishPermissions
{
    public const string PutawaySelect = "wms:putaway:select";
    public const string PutawayCreate = "wms:putaway:create";
    public const string PutawayUpdate = "wms:putaway:update";
    public const string PutawayDelete = "wms:putaway:delete";

    public const string ReplenishSelect = "wms:replenish:select";
    public const string ReplenishCreate = "wms:replenish:create";
    public const string ReplenishUpdate = "wms:replenish:update";
    public const string ReplenishDelete = "wms:replenish:delete";
    public const string ReplenishOther = "wms:replenish:other";
}
