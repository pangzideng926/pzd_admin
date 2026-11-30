using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 计量单位实体（<c>md_uom</c>，Spec §9.2）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_uom")]
public class MdUom : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 32)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 64)]
    public string Name { get; set; } = string.Empty;

    /// <summary>小数位精度（0~6）。</summary>
    [SugarColumn(ColumnName = "precision")]
    public int Precision { get; set; } = 2;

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
/// 全局单位换算实体（<c>md_uom_conversion</c>，Spec §9.2）。
/// 语义：1 <see cref="FromUomId"/> = <see cref="Rate"/> * <see cref="ToUomId"/>。
/// 唯一索引：<c>(tenant_id, from_uom_id, to_uom_id)</c>（未软删）。
/// </summary>
[SugarTable("md_uom_conversion")]
public class MdUomConversion : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "from_uom_id")]
    public long FromUomId { get; set; }

    [SugarColumn(ColumnName = "to_uom_id")]
    public long ToUomId { get; set; }

    [SugarColumn(ColumnName = "rate", Length = 18, DecimalDigits = 6)]
    public decimal Rate { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
