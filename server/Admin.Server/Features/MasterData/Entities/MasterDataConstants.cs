namespace Admin.Server.Features.MasterData.Entities;

/// <summary>主数据通用启停状态。</summary>
public static class MasterDataStatus
{
    public const int Disabled = 0;
    public const int Enabled = 1;

    public static bool IsValid(int status) => status is Disabled or Enabled;
}

/// <summary>物料来源（Spec §9.2）。</summary>
public static class MaterialSources
{
    public const string SelfMade = "self_made";
    public const string Purchase = "purchase";
    public const string Outsource = "outsource";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        SelfMade,
        Purchase,
        Outsource
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Purchase
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? value.Trim().ToLowerInvariant();
}

/// <summary>物料管控类型（Spec §9.2：单品 / 品号 / 批号）。</summary>
public static class MaterialControlTypes
{
    public const string Unit = "unit";
    public const string Item = "item";
    public const string Lot = "lot";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Unit,
        Item,
        Lot
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Lot
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? value.Trim().ToLowerInvariant();
}

/// <summary>物料来料检验方式（Spec §9.2：免检 / 需检 / 严控）。</summary>
public static class MaterialInspectModes
{
    public const string Exempt = "exempt";
    public const string Required = "required";
    public const string Strict = "strict";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Exempt,
        Required,
        Strict
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Exempt
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? value.Trim().ToLowerInvariant();
}

/// <summary>物料场景默认仓位适用场景（Spec §9.2）。</summary>
public static class MaterialLocationScenes
{
    public const string Inbound = "inbound";
    public const string Issue = "issue";
    public const string Return = "return";
    public const string TransferOut = "transfer_out";
    public const string TransferIn = "transfer_in";
    public const string Scrap = "scrap";
    public const string Backflush = "backflush";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Inbound,
        Issue,
        Return,
        TransferOut,
        TransferIn,
        Scrap,
        Backflush
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmed = value.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "入库推荐" or "inbound_recommend" => Inbound,
            "发料" => Issue,
            "退料" => Return,
            "调出" => TransferOut,
            "调入" => TransferIn,
            "报废" => Scrap,
            "倒扣" => Backflush,
            _ => All.FirstOrDefault(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed.ToLowerInvariant()
        };
    }
}

/// <summary>物料检验抽样方式（Spec §9.2：固定数量 / 百分比）。</summary>
public static class MaterialSamplingModes
{
    public const string Fixed = "fixed";
    public const string Percent = "percent";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Fixed,
        Percent
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>仓库类型（Spec §9.3：普通 / 线边 / 委外 / 报废 / 待检）。</summary>
public static class WarehouseTypes
{
    public const string Normal = "normal";
    public const string Lineside = "lineside";
    public const string Outsource = "outsource";
    public const string Scrap = "scrap";
    public const string Inspect = "inspect";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Normal,
        Lineside,
        Outsource,
        Scrap,
        Inspect
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>容器类型分类（Spec §9.5：托盘 / 周转箱 / 纸箱 / 其他）。</summary>
public static class ContainerKinds
{
    public const string Pallet = "pallet";
    public const string Tote = "tote";
    public const string Carton = "carton";
    public const string Other = "other";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pallet,
        Tote,
        Carton,
        Other
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>容器容量计算模式（Spec §9.5：按条码个数 / 按数量）。</summary>
public static class ContainerCapacityModes
{
    public const string BarcodeCount = "barcode_count";
    public const string Qty = "qty";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        BarcodeCount,
        Qty
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>BOM 行发料方式（Spec §9.6：领料 / 倒扣）。</summary>
public static class BomIssueModes
{
    public const string Pick = "pick";
    public const string Backflush = "backflush";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pick,
        Backflush
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>BOM / 工艺路线审核状态（S3 B3-01/B3-02：0=草稿、1=已确认、2=已审核、3=已停用/失效）。</summary>
public static class MesMasterDocStatus
{
    public const int Draft = 0;
    public const int Confirmed = 1;
    public const int Audited = 2;
    public const int Disabled = 3;

    public static bool IsValid(int status) => status is Draft or Confirmed or Audited or Disabled;

    public static bool IsReadOnly(int docStatus) => docStatus is Audited or Disabled;
}

/// <summary>工艺路线工序检验点类型（S3 B3-02：无 / 首检 / 巡检 / 末检）。</summary>
public static class QcCheckpointTypes
{
    public const string None = "none";
    public const string First = "first";
    public const string Patrol = "patrol";
    public const string Final = "final";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        None,
        First,
        Patrol,
        Final
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? None
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? value.Trim().ToLowerInvariant();
}

/// <summary>不良严重等级（Spec §9.7：严重 / 一般 / 轻微）。</summary>
public static class DefectLevels
{
    public const string Critical = "critical";
    public const string Major = "major";
    public const string Minor = "minor";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Critical,
        Major,
        Minor
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>检验项目类型（Spec §9.7：计数 / 计量 / 文本）。</summary>
public static class InspectItemKinds
{
    public const string Count = "count";
    public const string Measure = "measure";
    public const string Text = "text";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Count,
        Measure,
        Text
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}
