using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Mes.Completion.Entities;

/// <summary>
/// MES 完工入库、生产谱系追溯与召回权限常量（受 <see cref="System.Tenants.MesFeatureGuard"/> 租户开关裁剪）。
/// </summary>
public static class MesCompletionPermissions
{
    public const string CompletionSelect = "mes:completion:select";
    public const string CompletionCreate = "mes:completion:create";
    public const string CompletionUpdate = "mes:completion:update";
    public const string CompletionDelete = "mes:completion:delete";
    public const string CompletionAudit = "mes:completion:audit";
    public const string CompletionUnaudit = "mes:completion:unaudit";
    public const string CompletionOverAuthorize = "mes:completion:over_authorize";

    public const string GenealogySelect = "mes:genealogy:select";
    public const string GenealogyExport = "mes:genealogy:export";
    public const string GenealogyFreeze = "mes:genealogy:freeze";
}

/// <summary>
/// 完工入库单单据状态常量：0=草稿 / 2=已审核过账 / 3=已取消。
/// </summary>
public static class MesCompletionDocStatuses
{
    public const int Draft = 0;
    public const int Audited = 2;
    public const int Cancelled = 3;

    public static bool IsValid(int status) => status is Draft or Audited or Cancelled;
}

/// <summary>
/// 完工入库单与自动批次流水号规则常量。
/// </summary>
public static class MesCompletionNumberRules
{
    public const string CompletionReceipt = "mes_completion_receipt_no";
    public const string CompletionLot = "mes_completion_lot_no";

    public const string DefaultReceiptPattern = "CR-{yyyyMMdd}-{seq:4}";
    public const string DefaultLotPattern = "CLOT-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 生产谱系消耗类型常量：领料 / 倒扣。
/// </summary>
public static class MesGenealogyConsumptionTypes
{
    public const string Issue = "issue";
    public const string Backflush = "backflush";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Issue,
        Backflush
    };

    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), Backflush, StringComparison.OrdinalIgnoreCase)
            ? Backflush
            : Issue;
}

/// <summary>
/// 生产完工入库单实体（<c>mes_completion_receipt</c>，S7 B7-01）。
/// </summary>
[SugarTable("mes_completion_receipt")]
public class MesCompletionReceipt : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "receipt_no", Length = 64)]
    public string ReceiptNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "produce_date", IsNullable = true)]
    public DateTime? ProduceDate { get; set; }

    [SugarColumn(ColumnName = "expire_date", IsNullable = true)]
    public DateTime? ExpireDate { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "auto_generate_barcodes")]
    public bool AutoGenerateBarcodes { get; set; }

    [SugarColumn(ColumnName = "generated_barcodes_json", ColumnDataType = "text", IsNullable = true)]
    public string? GeneratedBarcodesJson { get; set; }

    [SugarColumn(ColumnName = "is_over_produce")]
    public bool IsOverProduce { get; set; }

    [SugarColumn(ColumnName = "over_produce_authorized_by", IsNullable = true)]
    public long? OverProduceAuthorizedBy { get; set; }

    [SugarColumn(ColumnName = "over_produce_reason", Length = 500, IsNullable = true)]
    public string? OverProduceReason { get; set; }

    [SugarColumn(ColumnName = "fqc_inspection_id", IsNullable = true)]
    public long? FqcInspectionId { get; set; }

    [SugarColumn(ColumnName = "fqc_conclusion", Length = 32, IsNullable = true)]
    public string? FqcConclusion { get; set; }

    [SugarColumn(ColumnName = "backflush_triggered")]
    public bool BackflushTriggered { get; set; }

    /// <summary>单据状态：0=草稿 / 2=已审核过账 / 3=已取消。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = MesCompletionDocStatuses.Draft;

    [SugarColumn(ColumnName = "posting_id", IsNullable = true)]
    public long? PostingId { get; set; }

    [SugarColumn(ColumnName = "reversed_posting_id", IsNullable = true)]
    public long? ReversedPostingId { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;
}

/// <summary>
/// 生产谱系追溯实体（<c>mes_genealogy</c>，S7 B7-02）：串联成品批次/条码 ↔ 工单 ↔ 子件领料/倒扣批次/条码。
/// </summary>
[SugarTable("mes_genealogy")]
public class MesGenealogy : EntityBase
{
    [SugarColumn(ColumnName = "completion_receipt_id")]
    public long CompletionReceiptId { get; set; }

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "parent_material_id")]
    public long ParentMaterialId { get; set; }

    [SugarColumn(ColumnName = "parent_lot_no", Length = 64)]
    public string ParentLotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "parent_barcode_code", Length = 64, IsNullable = true)]
    public string? ParentBarcodeCode { get; set; }

    [SugarColumn(ColumnName = "parent_qty", Length = 18, DecimalDigits = 6)]
    public decimal ParentQty { get; set; }

    [SugarColumn(ColumnName = "child_material_id")]
    public long ChildMaterialId { get; set; }

    [SugarColumn(ColumnName = "child_lot_no", Length = 64)]
    public string ChildLotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "child_barcode_code", Length = 64, IsNullable = true)]
    public string? ChildBarcodeCode { get; set; }

    [SugarColumn(ColumnName = "child_qty", Length = 18, DecimalDigits = 6)]
    public decimal ChildQty { get; set; }

    /// <summary>消耗来源类型：issue=生产领/补料 / backflush=倒扣料。</summary>
    [SugarColumn(ColumnName = "consumption_type", Length = 16)]
    public string ConsumptionType { get; set; } = MesGenealogyConsumptionTypes.Issue;

    [SugarColumn(ColumnName = "consumption_doc_no", Length = 64, IsNullable = true)]
    public string? ConsumptionDocNo { get; set; }

    [SugarColumn(ColumnName = "is_reversed")]
    public bool IsReversed { get; set; }

    [SugarColumn(ColumnName = "linked_at")]
    public DateTime LinkedAt { get; set; }
}
