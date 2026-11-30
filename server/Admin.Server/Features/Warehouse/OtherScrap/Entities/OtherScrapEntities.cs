using Admin.Server.Features.Documents.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.OtherScrap.Entities;

// ==================== 1. 其他入库申请单 (oth_in_apply) ====================

[SugarTable(OtherScrapTables.OthInApplyHeader)]
public class WmsOthInApplyHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "apply_date", IsNullable = true)]
    public DateTime? ApplyDate { get; set; }

    [SugarColumn(ColumnName = "biz_reason", Length = 500, IsNullable = true)]
    public string? BizReason { get; set; }

    [SugarColumn(ColumnName = "dept_id", IsNullable = true)]
    public long? DeptId { get; set; }

    /// <summary>标记申请单是否因全部行执行完成而自动关闭（反审核/反执行冲回时精确恢复为 Audited）。</summary>
    [SugarColumn(ColumnName = "auto_closed")]
    public bool AutoClosed { get; set; }
}

[SugarTable(OtherScrapTables.OthInApplyLine)]
public class WmsOthInApplyLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

[SugarTable(OtherScrapTables.OthInApplyBarcode)]
public class WmsOthInApplyBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 2. 其他入库单 (oth_in) ====================

[SugarTable(OtherScrapTables.OthInHeader)]
public class WmsOthInHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "biz_date", IsNullable = true)]
    public DateTime? BizDate { get; set; }

    [SugarColumn(ColumnName = "biz_reason", Length = 500, IsNullable = true)]
    public string? BizReason { get; set; }

    [SugarColumn(ColumnName = "dept_id", IsNullable = true)]
    public long? DeptId { get; set; }
}

[SugarTable(OtherScrapTables.OthInLine)]
public class WmsOthInLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    /// <summary>标记是否已向来源申请单行回写执行数量，防止重复回写。</summary>
    [SugarColumn(ColumnName = "chain_written_back")]
    public bool ChainWrittenBack { get; set; }
}

[SugarTable(OtherScrapTables.OthInBarcode)]
public class WmsOthInBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 3. 其他出库申请单 (oth_out_apply) ====================

[SugarTable(OtherScrapTables.OthOutApplyHeader)]
public class WmsOthOutApplyHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "apply_date", IsNullable = true)]
    public DateTime? ApplyDate { get; set; }

    [SugarColumn(ColumnName = "biz_reason", Length = 500, IsNullable = true)]
    public string? BizReason { get; set; }

    [SugarColumn(ColumnName = "dept_id", IsNullable = true)]
    public long? DeptId { get; set; }

    /// <summary>标记申请单是否因全部行执行完成而自动关闭（反审核/反执行冲回时精确恢复为 Audited）。</summary>
    [SugarColumn(ColumnName = "auto_closed")]
    public bool AutoClosed { get; set; }
}

[SugarTable(OtherScrapTables.OthOutApplyLine)]
public class WmsOthOutApplyLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

[SugarTable(OtherScrapTables.OthOutApplyBarcode)]
public class WmsOthOutApplyBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 4. 其他出库单 (oth_out) ====================

[SugarTable(OtherScrapTables.OthOutHeader)]
public class WmsOthOutHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "biz_date", IsNullable = true)]
    public DateTime? BizDate { get; set; }

    [SugarColumn(ColumnName = "biz_reason", Length = 500, IsNullable = true)]
    public string? BizReason { get; set; }

    [SugarColumn(ColumnName = "dept_id", IsNullable = true)]
    public long? DeptId { get; set; }
}

[SugarTable(OtherScrapTables.OthOutLine)]
public class WmsOthOutLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    /// <summary>标记是否已向来源申请单行回写执行数量，防止重复回写。</summary>
    [SugarColumn(ColumnName = "chain_written_back")]
    public bool ChainWrittenBack { get; set; }
}

[SugarTable(OtherScrapTables.OthOutBarcode)]
public class WmsOthOutBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 5. 报废单 (inv_scrap) ====================

[SugarTable(OtherScrapTables.ScrapHeader)]
public class WmsScrapHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "scrap_date", IsNullable = true)]
    public DateTime? ScrapDate { get; set; }

    [SugarColumn(ColumnName = "scrap_type", Length = 32, IsNullable = true)]
    public string? ScrapType { get; set; }

    [SugarColumn(ColumnName = "scrap_reason", Length = 500, IsNullable = true)]
    public string? ScrapReason { get; set; }

    [SugarColumn(ColumnName = "dept_id", IsNullable = true)]
    public long? DeptId { get; set; }

    [SugarColumn(ColumnName = "disposal_mode", Length = 32, IsNullable = true)]
    public string? DisposalMode { get; set; } = ScrapDisposalModes.ScrapOut;

    [SugarColumn(ColumnName = "lock_posting_id", IsNullable = true)]
    public long? LockPostingId { get; set; }
}

[SugarTable(OtherScrapTables.ScrapLine)]
public class WmsScrapLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "scrap_reason", Length = 500, IsNullable = true)]
    public string? ScrapReason { get; set; }
}

[SugarTable(OtherScrapTables.ScrapBarcode)]
public class WmsScrapBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
