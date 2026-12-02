using Admin.Framework.Web;

namespace Admin.Server.Features.Barcode.Dtos;

/// <summary>容器分页查询参数。</summary>
public sealed class ContainerPageQuery : PageQuery
{
    public string? Code { get; set; }
    public long? ContainerTypeId { get; set; }
    public string? Status { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public long? ParentContainerId { get; set; }
    public bool? AllowNest { get; set; }
    public string? Keyword { get; set; }
}

/// <summary>容器主档案 DTO（含容器类型、仓位与内容物汇总统计）。</summary>
public sealed class BcContainerDto
{
    public long Id { get; init; }
    public long BarcodeId { get; init; }
    public string Code { get; init; } = string.Empty;
    public long ContainerTypeId { get; init; }
    public string? ContainerTypeCode { get; init; }
    public string? ContainerTypeName { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string CapacityMode { get; init; } = string.Empty;
    public decimal Capacity { get; init; }
    public bool AllowNest { get; init; }
    public string Status { get; init; } = string.Empty;
    public long? ParentContainerId { get; init; }
    public string? ParentContainerCode { get; init; }
    public long? WarehouseId { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public long? LocationId { get; init; }
    public string? LocationCode { get; init; }
    public string? LocationName { get; init; }
    public int DirectItemCount { get; init; }
    public int TotalBarcodeCount { get; init; }
    public decimal TotalQty { get; init; }
    public bool IsHeld { get; init; }
    public string? HoldReason { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
}

/// <summary>容器作业日志 DTO。</summary>
public sealed class BcContainerLogDto
{
    public long Id { get; init; }
    public long ContainerId { get; init; }
    public string Action { get; init; } = string.Empty;
    public string TargetType { get; init; } = string.Empty;
    public long TargetId { get; init; }
    public string TargetCode { get; init; } = string.Empty;
    public decimal Qty { get; init; }
    public long? TargetContainerId { get; init; }
    public string? TargetContainerCode { get; init; }
    public long? FromWarehouseId { get; init; }
    public long? FromLocationId { get; init; }
    public long? ToWarehouseId { get; init; }
    public long? ToLocationId { get; init; }
    public long OperatorId { get; init; }
    public string? OperatorName { get; init; }
    public DateTime OccurredAt { get; init; }
    public string? TraceId { get; init; }
    public string? Remark { get; init; }
}

/// <summary>容器详情 DTO（含直接内容物、子容器、递归展开条码与作业日志）。</summary>
public sealed class ContainerDetailDto
{
    public BcContainerDto Container { get; init; } = new();
    public IReadOnlyList<BcBarcodeDto> Items { get; init; } = [];
    public IReadOnlyList<BcContainerDto> ChildContainers { get; init; } = [];
    public IReadOnlyList<BcBarcodeDto> ExpandedBarcodes { get; init; } = [];
    public IReadOnlyList<BcContainerLogDto> Logs { get; init; } = [];
}

/// <summary>批量生成容器码请求。</summary>
public sealed class ContainerGenerateRequest
{
    public long ContainerTypeId { get; set; }
    public int Count { get; set; } = 1;
    public string? Remark { get; set; }
}

/// <summary>容器装箱请求。</summary>
public sealed class ContainerPackRequest
{
    public List<string> TargetCodes { get; set; } = [];
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
}

/// <summary>容器拆箱请求。</summary>
public sealed class ContainerUnpackRequest
{
    public List<string>? TargetCodes { get; set; }
    public bool UnpackAll { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
}

/// <summary>容器转箱请求。</summary>
public sealed class ContainerTransferRequest
{
    public string ToContainerCode { get; set; } = string.Empty;
    public List<string>? TargetCodes { get; set; }
    public bool TransferAll { get; set; }
    public string? Remark { get; set; }
    public string? IdempotencyKey { get; set; }
}

/// <summary>容器转箱响应。</summary>
public sealed class ContainerTransferResultDto
{
    public BcContainerDto FromContainer { get; init; } = new();
    public BcContainerDto ToContainer { get; init; } = new();
}

/// <summary>单据移动触发容器联动请求（供 WP8 / 单据执行内核调用）。</summary>
public sealed record ContainerDocumentMovementRequest(
    long TenantId,
    long ContainerId,
    IReadOnlyCollection<long> MovedBarcodeIds,
    long? ToWarehouseId,
    long? ToLocationId,
    string? DocPage = null,
    long? DocId = null,
    string? DocNo = null,
    string? Remark = null);

/// <summary>扫码解析结果种类常量。</summary>
public static class ScanResolveKinds
{
    public const string Unit = "unit";
    public const string Lot = "lot";
    public const string Container = "container";
    public const string Material = "material";
    public const string Warehouse = "warehouse";
    public const string Location = "location";
    public const string Document = "document";
    public const string Unknown = "unknown";
}

/// <summary>扫码解析物料信息 DTO。</summary>
public sealed class ScanMaterialDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Spec { get; init; }
    public string? Model { get; init; }
    public string ControlType { get; init; } = string.Empty;
    public string InspectMode { get; init; } = string.Empty;
    public long StockUomId { get; init; }
    public string? StockUomCode { get; init; }
    public string? StockUomName { get; init; }
    public int Status { get; init; }
}

/// <summary>扫码解析库位信息 DTO。</summary>
public sealed class ScanLocationDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public string? Zone { get; init; }
    public bool IsDefault { get; init; }
    public bool IsFrozen { get; init; }
    public int Status { get; init; }
}

/// <summary>扫码解析业务单据信息 DTO。</summary>
public sealed class ScanDocumentDto
{
    public string PageCode { get; init; } = string.Empty;
    public string PageName { get; init; } = string.Empty;
    public long RecordId { get; init; }
    public string DocNo { get; init; } = string.Empty;
    public int? DocStatus { get; init; }
    public int? Progress { get; init; }
    public DateTime? CreatedAt { get; init; }
}

/// <summary>扫码解析仓库信息 DTO。</summary>
public sealed class ScanWarehouseDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public bool LocationRequired { get; init; }
    public int Status { get; init; }
    public long? DefaultLocationId { get; init; }
    public string? DefaultLocationCode { get; init; }
    public string? DefaultLocationName { get; init; }
}

/// <summary>统一扫码解析结果 DTO（PDA 与 Web 共用）。</summary>
public sealed class ScanResolveResultDto
{
    public bool Matched { get; init; }
    public string RawValue { get; init; } = string.Empty;
    public string Kind { get; init; } = ScanResolveKinds.Unknown;
    public BcBarcodeDto? Barcode { get; init; }
    public BcContainerDto? Container { get; init; }
    public IReadOnlyList<BcBarcodeDto> ExpandedBarcodes { get; init; } = [];
    public ScanMaterialDto? Material { get; init; }
    public ScanWarehouseDto? Warehouse { get; init; }
    public ScanLocationDto? Location { get; init; }
    public ScanDocumentDto? Document { get; init; }
}
