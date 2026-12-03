using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Entities;

/// <summary>
/// MES 生产领/退/补料、倒扣与 WIP 在制权限常量（受 <see cref="System.Tenants.MesFeatureGuard"/> 租户开关裁剪）。
/// </summary>
public static class MesMaterialPermissions
{
    public const string IssueSelect = "mes:issue:select";
    public const string IssueCreate = "mes:issue:create";
    public const string IssueUpdate = "mes:issue:update";
    public const string IssueDelete = "mes:issue:delete";
    public const string IssueAudit = "mes:issue:audit";
    public const string IssueUnaudit = "mes:issue:unaudit";
    public const string IssueOverAuthorize = "mes:issue:over_authorize";

    public const string ReturnSelect = "mes:return:select";
    public const string ReturnCreate = "mes:return:create";
    public const string ReturnUpdate = "mes:return:update";
    public const string ReturnDelete = "mes:return:delete";
    public const string ReturnInspect = "mes:return:inspect";
    public const string ReturnAudit = "mes:return:audit";
    public const string ReturnUnaudit = "mes:return:unaudit";

    public const string BackflushSelect = "mes:backflush:select";
    public const string BackflushExecute = "mes:backflush:execute";

    public const string WipSelect = "mes:wip:select";
}

/// <summary>
/// 生产领/退/补料单据状态常量：0=草稿 / 2=已审核 / 3=已取消。
/// </summary>
public static class MesMaterialDocStatuses
{
    public const int Draft = 0;
    public const int Audited = 2;
    public const int Cancelled = 3;

    public static bool IsValid(int status) => status is Draft or Audited or Cancelled;
}

/// <summary>
/// 生产领料单类型常量：领料 / 补料。
/// </summary>
public static class MesProdIssueTypes
{
    public const string Issue = "issue";
    public const string Supplement = "supplement";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Issue,
        Supplement
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), Supplement, StringComparison.OrdinalIgnoreCase)
            ? Supplement
            : Issue;
}

/// <summary>
/// 倒扣料触发类型常量：工序报工 / 完工入库。
/// </summary>
public static class MesBackflushTriggerTypes
{
    public const string Report = "report";
    public const string Completion = "completion";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Report,
        Completion
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), Completion, StringComparison.OrdinalIgnoreCase)
            ? Completion
            : Report;
}

/// <summary>
/// 倒扣料负库存/不足处理策略常量。
/// </summary>
public static class MesBackflushPolicies
{
    public const string Block = "block";
    public const string ShortageToStocktake = "shortage_to_stocktake";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Block,
        ShortageToStocktake
    };

    public static string Normalize(string? value)
        => string.Equals(value?.Trim(), ShortageToStocktake, StringComparison.OrdinalIgnoreCase)
            ? ShortageToStocktake
            : Block;
}

/// <summary>
/// 倒扣料日志状态常量。
/// </summary>
public static class MesBackflushStatuses
{
    public const string Success = "success";
    public const string PartialShortage = "partial_shortage";
    public const string Reversed = "reversed";
}

/// <summary>
/// 在制 WIP 移动类型常量。
/// </summary>
public static class MesWipMoveTypes
{
    public const string Issue = "issue";
    public const string Supplement = "supplement";
    public const string Return = "return";
    public const string Backflush = "backflush";
    public const string Completion = "completion";
    public const string Scrap = "scrap";

    public const string IssueReversal = "issue_reversal";
    public const string ReturnReversal = "return_reversal";
    public const string BackflushReversal = "backflush_reversal";
    public const string CompletionReversal = "completion_reversal";
    public const string ScrapReversal = "scrap_reversal";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Issue,
        Supplement,
        Return,
        Backflush,
        Completion,
        Scrap,
        IssueReversal,
        ReturnReversal,
        BackflushReversal,
        CompletionReversal,
        ScrapReversal
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return All.FirstOrDefault(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed.ToLowerInvariant();
    }
}

/// <summary>
/// MES 领退补与倒扣单据流水号规则常量。
/// </summary>
public static class MesMaterialNumberRules
{
    public const string ProdIssue = "mes_prod_issue_no";
    public const string ProdSupplement = "mes_prod_supplement_no";
    public const string ProdReturn = "mes_prod_return_no";
    public const string Backflush = "mes_backflush_no";

