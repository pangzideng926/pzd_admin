using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 工序实体（<c>md_operation</c>，Spec §9.6）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_operation")]
public class MdOperation : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_outsource")]
    public bool IsOutsource { get; set; }

    [SugarColumn(ColumnName = "is_inspect")]
    public bool IsInspect { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 工艺路线主表（<c>md_routing</c>，Spec §9.6）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_routing")]
public class MdRouting : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 工艺路线工序明细（<c>md_routing_step</c>，Spec §9.6）。
/// 唯一索引：<c>(tenant_id, header_id, seq)</c>（未软删）。
/// </summary>
[SugarTable("md_routing_step")]
public class MdRoutingStep : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "seq")]
    public int Seq { get; set; }

    [SugarColumn(ColumnName = "operation_id")]
    public long OperationId { get; set; }

    [SugarColumn(ColumnName = "is_report")]
    public bool IsReport { get; set; }

    [SugarColumn(ColumnName = "is_inspect")]
    public bool IsInspect { get; set; }

    [SugarColumn(ColumnName = "std_minutes", Length = 12, DecimalDigits = 2)]
    public decimal StdMinutes { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料清单主表（<c>md_bom</c>，Spec §9.6）。
/// 同一父件同一租户下只能有一个启用（<see cref="Status"/> = 1）版本。
/// 唯一索引：<c>(tenant_id, parent_material_id, bom_version)</c>（未软删）。
/// </summary>
[SugarTable("md_bom")]
public class MdBom : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "parent_material_id")]
    public long ParentMaterialId { get; set; }

    [SugarColumn(ColumnName = "bom_version", Length = 32)]
    public string BomVersion { get; set; } = "V1.0";

    [SugarColumn(ColumnName = "effective_date")]
    public DateTime EffectiveDate { get; set; } = DateTime.UtcNow.Date;

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 500, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料清单子件明细（<c>md_bom_line</c>，Spec §9.6）。
/// </summary>
[SugarTable("md_bom_line")]
public class MdBomLine : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "child_material_id")]
    public long ChildMaterialId { get; set; }

    [SugarColumn(ColumnName = "qty", Length = 18, DecimalDigits = 6)]
    public decimal Qty { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "scrap_rate", Length = 8, DecimalDigits = 4)]
    public decimal ScrapRate { get; set; }

    /// <summary>发料方式：pick(领料) / backflush(倒扣)。</summary>
    [SugarColumn(ColumnName = "issue_mode", Length = 16)]
    public string IssueMode { get; set; } = BomIssueModes.Pick;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
