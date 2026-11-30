namespace Admin.Server.Features.Warehouse.Transfer.Entities;

/// <summary>
/// 调拨移库单据类型编码（Spec §12.5）。
/// </summary>
public static class TransferDocTypes
{
    public const string Move = "inv_move";
    public const string Transfer = "inv_transfer";

    public static readonly IReadOnlyList<string> All =
    [
        Move,
        Transfer
    ];
}

/// <summary>
/// 调拨移库物理表名常量（2 × 3 = 6 张表）。
/// </summary>
public static class TransferTables
{
    public const string MoveHeader = "wms_move_header";
    public const string MoveLine = "wms_move_line";
    public const string MoveBarcode = "wms_move_barcode";

    public const string TransferHeader = "wms_transfer_header";
    public const string TransferLine = "wms_transfer_line";
    public const string TransferBarcode = "wms_transfer_barcode";
}

/// <summary>
/// 调拨移库单据默认编号规则编码与模板。
/// </summary>
public static class TransferNumberRules
{
    public const string Move = "inv_move_no";
    public const string Transfer = "inv_transfer_no";

    public const string DefaultMovePattern = "MOV-{yyyyMMdd}-{seq:4}";
    public const string DefaultTransferPattern = "TRF-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 调拨移库领域独立权限码。
/// </summary>
public static class TransferPermissions
{
    public const string TransferConfirmIn = "lc:inv_transfer:action:confirm_in";
}

/// <summary>
/// 调拨移库协作任务类型常量。
/// </summary>
public static class TransferTaskTypes
{
    public const string TransferIn = "transfer_in";
    public const string TransferShortHandle = "transfer_short_handle";
}

/// <summary>
/// 仓间调拨业务状态常量（<c>wms_transfer_header.transfer_status</c>）。
/// </summary>
public static class TransferStatuses
{
    public const string Draft = "draft";
    public const string InTransit = "in_transit";
    public const string PartialIn = "partial_in";
    public const string Completed = "completed";
}

/// <summary>
/// 调拨移库领域门禁编码。
/// </summary>
public static class TransferGateCodes
{
    public const string MoveDiffLocation = "gate.move_diff_location";
    public const string TrfReceiverConfirm = "gate.trf_receiver_confirm";
    public const string TrfUnauditGuard = "gate.trf_unaudit_guard";
}

/// <summary>
/// 调拨移库领域扩展点编码。
/// </summary>
public static class TransferExtensionCodes
{
    public const string TransferLifecycle = "ext.trf_transfer_lifecycle";
}

/// <summary>
/// 调拨移库领域使用的参数中心键。
/// </summary>
public static class TransferParamKeys
{
    public const string DocAutoAudit = "doc.auto_audit";
}
