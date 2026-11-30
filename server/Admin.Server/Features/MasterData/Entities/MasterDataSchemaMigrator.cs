using SqlSugar;

namespace Admin.Server.Features.MasterData.Entities;

/// <summary>
/// 基础数据物理表清单及幂等唯一索引迁移器（供 <c>DatabaseInitializer</c> 与测试初始化调用）。
/// </summary>
public static class MasterDataSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MdMaterialCategory),
        typeof(MdMaterial),
        typeof(MdMaterialUom),
        typeof(MdMaterialPartner),
        typeof(MdMaterialLocation),
        typeof(MdMaterialPackage),
        typeof(MdMaterialInspect),
        typeof(MdUom),
        typeof(MdUomConversion),
        typeof(MdWarehouse),
        typeof(MdZone),
        typeof(MdLocation),
        typeof(MdPartner),
        typeof(MdPartnerContact),
        typeof(MdPackageSpec),
        typeof(MdContainerType),
        typeof(MdOperation),
        typeof(MdRouting),
        typeof(MdRoutingStep),
        typeof(MdBom),
        typeof(MdBomLine),
        typeof(QmDefectCategory),
        typeof(QmDefect),
        typeof(QmInspectItem)
    ];

    private sealed record UniqueIndexSpec(string TableName, string IndexName, string[] Columns);

    private static readonly UniqueIndexSpec[] UniqueIndexes =
    [
        new("md_material_category", "uq_md_material_category_tenant_code", ["tenant_id", "code"]),
        new("md_material", "uq_md_material_tenant_code", ["tenant_id", "code"]),
        new("md_material_uom", "uq_md_material_uom_header_uom", ["tenant_id", "header_id", "uom_id"]),
        new("md_material_partner", "uq_md_material_partner_header_partner", ["tenant_id", "header_id", "partner_id"]),
        new("md_material_location", "uq_md_material_location_scene_prio", ["tenant_id", "header_id", "scene_code", "priority"]),
        new("md_material_package", "uq_md_material_package_header_spec", ["tenant_id", "header_id", "package_spec_id"]),
        new("md_material_inspect", "uq_md_material_inspect_header_item", ["tenant_id", "header_id", "inspect_item_id"]),
        new("md_uom", "uq_md_uom_tenant_code", ["tenant_id", "code"]),
        new("md_uom_conversion", "uq_md_uom_conversion_pair", ["tenant_id", "from_uom_id", "to_uom_id"]),
        new("md_warehouse", "uq_md_warehouse_tenant_code", ["tenant_id", "code"]),
        new("md_zone", "uq_md_zone_wh_code", ["tenant_id", "warehouse_id", "code"]),
        new("md_location", "uq_md_location_wh_code", ["tenant_id", "warehouse_id", "code"]),
        new("md_partner", "uq_md_partner_tenant_code", ["tenant_id", "code"]),
        new("md_package_spec", "uq_md_package_spec_tenant_code", ["tenant_id", "code"]),
        new("md_container_type", "uq_md_container_type_tenant_code", ["tenant_id", "code"]),
        new("md_operation", "uq_md_operation_tenant_code", ["tenant_id", "code"]),
        new("md_routing", "uq_md_routing_tenant_code", ["tenant_id", "code"]),
        new("md_routing_step", "uq_md_routing_step_header_seq", ["tenant_id", "header_id", "seq"]),
        new("md_bom", "uq_md_bom_parent_ver", ["tenant_id", "parent_material_id", "bom_version"]),
        new("qm_defect_category", "uq_qm_defect_category_tenant_code", ["tenant_id", "code"]),
        new("qm_defect", "uq_qm_defect_tenant_code", ["tenant_id", "code"]),
        new("qm_inspect_item", "uq_qm_inspect_item_tenant_code", ["tenant_id", "code"])
    ];

    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.CodeFirst.InitTables(AllEntityTypes);
        EnsureUniqueIndexes(db);
    }

    public static void EnsureUniqueIndexes(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var dbType = db.CurrentConnectionConfig.DbType;

        foreach (var spec in UniqueIndexes)
        {
            if (dbType is DbType.Sqlite or DbType.PostgreSQL)
            {
                var cols = string.Join(", ", spec.Columns.Select(c => $"\"{c}\""));
                db.Ado.ExecuteCommand(
                    $"CREATE UNIQUE INDEX IF NOT EXISTS \"{spec.IndexName}\" ON \"{spec.TableName}\" ({cols}) WHERE \"is_deleted\" = 0");
            }
            else if (!db.DbMaintenance.IsAnyIndex(spec.IndexName))
            {
                db.DbMaintenance.CreateIndex(spec.TableName, spec.Columns, spec.IndexName, isUnique: true);
            }
        }
    }
}
