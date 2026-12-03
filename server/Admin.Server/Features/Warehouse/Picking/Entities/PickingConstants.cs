namespace Admin.Server.Features.Warehouse.Picking.Entities;

/// <summary>
/// 拣货与波次管理物理表名常量（S1 B1-03 / B1-04）。
/// </summary>
public static class PickingTables
{
    public const string PickList = "wms_pick_list";
    public const string PickListLine = "wms_pick_list_line";
    public const string PickShortage = "wms_pick_shortage";
    public const string PackRecord = "wms_pack_record";
    public const string Wave = "wms_wave";
    public const string WaveOrder = "wms_wave_order";
}

/// <summary>
/// 拣货单、波次与打包单号默认编号规则常量。
/// </summary>
public static class PickingNumberRules
{
    public const string PickList = "wms_pick_no";
    public const string Wave = "wms_wave_no";
    public const string PackRecord = "wms_pack_no";

    public const string DefaultPickPattern = "PK-{yyyyMMdd}-{seq:4}";
    public const string DefaultWavePattern = "WV-{yyyyMMdd}-{seq:4}";
    public const string DefaultPackPattern = "PKG-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 拣货单主表状态常量。
/// </summary>
public static class PickListStatuses
{
    public const string Draft = "Draft";
    public const string Released = "Released";
    public const string Picking = "Picking";
    public const string Picked = "Picked";
    public const string Packed = "Packed";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// 拣货单明细行状态常量。
/// </summary>
public static class PickListLineStatuses
{
    public const string Pending = "Pending";
    public const string Picking = "Picking";
    public const string Picked = "Picked";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// 拣货缺货记录状态常量。
/// </summary>
public static class PickShortageStatuses
{
    public const string Open = "Open";
    public const string Resolved = "Resolved";
    public const string Closed = "Closed";
}

/// <summary>
/// 波次单状态常量。
/// </summary>
public static class WaveStatuses
{
    public const string Draft = "Draft";
    public const string Released = "Released";
    public const string Picking = "Picking";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// 波次分组方式常量。
/// </summary>
public static class WaveGroupByModes
{
    public const string Route = "route";
    public const string Carrier = "carrier";
    public const string Manual = "manual";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Route,
        Carrier,
        Manual
    };

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Manual
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>
/// 波次释放生成拣货单策略常量。
/// </summary>
public static class WavePickStrategies
{
    /// <summary>合并为一张波次拣货单（按动线库位排序）。</summary>
    public const string Merge = "merge";

    /// <summary>按来源单据分别拆单生成多张拣货单。</summary>
    public const string SplitByOrder = "split_by_order";

    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), SplitByOrder, StringComparison.OrdinalIgnoreCase)
            ? SplitByOrder
            : Merge;
}

/// <summary>
/// 波次关联来源单据状态常量。
/// </summary>
public static class WaveOrderStatuses
{
    public const string Active = "Active";
    public const string Released = "Released";
    public const string SplitOut = "SplitOut";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// 拣货与波次管理权限码常量（遵循标准 9 动作命名）。
/// </summary>
public static class PickingPermissions
{
    public const string PickSelect = "wms:pick:select";
    public const string PickCreate = "wms:pick:create";
    public const string PickUpdate = "wms:pick:update";
    public const string PickOther = "wms:pick:other";

    public const string WaveSelect = "wms:wave:select";
    public const string WaveCreate = "wms:wave:create";
    public const string WaveUpdate = "wms:wave:update";
    public const string WaveOther = "wms:wave:other";
}
