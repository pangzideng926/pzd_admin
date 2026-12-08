using System.Text.Json;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus;
using Admin.Server.Features.System.Tasks;
using Admin.Server.Features.Warehouse.Picking.Dtos;

namespace Admin.Server.Features.Pda.Dtos;

/// <summary>
/// PDA 写命令统一幂等响应包装（Spec §13）。
/// </summary>
public sealed class PdaCommandResponseDto<T>
{
    public bool Duplicated { get; init; }
    public string IdempotencyKey { get; init; } = string.Empty;
    public string CommandType { get; init; } = string.Empty;
    public DateTime ExecutedAt { get; init; }
    public string? DocNo { get; set; }
    public long? DiffDocId { get; set; }
    public string? DiffDocNo { get; set; }

    /// <summary>连带生成的下游单据类型，例如 pur_iqc。</summary>
    public string? RelatedDocType { get; set; }

    /// <summary>连带生成的下游单据号。PDA 用来打开并选中该单据。</summary>
    public string? RelatedDocNo { get; set; }

    public string? Message { get; set; }
    public T Data { get; init; } = default!;
    public IReadOnlyList<BcBarcodeDto> GeneratedBarcodes { get; init; } = [];
}

/// <summary>
/// PDA 启动引导核心参数快照。
/// </summary>
public sealed class PdaSystemParamsDto
{
    public bool DocAutoAudit { get; init; }
    public string InvFifoLevel { get; init; } = "none";
    public decimal StocktakeRecountThreshold { get; init; }
    public bool ScrapPdaRequireApproval { get; set; }
    public bool StocktakeBlindCount { get; set; }
}

/// <summary>
/// PDA 作业功能分组项。
/// </summary>
public sealed class PdaFeatureItemDto
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? DocType { get; init; }
    public string Route { get; init; } = string.Empty;
    public string? PermissionCode { get; init; }
    public bool Allowed { get; init; }
}

/// <summary>
/// PDA 作业功能分组。
/// </summary>
public sealed class PdaMenuGroupDto
{
    public string Code { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public IReadOnlyList<PdaFeatureItemDto> Items { get; init; } = [];
}

/// <summary>
/// PDA 启动引导信息响应（<c>GET /api/v1/pda/bootstrap</c>）。
/// </summary>
public sealed class PdaBootstrapDto
{
    public UserProfileDto User { get; init; } = default!;
    public IReadOnlyList<string> Permissions { get; init; } = [];
    public IReadOnlyList<MenuTreeNodeDto> Menus { get; init; } = [];
    public IReadOnlyList<PdaMenuGroupDto> FeatureGroups { get; init; } = [];
    public int MyTodoCount { get; init; }

    /// <summary>按单据类型统计的可作业数量，供 PDA 首页角标。只读，不改变过账口径。</summary>
    public Dictionary<string, int> TodoCounts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public TaskCountDto TaskCount { get; init; } = new();
    public PdaSystemParamsDto Params { get; init; } = new();
    public bool EnableMes { get; init; }
}

/// <summary>
/// 幂等请求状态查询响应（<c>GET /api/v1/pda/requests/{key}</c>，超时恢复专用）。
/// </summary>
public sealed class PdaRequestStatusDto
{
    public bool Found { get; init; }
    public string Status { get; init; } = "not_found";
    public string IdempotencyKey { get; init; } = string.Empty;
    public string? CommandType { get; init; }
    public string? PageCode { get; init; }
    public int? HttpStatusCode { get; init; }
    public DateTime? ExecutedAt { get; init; }
    public JsonElement? Result { get; init; }
    public string? Message { get; init; }
}

/// <summary>
/// PDA 上下文扫码解析与校验请求（<c>POST /api/v1/pda/scan</c>）。
/// </summary>
public sealed class PdaScanRequest
{
    public string Value { get; set; } = string.Empty;
    public string? ScanValue { get; set; }
    public string? DocType { get; set; }
    public string? TargetDocType { get; set; }
    public long? DocumentId { get; set; }
    public long? CurrentDocId { get; set; }
    public string? Scene { get; set; }
    public long? LineId { get; set; }
    public long? ExpectedMaterialId { get; set; }
    public string? ExpectedLotNo { get; set; }
    public string? SourceDocType { get; set; }
    public long? SourceDocId { get; set; }
    public long? WarehouseId { get; set; }
    public List<string>? AlreadyScannedContainers { get; set; }
    public List<string>? AlreadyScannedBarcodes { get; set; }