    public const string DefaultIssuePattern = "MI-{yyyyMMdd}-{seq:4}";
    public const string DefaultSupplementPattern = "MS-{yyyyMMdd}-{seq:4}";
    public const string DefaultReturnPattern = "MR-{yyyyMMdd}-{seq:4}";
    public const string DefaultBackflushPattern = "BF-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// MES 投料与倒扣业务参数键常量。
/// </summary>
public static class MesMaterialParamKeys
{
    public const string BackflushNegativePolicy = "mes.backflush.negative_policy";
}

/// <summary>
/// 生产领料/补料单主表实体（<c>mes_prod_issue</c>，B4-01 / B4-02）。
/// </summary>
[SugarTable("mes_prod_issue")]
public class MesProdIssue : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "issue_no", Length = 64)]
    public string IssueNo { get; set; } = string.Empty;

    /// <summary>单据类型：issue=生产领料 / supplement=生产补料。</summary>
    [SugarColumn(ColumnName = "issue_type", Length = 16)]
    public string IssueType { get; set; } = MesProdIssueTypes.Issue;

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    /// <summary>发料仓库 ID。</summary>
    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    /// <summary>目标线边仓 ID（可空，关联 WIP 线边维度）。</summary>
    [SugarColumn(ColumnName = "line_side_warehouse_id", IsNullable = true)]
    public long? LineSideWarehouseId { get; set; }

    /// <summary>单据状态：0=草稿 / 2=已审核 / 3=已取消。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = MesMaterialDocStatuses.Draft;

    [SugarColumn(ColumnName = "is_over_issue")]
    public bool IsOverIssue { get; set; }

    [SugarColumn(ColumnName = "over_issue_authorized_by", IsNullable = true)]
    public long? OverIssueAuthorizedBy { get; set; }

    [SugarColumn(ColumnName = "over_issue_reason", Length = 500, IsNullable = true)]
    public string? OverIssueReason { get; set; }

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
/// 生产领料/补料单明细行实体（<c>mes_prod_issue_line</c>，B4-01）。
/// </summary>
[SugarTable("mes_prod_issue_line")]
public class MesProdIssueLine : EntityBase
{
    [SugarColumn(ColumnName = "issue_id")]
    public long IssueId { get; set; }

    [SugarColumn(ColumnName = "line_no")]
    public int LineNo { get; set; }

    [SugarColumn(ColumnName = "wo_material_id", IsNullable = true)]
    public long? WoMaterialId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "reservation_id", IsNullable = true)]
    public long? ReservationId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 生产退料单主表实体（<c>mes_prod_return</c>，B4-02）。
/// </summary>
[SugarTable("mes_prod_return")]
public class MesProdReturn : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "return_no", Length = 64)]
    public string ReturnNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    /// <summary>退入仓库 ID。</summary>
    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    /// <summary>原发料/在制关联线边仓 ID（可空）。</summary>
    [SugarColumn(ColumnName = "line_side_warehouse_id", IsNullable = true)]
    public long? LineSideWarehouseId { get; set; }

    /// <summary>是否需要退料检验。</summary>
    [SugarColumn(ColumnName = "need_inspect")]
    public bool NeedInspect { get; set; }

    /// <summary>退料检验是否通过（null=未检, true=合格, false=不合格）。</summary>
    [SugarColumn(ColumnName = "inspect_passed", IsNullable = true)]
    public bool? InspectPassed { get; set; }

    [SugarColumn(ColumnName = "inspected_by", IsNullable = true)]
    public long? InspectedBy { get; set; }

    [SugarColumn(ColumnName = "inspected_at", IsNullable = true)]
    public DateTime? InspectedAt { get; set; }

    [SugarColumn(ColumnName = "inspect_remark", Length = 500, IsNullable = true)]
    public string? InspectRemark { get; set; }

    /// <summary>单据状态：0=草稿 / 2=已审核 / 3=已取消。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; } = MesMaterialDocStatuses.Draft;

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
/// 生产退料单明细行实体（<c>mes_prod_return_line</c>，B4-02）。
/// </summary>
[SugarTable("mes_prod_return_line")]
public class MesProdReturnLine : EntityBase
{
    [SugarColumn(ColumnName = "return_id")]
    public long ReturnId { get; set; }

    [SugarColumn(ColumnName = "line_no")]
    public int LineNo { get; set; }

