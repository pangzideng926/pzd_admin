using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 物料分类实体（<c>md_material_category</c>，树形结构，Spec §9.2）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_material_category")]
public class MdMaterialCategory : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "parent_id")]
    public long ParentId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "tree_path", Length = 500)]
    public string TreePath { get; set; } = "/";

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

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
/// 物料主数据实体（<c>md_material</c>，Spec §9.2）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_material")]
public class MdMaterial : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 200)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "spec", Length = 200, IsNullable = true)]
    public string? Spec { get; set; }

    [SugarColumn(ColumnName = "model", Length = 120, IsNullable = true)]
    public string? Model { get; set; }

    [SugarColumn(ColumnName = "drawing_no", Length = 120, IsNullable = true)]
    public string? DrawingNo { get; set; }

    [SugarColumn(ColumnName = "category_id", IsNullable = true)]
    public long? CategoryId { get; set; }

    /// <summary>来源：self_made / purchase / outsource。</summary>
    [SugarColumn(ColumnName = "source", Length = 32)]
    public string Source { get; set; } = MaterialSources.Purchase;

    /// <summary>管控类型：unit(单品) / item(品号) / lot(批号)。</summary>
    [SugarColumn(ColumnName = "control_type", Length = 16)]
    public string ControlType { get; set; } = MaterialControlTypes.Lot;

    [SugarColumn(ColumnName = "stock_uom_id")]
    public long StockUomId { get; set; }

    [SugarColumn(ColumnName = "purchase_uom_id", IsNullable = true)]
    public long? PurchaseUomId { get; set; }

    [SugarColumn(ColumnName = "sales_uom_id", IsNullable = true)]
    public long? SalesUomId { get; set; }

    [SugarColumn(ColumnName = "shelf_life_days", IsNullable = true)]
    public int? ShelfLifeDays { get; set; }

    [SugarColumn(ColumnName = "safety_stock", Length = 18, DecimalDigits = 4)]
    public decimal SafetyStock { get; set; }

    [SugarColumn(ColumnName = "default_warehouse_id", IsNullable = true)]
    public long? DefaultWarehouseId { get; set; }

    [SugarColumn(ColumnName = "default_location_id", IsNullable = true)]
    public long? DefaultLocationId { get; set; }

    /// <summary>来料检验方式：exempt(免检) / required(需检) / strict(严控)。</summary>
    [SugarColumn(ColumnName = "inspect_mode", Length = 16)]
    public string InspectMode { get; set; } = MaterialInspectModes.Exempt;

    [SugarColumn(ColumnName = "is_backflush")]
    public bool IsBackflush { get; set; }

    [SugarColumn(ColumnName = "default_package_spec_id", IsNullable = true)]
    public long? DefaultPackageSpecId { get; set; }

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
/// 物料单位换算明细（<c>md_material_uom</c>，Spec §9.2）。
/// 语义：1 <see cref="UomId"/> = <see cref="Rate"/> 个物料库存单位（优先于全局换算）。
/// 唯一索引：<c>(tenant_id, header_id, uom_id)</c>（未软删）。
/// </summary>
[SugarTable("md_material_uom")]
public class MdMaterialUom : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

    [SugarColumn(ColumnName = "rate", Length = 18, DecimalDigits = 6)]
    public decimal Rate { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料往来料号明细（<c>md_material_partner</c>，Spec §9.2）。
/// 唯一索引：<c>(tenant_id, header_id, partner_id)</c>（未软删）。
/// </summary>
[SugarTable("md_material_partner")]
public class MdMaterialPartner : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "partner_id")]
    public long PartnerId { get; set; }

    [SugarColumn(ColumnName = "partner_material_code", Length = 64)]
    public string PartnerMaterialCode { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "partner_material_name", Length = 200, IsNullable = true)]
    public string? PartnerMaterialName { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料场景默认仓位明细（<c>md_material_location</c>，Spec §9.2 &amp; §9.3）。
/// 唯一索引：<c>(tenant_id, header_id, scene_code, priority)</c>（未软删）。
/// </summary>
[SugarTable("md_material_location")]
public class MdMaterialLocation : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    /// <summary>场景：inbound / issue / return / transfer_out / transfer_in / scrap / backflush。</summary>
    [SugarColumn(ColumnName = "scene_code", Length = 32)]
    public string SceneCode { get; set; } = MaterialLocationScenes.Inbound;

    /// <summary>优先级 1~5（数值越小越优先）。</summary>
    [SugarColumn(ColumnName = "priority")]
    public int Priority { get; set; } = 1;

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "zone_id", IsNullable = true)]
    public long? ZoneId { get; set; }

    [SugarColumn(ColumnName = "location_id", IsNullable = true)]
    public long? LocationId { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料适用包装规格明细（<c>md_material_package</c>，Spec §9.2）。
/// 唯一索引：<c>(tenant_id, header_id, package_spec_id)</c>（未软删）。
/// </summary>
[SugarTable("md_material_package")]
public class MdMaterialPackage : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "package_spec_id")]
    public long PackageSpecId { get; set; }

    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 物料检验配置明细（<c>md_material_inspect</c>，Spec §9.2）。
/// 唯一索引：<c>(tenant_id, header_id, inspect_item_id)</c>（未软删）。
/// </summary>
[SugarTable("md_material_inspect")]
public class MdMaterialInspect : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }

    [SugarColumn(ColumnName = "inspect_item_id")]
    public long InspectItemId { get; set; }

    /// <summary>抽样方式：fixed(固定数量) / percent(百分比)。</summary>
    [SugarColumn(ColumnName = "sampling_mode", Length = 16)]
    public string SamplingMode { get; set; } = MaterialSamplingModes.Fixed;

    [SugarColumn(ColumnName = "sampling_value", Length = 18, DecimalDigits = 4)]
    public decimal SamplingValue { get; set; } = 1m;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