    public string GetEffectiveValue()
        => !string.IsNullOrWhiteSpace(Value) ? Value.Trim() : ScanValue?.Trim() ?? string.Empty;

    public string? GetEffectiveDocType()
        => !string.IsNullOrWhiteSpace(DocType)
            ? DocType.Trim()
            : string.IsNullOrWhiteSpace(TargetDocType) ? null : TargetDocType.Trim();

    public long? GetEffectiveDocumentId()
        => DocumentId is > 0
            ? DocumentId
            : CurrentDocId is > 0 ? CurrentDocId : null;
}

/// <summary>
/// PDA 扫码解析与业务校验结果（HTTP 200 返回，<see cref="Valid"/>=false 时携带明确失败原因）。
/// </summary>
public sealed class PdaScanCheckResultDto
{
    public bool Valid { get; init; }
    public string? ErrorCode { get; init; }
    public string? Reason { get; init; }
    public string? Guidance { get; init; }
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
    public PdaAvailableLotDto? Lot { get; set; }
    public long? MatchedLineId { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>PDA 在库可用批次 DTO（FEFO/FIFO 排序）。</summary>
public sealed class PdaAvailableLotDto
{
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public long WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = string.Empty;
    public string WarehouseName { get; init; } = string.Empty;
    public long LocationId { get; init; }
    public string LocationCode { get; init; } = string.Empty;
    public string LocationName { get; init; } = string.Empty;
    public string LotNo { get; init; } = string.Empty;
    public decimal OnHand { get; init; }
    public decimal Available { get; init; }
    public decimal ReservedForSourceQty { get; set; }
    public DateTime? ExpireDate { get; init; }
}

/// <summary>
/// PDA 待作业单据行摘要。
/// </summary>
public sealed class PdaTodoLineDto
{
    public long Id { get; init; }
    public long? SourceLineId { get; init; }
    public int Sort { get; init; }
    public long MaterialId { get; init; }
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string? ControlType { get; init; }
    public long? UomId { get; init; }
    public string? UomName { get; init; }
    public decimal Qty { get; init; }
    public decimal ExecutedQty { get; init; }
    public decimal RemainingQty { get; init; }
    public long? WarehouseId { get; init; }
    public string? WarehouseName { get; init; }
    public long? LocationId { get; init; }
    public string? LocationName { get; init; }
    public long? ToWarehouseId { get; init; }
    public string? ToWarehouseName { get; init; }
    public long? ToLocationId { get; init; }
    public string? ToLocationName { get; init; }
    public string? LotNo { get; init; }
    public decimal? BookQty { get; init; }
    public decimal? FirstCountQty { get; init; }
    public decimal? RecountQty { get; init; }
}

/// <summary>
/// PDA 待作业单据卡片 DTO（含可拉单来源与已审核待执行单据）。
/// </summary>
public sealed class PdaTodoDocDto
{
    public long Id { get; init; }
    public string DocNo { get; init; } = string.Empty;
    public string DocType { get; init; } = string.Empty;
    public string DocTypeName { get; init; } = string.Empty;
    public int DocStatus { get; init; }
    public int Progress { get; init; }
    public string TodoKind { get; init; } = "pending_execute";
    public string? SourcePage { get; init; }
    public long? PartnerId { get; init; }
    public string? PartnerName { get; init; }
    public long? WarehouseId { get; init; }
    public string? WarehouseName { get; init; }
    public long? ToWarehouseId { get; init; }
    public string? ToWarehouseName { get; init; }
    public string? SourceDocNo { get; init; }
    public long? DiffDocId { get; set; }
    public string? DiffDocNo { get; set; }
    public int? DiffDocStatus { get; set; }
    public string? Remark { get; init; }
    public decimal TotalQty { get; init; }
    public decimal RemainingQty { get; init; }
    public int LineCount { get; init; }
    public DateTime CreatedAt { get; init; }
    public IReadOnlyList<PdaTodoLineDto> Lines { get; init; } = [];
}

/// <summary>
/// PDA 聚合详情明细行 DTO（补充物料/单位/仓库/库位可读名称）。
/// </summary>
public sealed class PdaDocumentLineDetailDto
{
    public DocumentLine Line { get; init; } = new();
    public string MaterialCode { get; init; } = string.Empty;
    public string MaterialName { get; init; } = string.Empty;
    public string? MaterialSpec { get; init; }
    public string? ControlType { get; init; }
    public string? InspectMode { get; set; }
    public decimal RemainingQty { get; init; }
    public string? UomCode { get; init; }
    public string? UomName { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public string? LocationCode { get; init; }
    public string? LocationName { get; init; }
    public string? ToWarehouseCode { get; init; }
    public string? ToWarehouseName { get; init; }
    public string? ToLocationCode { get; init; }
    public string? ToLocationName { get; init; }
}

/// <summary>
/// PDA 单据详情聚合 DTO。
/// </summary>
public sealed class PdaDocumentDetailDto
{
    public DocumentAggregate Document { get; init; } = new();
    public string DocTypeName { get; init; } = string.Empty;
    public string? PartnerName { get; init; }
    public string? WarehouseName { get; init; }
    public string? ToWarehouseName { get; init; }
    public IReadOnlyList<PdaDocumentLineDetailDto> Lines { get; init; } = [];
}

/// <summary>
/// PDA 单据明细提交行请求。
/// </summary>
public sealed class PdaDocumentSubmitLineRequest
{
    public long? Id { get; set; }
    public int? Sort { get; set; }
    public long MaterialId { get; set; }
    public long? UomId { get; set; }
    public decimal Qty { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public long? ToWarehouseId { get; set; }
    public long? ToLocationId { get; set; }
    public string? LotNo { get; set; }
    public string? SourcePage { get; set; }
    public long? SourceId { get; set; }
    public long? SourceLineId { get; set; }
    public long? InTransitId { get; set; }
    public bool AutoGenerateUnitBarcodes { get; set; }
    public DateTime? ProduceDate { get; set; }
    public DateTime? ExpireDate { get; set; }
    public string? Remark { get; set; }
    public Dictionary<string, object?>? ExtraFields { get; set; }
}

/// <summary>
/// PDA 单据扫码条码提交行请求。
/// </summary>
public sealed class PdaDocumentSubmitBarcodeRequest
{
    public long? Id { get; set; }
    public long? LineId { get; set; }
    public int? LineSort { get; set; }
    public long? BarcodeId { get; set; }
    public string? BarcodeCode { get; set; }
    public long? ContainerId { get; set; }
    public string? ContainerCode { get; set; }
    public long? MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public long? WarehouseId { get; set; }
    public long? LocationId { get; set; }
    public string? Remark { get; set; }
}

/// <summary>
/// PDA 单据一次提交请求（<c>POST /api/v1/pda/documents/{docType}/submit</c>）。
/// </summary>
public sealed class PdaDocumentSubmitRequest
{
    public long? Id { get; set; }
    public int? ExpectedVersion { get; set; }
    public string? DocNo { get; set; }
    public bool NoSource { get; set; }
    public long? PartnerId { get; set; }
    public long? WarehouseId { get; set; }
    public long? ToWarehouseId { get; set; }
    public string? SourceDocNo { get; set; }
    public string? Remark { get; set; }
    public bool AutoAudit { get; set; }
    public bool SubmitAndExecute { get; set; }
    public bool AutoGenerateUnitBarcodes { get; set; }
    public string? BizDedupKey { get; set; }
    public Dictionary<string, object?>? ExtraFields { get; set; }
    public List<PdaDocumentSubmitLineRequest> Lines { get; set; } = [];
    public List<PdaDocumentSubmitBarcodeRequest> Barcodes { get; set; } = [];
}

/// <summary>
/// PDA 单据动作执行请求（<c>POST /api/v1/pda/documents/{docType}/{id}/actions/{actionCode}</c>）。
/// </summary>
public sealed class PdaDocumentActionRequest
{
    public string? BizDedupKey { get; set; }
    public int? ExpectedVersion { get; set; }
    public string? Opinion { get; set; }
    public string? Reason { get; set; }
    public long? LineId { get; set; }
    public decimal? Qty { get; set; }
    public long? AllowedStocktakeId { get; set; }
    public bool AllowFifoOverride { get; set; }
    public string? OverrideReason { get; set; }
    public long? AuthorizedByUserId { get; set; }
    public Dictionary<string, object?>? Payload { get; set; }
}

/// <summary>
/// PDA 盘点录入单行数量。
/// </summary>
public sealed class PdaStocktakeCountLineRequest
{
    public long LineId { get; set; }
    public decimal? FirstCountQty { get; set; }
    public decimal? RecountQty { get; set; }
    public string? DiffReason { get; set; }
    public string? Remark { get; set; }
}

/// <summary>
/// PDA 盘点录入并提交请求（<c>POST /api/v1/pda/stocktake/{planId}/count</c>）。
/// </summary>
public sealed class PdaStocktakeCountRequest
{
    public int? ExpectedVersion { get; set; }
    public bool Submit { get; set; }
    public string? DiffReason { get; set; }
    public string? Remark { get; set; }
    public List<PdaStocktakeCountLineRequest> Lines { get; set; } = [];
}

/// <summary>
/// PDA 盘点提交附加结果（携带自动生成的差异单 ID 与单号）。
/// </summary>
public sealed class PdaStocktakeCountResultDto
{
    public long? DiffDocId { get; init; }
    public string? DiffDocNo { get; init; }
}

/// <summary>
/// PDA 盘点差异单审核请求（<c>POST /api/v1/pda/stocktake/diffs/{diffId}/audit</c>）。
/// </summary>
public sealed class PdaAuditStocktakeDiffRequest
{
    public int? ExpectedVersion { get; set; }
    public string? DiffReason { get; set; }
    public List<PdaStocktakeDiffReasonLine>? Lines { get; set; }
}

/// <summary>
/// PDA 盘点差异单审核行级差异原因补录项。
/// </summary>
public sealed class PdaStocktakeDiffReasonLine
{
    public long LineId { get; set; }
    public string? DiffReason { get; set; }
}

/// <summary>PDA 仓库精简选项 DTO。</summary>
public sealed class PdaWarehouseOptionDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public bool LocationRequired { get; init; }
}

/// <summary>PDA 库位精简选项 DTO。</summary>
public sealed class PdaLocationOptionDto
{
    public long Id { get; init; }
    public long WarehouseId { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Zone { get; init; }
    public bool IsDefault { get; init; }
    public bool IsFrozen { get; init; }
}

/// <summary>PDA 物料精简选项 DTO。</summary>
public sealed class PdaMaterialOptionDto
{
    public long Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Spec { get; init; }
    public string ControlType { get; init; } = string.Empty;
    public string InspectMode { get; init; } = string.Empty;
    public long StockUomId { get; init; }
    public string? StockUomName { get; init; }
    public long? DefaultWarehouseId { get; init; }
    public long? DefaultLocationId { get; init; }
}

/// <summary>PDA 拣货行确认请求。</summary>
public sealed class PdaPickLineRequest
{
    public long LineId { get; set; }
    public decimal Qty { get; set; }
    public long? LocationId { get; set; }
    public string? LocationCode { get; set; }
    public long? MaterialId { get; set; }
    public long? BarcodeId { get; set; }
    public string? BarcodeCode { get; set; }
    public string? ScanValue { get; set; }
    public string? LotNo { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>PDA 拣货缺货上报请求。</summary>
public sealed class PdaPickShortageRequest
{
    public long LineId { get; set; }
    public decimal ShortQty { get; set; }
    public string Reason { get; set; } = string.Empty;
    public bool CreateTask { get; set; } = true;
    public long? TaskAssigneeId { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>PDA 复核打包提交请求。</summary>
public sealed class PdaPickPackRequest
{
    public string? PackageNo { get; set; }
    public string? Carrier { get; set; }
    public string? TrackingNo { get; set; }
    public decimal? WeightKg { get; set; }
    public int BoxCount { get; set; } = 1;
    public List<PackedItemDto>? PackedItems { get; set; }
    public string? Remark { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>PDA 上架推荐请求。</summary>
public sealed class PdaPutawayRecommendRequest
{
    public long WarehouseId { get; set; }
    public long MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal? Qty { get; set; }
    public long? ContainerTypeId { get; set; }
    public long? ExcludeLocationId { get; set; }
}

/// <summary>PDA 上架确认与覆盖留痕请求。</summary>
public sealed class PdaPutawayConfirmRequest
{
    public long WarehouseId { get; set; }
    public long MaterialId { get; set; }
    public string? LotNo { get; set; }
    public decimal Qty { get; set; }
    public long? FromLocationId { get; set; }
    public string? FromLocationCode { get; set; }
    public long? MatchedRuleId { get; set; }
    public long? RecommendedLocationId { get; set; }
    public string? RecommendedLocationCode { get; set; }
    public long? ActualLocationId { get; set; }
    public string? ActualLocationCode { get; set; }
    public string? OverrideReason { get; set; }
    public string? SourcePage { get; set; }
    public string? SourceNo { get; set; }
    public List<Admin.Server.Features.Inventory.Dtos.BarcodePostingSpec>? Barcodes { get; set; }
    public string? Remark { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>PDA 补货任务执行请求。</summary>
public sealed class PdaReplenishExecuteRequest
{
    public long? FromLocationId { get; set; }
    public string? FromLocationCode { get; set; }
    public long? ToLocationId { get; set; }
    public string? ToLocationCode { get; set; }
    public decimal? Qty { get; set; }
    public string? LotNo { get; set; }
    public List<Admin.Server.Features.Inventory.Dtos.BarcodePostingSpec>? Barcodes { get; set; }
    public string? Remark { get; set; }
    public string? BizDedupKey { get; set; }
}

/// <summary>PDA 来料检验多行提交与一键审核请求。</summary>
public sealed class PdaIqcInspectRequest
{
    public int? ExpectedVersion { get; set; }
    public string? Conclusion { get; set; }
    public string? DefectDesc { get; set; }
    public string? Remark { get; set; }
    public List<PdaIqcInspectLineRequest> Lines { get; set; } = [];
}

/// <summary>PDA 来料检验单明细行检验结果请求。</summary>
public sealed class PdaIqcInspectLineRequest
{
    public long LineId { get; set; }
    public decimal QualifiedQty { get; set; }
    public decimal UnqualifiedQty { get; set; }
    public string? DefectDesc { get; set; }
}

/// <summary>PDA 在库无码库存补码绑定请求（<c>POST /api/v1/pda/barcodes/bind-in-stock</c>）。</summary>
public sealed class PdaBindInStockBarcodeRequest
{
    public long MaterialId { get; set; }
    public long WarehouseId { get; set; }
    public long LocationId { get; set; }
    public string? LotNo { get; set; }
    public string Kind { get; set; } = "lot";
    public decimal TotalQty { get; set; }
    public decimal? PerPackQty { get; set; }
    public DateTime? ProduceDate { get; set; }
    public string? Remark { get; set; }
}