    [SugarColumn(ColumnName = "wo_material_id", IsNullable = true)]
    public long? WoMaterialId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 生产倒扣料追溯日志实体（<c>mes_backflush_log</c>，B4-03）。
/// </summary>
[SugarTable("mes_backflush_log")]
public class MesBackflushLog : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "backflush_no", Length = 64)]
    public string BackflushNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "operation_id", IsNullable = true)]
    public long? OperationId { get; set; }

    [SugarColumn(ColumnName = "report_id", IsNullable = true)]
    public long? ReportId { get; set; }

    /// <summary>触发来源：report=工序报工 / completion=完工入库。</summary>
    [SugarColumn(ColumnName = "trigger_type", Length = 16)]
    public string TriggerType { get; set; } = MesBackflushTriggerTypes.Report;

    [SugarColumn(ColumnName = "produced_qty", Length = 18, DecimalDigits = 6)]
    public decimal ProducedQty { get; set; }

    [SugarColumn(ColumnName = "wo_material_id", IsNullable = true)]
    public long? WoMaterialId { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "location_id")]
    public long LocationId { get; set; }

    [SugarColumn(ColumnName = "lot_no", Length = 64)]
    public string LotNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "expected_qty", Length = 18, DecimalDigits = 6)]
    public decimal ExpectedQty { get; set; }

    [SugarColumn(ColumnName = "deducted_qty", Length = 18, DecimalDigits = 6)]
    public decimal DeductedQty { get; set; }

    [SugarColumn(ColumnName = "shortage_qty", Length = 18, DecimalDigits = 6)]
    public decimal ShortageQty { get; set; }

    [SugarColumn(ColumnName = "posting_id", IsNullable = true)]
    public long? PostingId { get; set; }

    [SugarColumn(ColumnName = "variance_stocktake_plan_id", IsNullable = true)]
    public long? VarianceStocktakePlanId { get; set; }

    /// <summary>状态：success / partial_shortage / reversed。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesBackflushStatuses.Success;

    [SugarColumn(ColumnName = "is_reversed")]
    public bool IsReversed { get; set; }

    [SugarColumn(ColumnName = "reversal_of_id", IsNullable = true)]
    public long? ReversalOfId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 在制品（WIP）数量余额实体（<c>mes_wip_balance</c>，B4-04）：只记数量不记金额。
/// 恒等式：<c>WipQty = IssuedQty - ReturnedQty + BackflushQty - ConsumedByCompletionQty - ScrapQty</c>。
/// </summary>
[SugarTable("mes_wip_balance")]
public class MesWipBalance : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    /// <summary>线边仓 ID（未指定线边仓时规范为 0 以保证唯一索引生效）。</summary>
    [SugarColumn(ColumnName = "line_side_warehouse_id")]
    public long LineSideWarehouseId { get; set; }

    [SugarColumn(ColumnName = "issued_qty", Length = 18, DecimalDigits = 6)]
    public decimal IssuedQty { get; set; }

    [SugarColumn(ColumnName = "returned_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReturnedQty { get; set; }

    [SugarColumn(ColumnName = "backflush_qty", Length = 18, DecimalDigits = 6)]
    public decimal BackflushQty { get; set; }

    [SugarColumn(ColumnName = "consumed_by_completion_qty", Length = 18, DecimalDigits = 6)]
    public decimal ConsumedByCompletionQty { get; set; }

    [SugarColumn(ColumnName = "scrap_qty", Length = 18, DecimalDigits = 6)]
    public decimal ScrapQty { get; set; }

    [SugarColumn(ColumnName = "wip_qty", Length = 18, DecimalDigits = 6)]
    public decimal WipQty { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;
}

/// <summary>
/// 在制品（WIP）数量变更流水实体（<c>mes_wip_ledger</c>，B4-04）。只追加，严禁更新或删除。
/// </summary>
[SugarTable("mes_wip_ledger")]
public class MesWipLedger : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "wip_balance_id")]
    public long WipBalanceId { get; set; }

    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "operation_id", IsNullable = true)]
    public long? OperationId { get; set; }

    [SugarColumn(ColumnName = "step_seq", IsNullable = true)]
    public int? StepSeq { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "line_side_warehouse_id")]
    public long LineSideWarehouseId { get; set; }

    [SugarColumn(ColumnName = "move_type", Length = 32)]
    public string MoveType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty_delta", Length = 18, DecimalDigits = 6)]
    public decimal QtyDelta { get; set; }

    [SugarColumn(ColumnName = "wip_after", Length = 18, DecimalDigits = 6)]
    public decimal WipAfter { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64)]
    public string SourcePage { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "source_id")]
    public long SourceId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "posting_id", IsNullable = true)]
    public long? PostingId { get; set; }

    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    [SugarColumn(ColumnName = "occurred_at")]
    public DateTime OccurredAt { get; set; }

    [SugarColumn(ColumnName = "trace_id", Length = 64, IsNullable = true)]
    public string? TraceId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }
}
