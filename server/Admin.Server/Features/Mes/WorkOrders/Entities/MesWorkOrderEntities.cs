using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.Mes.WorkOrders.Entities;

/// <summary>
/// MES 生产工单权限常量（受 <see cref="System.Tenants.MesFeatureGuard"/> 租户开关裁剪）。
/// </summary>
public static class MesWorkOrderPermissions
{
    public const string Select = "mes:work_order:select";
    public const string Create = "mes:work_order:create";
    public const string Update = "mes:work_order:update";
    public const string Delete = "mes:work_order:delete";
    public const string Release = "mes:work_order:release";
    public const string Close = "mes:work_order:close";
}

/// <summary>
/// 生产工单状态常量与规范化辅助。
/// </summary>
public static class MesWorkOrderStatuses
{
    public const string Draft = "Draft";
    public const string Released = "Released";
    public const string InProgress = "InProgress";
    public const string Paused = "Paused";
    public const string Completed = "Completed";
    public const string Closed = "Closed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Draft,
        Released,
        InProgress,
        Paused,
        Completed,
        Closed,
        Cancelled
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Draft;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }
}

/// <summary>
/// 工单工序执行状态常量。
/// </summary>
public static class MesWorkOrderOperationStatuses
{
    public const string Pending = "Pending";
    public const string Dispatched = "Dispatched";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    public const string Paused = "Paused";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Pending,
        Dispatched,
        InProgress,
        Completed,
        Paused
    };

    public static bool IsValid(string? value)
        => !string.IsNullOrWhiteSpace(value) && All.Contains(value.Trim());

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Pending;

        var trimmed = value.Trim();
        return All.FirstOrDefault(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }
}

/// <summary>
/// 生产工单编号规则常量。
/// </summary>
public static class MesWorkOrderNumberRules
{
    public const string WorkOrder = "mes_work_order_no";
    public const string DefaultPattern = "WO-{yyyyMMdd}-{seq:4}";
}

/// <summary>
/// 生产工单主表实体（<c>mes_work_order</c>，S3 B3-04）。
/// </summary>
[SugarTable("mes_work_order")]
public class MesWorkOrder : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "wo_no", Length = 64)]
    public string WoNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "plan_qty", Length = 18, DecimalDigits = 6)]
    public decimal PlanQty { get; set; }

    [SugarColumn(ColumnName = "completed_qty", Length = 18, DecimalDigits = 6)]
    public decimal CompletedQty { get; set; }

    [SugarColumn(ColumnName = "good_qty", Length = 18, DecimalDigits = 6)]
    public decimal GoodQty { get; set; }

    [SugarColumn(ColumnName = "ng_qty", Length = 18, DecimalDigits = 6)]
    public decimal NgQty { get; set; }

    [SugarColumn(ColumnName = "scrap_qty", Length = 18, DecimalDigits = 6)]
    public decimal ScrapQty { get; set; }

    [SugarColumn(ColumnName = "bom_id", IsNullable = true)]
    public long? BomId { get; set; }

    [SugarColumn(ColumnName = "bom_version", Length = 32, IsNullable = true)]
    public string? BomVersion { get; set; }

    [SugarColumn(ColumnName = "routing_id", IsNullable = true)]
    public long? RoutingId { get; set; }

    [SugarColumn(ColumnName = "routing_version", Length = 32, IsNullable = true)]
    public string? RoutingVersion { get; set; }

    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "line_side_warehouse_id", IsNullable = true)]
    public long? LineSideWarehouseId { get; set; }

    [SugarColumn(ColumnName = "source_page", Length = 64, IsNullable = true)]
    public string? SourcePage { get; set; }

    [SugarColumn(ColumnName = "source_id", IsNullable = true)]
    public long? SourceId { get; set; }

    [SugarColumn(ColumnName = "source_line_id", IsNullable = true)]
    public long? SourceLineId { get; set; }

    [SugarColumn(ColumnName = "source_no", Length = 64, IsNullable = true)]
    public string? SourceNo { get; set; }

    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; } = 50;

    [SugarColumn(ColumnName = "plan_start_date", IsNullable = true)]
    public DateTime? PlanStartDate { get; set; }

    [SugarColumn(ColumnName = "plan_end_date", IsNullable = true)]
    public DateTime? PlanEndDate { get; set; }

    [SugarColumn(ColumnName = "actual_start_at", IsNullable = true)]
    public DateTime? ActualStartAt { get; set; }

    [SugarColumn(ColumnName = "actual_end_at", IsNullable = true)]
    public DateTime? ActualEndAt { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesWorkOrderStatuses.Draft;

    [SugarColumn(ColumnName = "released_by", IsNullable = true)]
    public long? ReleasedBy { get; set; }

    [SugarColumn(ColumnName = "released_at", IsNullable = true)]
    public DateTime? ReleasedAt { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;
}

/// <summary>
/// 生产工单 BOM 快照子表实体（<c>mes_wo_material</c>，S3 B3-04）。
/// </summary>
[SugarTable("mes_wo_material")]
public class MesWorkOrderMaterial : EntityBase
{
    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "line_no")]
    public int LineNo { get; set; }

    [SugarColumn(ColumnName = "material_id")]
    public long MaterialId { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "unit_qty", Length = 18, DecimalDigits = 6)]
    public decimal UnitQty { get; set; }

    [SugarColumn(ColumnName = "scrap_rate", Length = 8, DecimalDigits = 4)]
    public decimal ScrapRate { get; set; }

    [SugarColumn(ColumnName = "required_qty", Length = 18, DecimalDigits = 6)]
    public decimal RequiredQty { get; set; }

    [SugarColumn(ColumnName = "issued_qty", Length = 18, DecimalDigits = 6)]
    public decimal IssuedQty { get; set; }

    [SugarColumn(ColumnName = "returned_qty", Length = 18, DecimalDigits = 6)]
    public decimal ReturnedQty { get; set; }

    [SugarColumn(ColumnName = "backflush_qty", Length = 18, DecimalDigits = 6)]
    public decimal BackflushQty { get; set; }

    /// <summary>发料方式：pick / backflush。</summary>
    [SugarColumn(ColumnName = "issue_mode", Length = 16)]
    public string IssueMode { get; set; } = "pick";

    [SugarColumn(ColumnName = "substitutes_json", ColumnDataType = "text", IsNullable = true)]
    public string? SubstitutesJson { get; set; }

    [SugarColumn(ColumnName = "snapshot_bom_line_id", IsNullable = true)]
    public long? SnapshotBomLineId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }
}

