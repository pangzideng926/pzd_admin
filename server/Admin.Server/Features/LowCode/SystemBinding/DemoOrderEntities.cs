using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 示例系统单据主表实体（<c>sys_demo_order</c>），用于验证绑定系统表与 <c>ext_*</c> 扩展列链路。
/// </summary>
[SugarTable("sys_demo_order")]
public class SysDemoOrder : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "order_no", Length = 64)]
    public string OrderNo { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "customer_name", Length = 120)]
    public string CustomerName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    /// <summary>单据状态：0=待确认，1=已确认，2=已审核，3=已关闭。</summary>
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; }

    /// <summary>乐观并发版本号。</summary>
    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }

    [SugarColumn(ColumnName = "confirmed_by", IsNullable = true)]
    public long? ConfirmedBy { get; set; }

    [SugarColumn(ColumnName = "confirmed_at", IsNullable = true)]
    public DateTime? ConfirmedAt { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }
}

/// <summary>
/// 示例系统单据明细表实体（<c>sys_demo_order_line</c>）。
/// </summary>
[SugarTable("sys_demo_order_line")]
public class SysDemoOrderLine : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "item_name", Length = 120)]
    public string ItemName { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 4)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "unit_price", Length = 18, DecimalDigits = 4)]
    public decimal UnitPrice { get; set; }

    [SugarColumn(ColumnName = "amount", Length = 18, DecimalDigits = 2)]
    public decimal Amount { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
