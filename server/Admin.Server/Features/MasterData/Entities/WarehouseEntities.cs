using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 仓库实体（<c>md_warehouse</c>，Spec §9.3）。
/// 唯一索引：<c>(tenant_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_warehouse")]
public class MdWarehouse : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    /// <summary>仓库类型：normal / lineside / outsource / scrap / inspect。</summary>
    [SugarColumn(ColumnName = "type", Length = 32)]
    public string Type { get; set; } = WarehouseTypes.Normal;

    /// <summary>委外仓所属供应商 ID。</summary>
    [SugarColumn(ColumnName = "partner_id", IsNullable = true)]
    public long? PartnerId { get; set; }

    /// <summary>是否启用库位管理（false 时自动创建 DEFAULT 默认库位）。</summary>
    [SugarColumn(ColumnName = "location_required")]
    public bool LocationRequired { get; set; } = true;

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
/// 库区实体（<c>md_zone</c>）。
/// 唯一索引：<c>(tenant_id, warehouse_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_zone")]
public class MdZone : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_frozen")]
    public bool IsFrozen { get; set; }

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
/// 库位实体（<c>md_location</c>，Spec §9.3）。
/// 唯一索引：<c>(tenant_id, warehouse_id, code)</c>（未软删）。
/// </summary>
[SugarTable("md_location")]
public class MdLocation : EntityBase
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "warehouse_id")]
    public long WarehouseId { get; set; }

    [SugarColumn(ColumnName = "zone_id", IsNullable = true)]
    public long? ZoneId { get; set; }

    /// <summary>库区文本标识（兼容 Spec §9.3 Zone 字段）。</summary>
    [SugarColumn(ColumnName = "zone", Length = 64, IsNullable = true)]
    public string? Zone { get; set; }

    [SugarColumn(ColumnName = "code", Length = 64)]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name", Length = 120)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_default")]
    public bool IsDefault { get; set; }

    [SugarColumn(ColumnName = "is_frozen")]
    public bool IsFrozen { get; set; }

    [SugarColumn(ColumnName = "status")]
    public int Status { get; set; } = MasterDataStatus.Enabled;

    [SugarColumn(ColumnName = "remark", Length = 255, IsNullable = true)]
    public string? Remark { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}
