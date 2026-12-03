namespace Admin.Server.Features.Barcode.Entities;

/// <summary>条码类型（Spec §10.1：单品码 / 批号码 / 容器码）。</summary>
public static class BarcodeKinds
{
    public const string Unit = "unit";
    public const string Lot = "lot";
    public const string Container = "container";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Unit,
        Lot,
        Container
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>条码流转状态（Spec §10.1：创建 / 暂收 / 在库 / 在途 / 已出库）。</summary>
public static class BarcodeFlowStatuses
{
    public const string Created = "created";
    public const string Received = "received";
    public const string InStock = "in_stock";
    public const string InTransit = "in_transit";
    public const string Issued = "issued";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Created,
        Received,
        InStock,
        InTransit,
        Issued
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Created
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>条码生效状态（Spec §10.1：正常 / 作废）。</summary>
public static class BarcodeValidStatuses
{
    public const string Normal = "normal";
    public const string Void = "void";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Normal,
        Void
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Normal
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>条码质量状态（Spec §10.1：未检 / 合格 / 不合格 / 报废）。</summary>
public static class BarcodeQualityStatuses
{
    public const string Uninspected = "uninspected";
    public const string Qualified = "qualified";
    public const string Unqualified = "unqualified";
    public const string Scrapped = "scrapped";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Uninspected,
        Qualified,
        Unqualified,
        Scrapped
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? Uninspected
            : All.FirstOrDefault(x => string.Equals(x, value.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? value.Trim().ToLowerInvariant();
}

/// <summary>条码履历动作类型（Spec §10.1）。</summary>
public static class BarcodeActions
{
    public const string Generate = "generate";
    public const string Print = "print";
    public const string Reprint = "reprint";
    public const string Receive = "receive";
    public const string Inspect = "inspect";
    public const string Putaway = "putaway";
    public const string Move = "move";
    public const string TransferOut = "transfer_out";
    public const string TransferIn = "transfer_in";
    public const string Issue = "issue";
    public const string Return = "return";
    public const string Split = "split";
    public const string Merge = "merge";
    public const string Replace = "replace";
    public const string Void = "void";
    public const string Pack = "pack";
    public const string Unpack = "unpack";
    public const string BindInStock = "bind_in_stock";
}

/// <summary>条码溯源关系类型（Spec §10.1）。</summary>
public static class BarcodeRelationTypes
{
    public const string Split = "split";
    public const string Merge = "merge";
    public const string Replace = "replace";
}

/// <summary>容器状态（Spec §10.5：空 / 使用中 / 停用）。</summary>
public static class ContainerStatuses
{
    public const string Empty = "empty";
    public const string InUse = "in_use";
    public const string Disabled = "disabled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Empty,
        InUse,
        Disabled
    };

    public static bool IsValid(string? value) => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());
}

/// <summary>容器作业日志动作（Spec §10.5）。</summary>
public static class ContainerLogActions
{
    public const string Pack = "pack";
    public const string Unpack = "unpack";
    public const string TransferOut = "transfer_out";
    public const string TransferIn = "transfer_in";
}

/// <summary>容器日志目标对象类型。</summary>
public static class ContainerTargetTypes
{
    public const string Barcode = "barcode";
    public const string Container = "container";
}

/// <summary>条码与容器默认编号规则编码及兜底模板。</summary>
public static class BarcodeSerialRuleCodes
{
    public const string UnitBarcode = "bc_unit_code";
    public const string LotBarcode = "bc_lot_code";
    public const string ContainerBarcode = "bc_container_code";
    public const string LotNo = "bc_lot_no";
    public const string GenerateBatchNo = "bc_batch_no";

    public const string DefaultUnitPattern = "U-{yyyyMMdd}-{seq:6}";
    public const string DefaultLotPattern = "L-{yyyyMMdd}-{seq:6}";
    public const string DefaultContainerPattern = "C-{yyyyMMdd}-{seq:5}";
    public const string DefaultLotNoPattern = "LOT-{yyyyMMdd}-{seq:4}";
    public const string DefaultBatchNoPattern = "BG-{yyyyMMdd}-{seq:4}";
}

/// <summary>条码中心关联低代码通用表（挂起/幂等/打印）的页面与业务标识常量。</summary>
public static class BarcodePageCodes
{
    public const string Barcode = "bc_barcode";
    public const string Generate = "bc_generate";
    public const string Container = "bc_container";
    public const string HoldPageCode = "bc_barcode";
    public const string PrintBizType = "bc_barcode";
}
