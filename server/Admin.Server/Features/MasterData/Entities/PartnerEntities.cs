using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 往来单位实体（<c>md_partner</c>，Spec §9.4）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_partner")]
public class MdPartner : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 200)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "short_name", Length = 100, IsNullable = true)]
    public string? ShortName { get; set; }

    [SugarColumn(ColumnName = "is_supplier")]
    public bool IsSupplier { get; set; }

    [SugarColumn(ColumnName = "is_customer")]
    public bool IsCustomer { get; set; }

    [SugarColumn(ColumnName = "contact_name", Length = 64, IsNullable = true)]
    public string? ContactName { get; set; }

    [SugarColumn(ColumnName = "phone", Length = 32, IsNullable = true)]
    public string? Phone { get; set; }

    [SugarColumn(ColumnName = "address", Length = 255, IsNullable = true)]
    public string? Address { get; set; }

    [SugarColumn(ColumnName = "tax_no", Length = 64, IsNullable = true)]
    public string? TaxNo { get; set; }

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
/// 往来单位联系人明细（<c>md_partner_contact</c>，Spec §9.4）。
/// </summary>
[SugarTable("md_partner_contact")]
public class MdPartnerContact : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "name", Length = 64)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "title", Length = 64, IsNullable = true)]
    public string? Title { get; set; }

    [SugarColumn(ColumnName = "phone", Length = 32, IsNullable = true)]
    public string? Phone { get; set; }

    [SugarColumn(ColumnName = "email", Length = 120, IsNullable = true)]
    public string? Email { get; set; }

    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
