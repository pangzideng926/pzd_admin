using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 包装规格实体（<c>md_package_spec</c>，Spec §9.5）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_package_spec")]
public class MdPackageSpec : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>关联物料 ID（为空表示通用包装规格）。</summary>
    [SugarColumn(ColumnName = "material_id", IsNullable = true)]
    public long? MaterialId { get; set; }

    [SugarColumn(ColumnName = "qty_per_pack", Length = 18, DecimalDigits = 4)]
    public decimal QtyPerPack { get; set; } = 1m;

    [SugarColumn(ColumnName = "uom_id")]
    public long UomId { get; set; }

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
/// 容器类型实体（<c>md_container_type</c>，Spec §9.5）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_container_type")]
public class MdContainerType : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>容器类型：pallet(托盘) / tote(周转箱) / carton(纸箱) / other(其他)。</summary>
    [SugarColumn(ColumnName = "kind", Length = 32)]
    public string Kind { get; set; } = ContainerKinds.Pallet;

    /// <summary>容量计算方式：barcode_count(按条码个数) / qty(按数量)。</summary>
    [SugarColumn(ColumnName = "capacity_mode", Length = 32)]
    public string CapacityMode { get; set; } = ContainerCapacityModes.BarcodeCount;

    [SugarColumn(ColumnName = "capacity", Length = 18, DecimalDigits = 4)]
    public decimal Capacity { get; set; } = 1m;

    [SugarColumn(ColumnName = "allow_nested")]
    public bool AllowNested { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
