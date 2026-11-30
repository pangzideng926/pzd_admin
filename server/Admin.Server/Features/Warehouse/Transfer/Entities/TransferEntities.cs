using Admin.Server.Features.Documents.Entities;
using SqlSugar;

namespace Admin.Server.Features.Warehouse.Transfer.Entities;

// ==================== 1. 同仓移库单 (inv_move) ====================

[SugarTable(TransferTables.MoveHeader)]
public class WmsMoveHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "move_date", IsNullable = true)]
    public DateTime? MoveDate { get; set; }

    [SugarColumn(ColumnName = "move_reason", Length = 500, IsNullable = true)]
    public string? MoveReason { get; set; }
}

[SugarTable(TransferTables.MoveLine)]
public class WmsMoveLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

[SugarTable(TransferTables.MoveBarcode)]
public class WmsMoveBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

// ==================== 2. 仓间调拨单 (inv_transfer) ====================

[SugarTable(TransferTables.TransferHeader)]
public class WmsTransferHeader : WmsDocumentHeaderBase
{
    [SugarColumn(ColumnName = "transfer_date", IsNullable = true)]
    public DateTime? TransferDate { get; set; }

    [SugarColumn(ColumnName = "receiver_user_id", IsNullable = true)]
    public long? ReceiverUserId { get; set; }

    [SugarColumn(ColumnName = "receiver_role_id", IsNullable = true)]
    public long? ReceiverRoleId { get; set; }

    /// <summary>调拨业务状态：draft / in_transit / partial_in / completed。</summary>
    [SugarColumn(ColumnName = "transfer_status", Length = 32)]
    public string TransferStatus { get; set; } = TransferStatuses.Draft;

    [SugarColumn(ColumnName = "out_posting_id", IsNullable = true)]
    public long? OutPostingId { get; set; }

    [SugarColumn(ColumnName = "in_posting_id", IsNullable = true)]
    public long? InPostingId { get; set; }

    [SugarColumn(ColumnName = "short_reason", Length = 500, IsNullable = true)]
    public string? ShortReason { get; set; }
}

[SugarTable(TransferTables.TransferLine)]
public class WmsTransferLine : WmsDocumentLineBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "out_qty", Length = 18, DecimalDigits = 6)]
    public decimal OutQty { get; set; }

    [SugarColumn(ColumnName = "in_qty", Length = 18, DecimalDigits = 6)]
    public decimal InQty { get; set; }

    [SugarColumn(ColumnName = "short_reason", Length = 500, IsNullable = true)]
    public string? ShortReason { get; set; }
}

[SugarTable(TransferTables.TransferBarcode)]
public class WmsTransferBarcode : WmsDocumentBarcodeBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}