/// <summary>
/// 生产工单工序展开快照子表实体（<c>mes_wo_operation</c>，S3 B3-05）。
/// </summary>
[SugarTable("mes_wo_operation")]
public class MesWorkOrderOperation : EntityBase
{
    [SugarColumn(ColumnName = "work_order_id")]
    public long WorkOrderId { get; set; }

    [SugarColumn(ColumnName = "step_seq")]
    public int StepSeq { get; set; }

    [SugarColumn(ColumnName = "operation_id")]
    public long OperationId { get; set; }

    [SugarColumn(ColumnName = "operation_code", Length = 64)]
    public string OperationCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "operation_name", Length = 120)]
    public string OperationName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "work_center_id", IsNullable = true)]
    public long? WorkCenterId { get; set; }

    [SugarColumn(ColumnName = "need_report")]
    public bool NeedReport { get; set; }

    [SugarColumn(ColumnName = "need_qc")]
    public bool NeedQc { get; set; }

    /// <summary>工序检验点：none / first / patrol / final。</summary>
    [SugarColumn(ColumnName = "qc_checkpoint_type", Length = 16)]
    public string QcCheckpointType { get; set; } = "none";

    [SugarColumn(ColumnName = "predecessor_step_seq", IsNullable = true)]
    public int? PredecessorStepSeq { get; set; }

    [SugarColumn(ColumnName = "successor_step_seq", IsNullable = true)]
    public int? SuccessorStepSeq { get; set; }

    [SugarColumn(ColumnName = "setup_minutes", Length = 12, DecimalDigits = 2)]
    public decimal SetupMinutes { get; set; }

    [SugarColumn(ColumnName = "run_minutes", Length = 12, DecimalDigits = 2)]
    public decimal RunMinutes { get; set; }

    [SugarColumn(ColumnName = "plan_qty", Length = 18, DecimalDigits = 6)]
    public decimal PlanQty { get; set; }

    [SugarColumn(ColumnName = "in_qty", Length = 18, DecimalDigits = 6)]
    public decimal InQty { get; set; }

    [SugarColumn(ColumnName = "good_qty", Length = 18, DecimalDigits = 6)]
    public decimal GoodQty { get; set; }

    [SugarColumn(ColumnName = "ng_qty", Length = 18, DecimalDigits = 6)]
    public decimal NgQty { get; set; }

    [SugarColumn(ColumnName = "scrap_qty", Length = 18, DecimalDigits = 6)]
    public decimal ScrapQty { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = MesWorkOrderOperationStatuses.Pending;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }
}
