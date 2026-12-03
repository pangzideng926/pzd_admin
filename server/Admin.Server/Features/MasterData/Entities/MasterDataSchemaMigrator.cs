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

    /// <summary>S3 扩展物理表清单（保留 <see cref="AllEntityTypes"/> 24 张一期基础表不变）。</summary>
    public static readonly Type[] ExtendedEntityTypes =
    [
        typeof(MdBomSubstitute)
    ];

    private sealed record UniqueIndexSpec(string TableName, string IndexName, string[] Columns, string? ExtraWhere = null);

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
        new("md_routing", "uq_md_routing_material_ver", ["tenant_id", "material_id", "routing_version"], "\"material_id\" IS NOT NULL"),
        new("md_routing_step", "uq_md_routing_step_header_seq", ["tenant_id", "header_id", "seq"]),
        new("md_bom", "uq_md_bom_parent_ver", ["tenant_id", "parent_material_id", "bom_version"]),
        new("md_bom_substitute", "uq_md_bom_substitute_line_mat", ["tenant_id", "bom_line_id", "substitute_material_id"]),
        new("qm_defect_category", "uq_qm_defect_category_tenant_code", ["tenant_id", "code"]),
        new("qm_defect", "uq_qm_defect_tenant_code", ["tenant_id", "code"]),
        new("qm_inspect_item", "uq_qm_inspect_item_tenant_code", ["tenant_id", "code"])
    ];

    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        EnsureLegacyColumnsBeforeInitTables(db);
        db.CodeFirst.InitTables(AllEntityTypes);
        db.CodeFirst.InitTables(ExtendedEntityTypes);
        BackfillLegacyNullDefaults(db);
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
                var whereClause = string.IsNullOrWhiteSpace(spec.ExtraWhere)
                    ? "\"is_deleted\" = 0"
                    : $"\"is_deleted\" = 0 AND {spec.ExtraWhere}";
                db.Ado.ExecuteCommand(
                    $"CREATE UNIQUE INDEX IF NOT EXISTS \"{spec.IndexName}\" ON \"{spec.TableName}\" ({cols}) WHERE {whereClause}");
            }
            else if (string.IsNullOrWhiteSpace(spec.ExtraWhere) && !db.DbMaintenance.IsAnyIndex(spec.IndexName))
            {
                db.DbMaintenance.CreateIndex(spec.TableName, spec.Columns, spec.IndexName, isUnique: true);
            }
        }
    }

    private static void EnsureLegacyColumnsBeforeInitTables(ISqlSugarClient db)
    {
        // md_bom 升级列
        EnsureColumnIfTableExists(db, "md_bom", "doc_status",
            "ALTER TABLE \"md_bom\" ADD COLUMN \"doc_status\" INTEGER NOT NULL DEFAULT 0",
            new DbColumnInfo { DbColumnName = "doc_status", PropertyName = nameof(MdBom.DocStatus), DataType = "int", DefaultValue = "0", IsNullable = false, PropertyType = typeof(int) });
        EnsureColumnIfTableExists(db, "md_bom", "effective_to",
            "ALTER TABLE \"md_bom\" ADD COLUMN \"effective_to\" TEXT NULL",
            new DbColumnInfo { DbColumnName = "effective_to", PropertyName = nameof(MdBom.EffectiveTo), DataType = "datetime", IsNullable = true, PropertyType = typeof(DateTime?) });
        EnsureColumnIfTableExists(db, "md_bom", "is_default",
            "ALTER TABLE \"md_bom\" ADD COLUMN \"is_default\" INTEGER NOT NULL DEFAULT 0",
            new DbColumnInfo { DbColumnName = "is_default", PropertyName = nameof(MdBom.IsDefault), DataType = "bit", DefaultValue = "0", IsNullable = false, PropertyType = typeof(bool) });
        EnsureColumnIfTableExists(db, "md_bom", "audited_by",
            "ALTER TABLE \"md_bom\" ADD COLUMN \"audited_by\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "audited_by", PropertyName = nameof(MdBom.AuditedBy), DataType = "bigint", IsNullable = true, PropertyType = typeof(long?) });
        EnsureColumnIfTableExists(db, "md_bom", "audited_at",
            "ALTER TABLE \"md_bom\" ADD COLUMN \"audited_at\" TEXT NULL",
            new DbColumnInfo { DbColumnName = "audited_at", PropertyName = nameof(MdBom.AuditedAt), DataType = "datetime", IsNullable = true, PropertyType = typeof(DateTime?) });

        // md_routing 升级列
        EnsureColumnIfTableExists(db, "md_routing", "material_id",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"material_id\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "material_id", PropertyName = nameof(MdRouting.MaterialId), DataType = "bigint", IsNullable = true, PropertyType = typeof(long?) });
        EnsureColumnIfTableExists(db, "md_routing", "routing_version",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"routing_version\" VARCHAR(32) NOT NULL DEFAULT 'V1.0'",
            new DbColumnInfo { DbColumnName = "routing_version", PropertyName = nameof(MdRouting.RoutingVersion), DataType = "varchar", Length = 32, DefaultValue = "'V1.0'", IsNullable = false, PropertyType = typeof(string) });
        EnsureColumnIfTableExists(db, "md_routing", "doc_status",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"doc_status\" INTEGER NOT NULL DEFAULT 0",
            new DbColumnInfo { DbColumnName = "doc_status", PropertyName = nameof(MdRouting.DocStatus), DataType = "int", DefaultValue = "0", IsNullable = false, PropertyType = typeof(int) });
        EnsureColumnIfTableExists(db, "md_routing", "effective_from",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"effective_from\" TEXT NULL",
            new DbColumnInfo { DbColumnName = "effective_from", PropertyName = nameof(MdRouting.EffectiveFrom), DataType = "datetime", IsNullable = true, PropertyType = typeof(DateTime?) });
        EnsureColumnIfTableExists(db, "md_routing", "effective_to",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"effective_to\" TEXT NULL",
            new DbColumnInfo { DbColumnName = "effective_to", PropertyName = nameof(MdRouting.EffectiveTo), DataType = "datetime", IsNullable = true, PropertyType = typeof(DateTime?) });
        EnsureColumnIfTableExists(db, "md_routing", "is_default",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"is_default\" INTEGER NOT NULL DEFAULT 0",
            new DbColumnInfo { DbColumnName = "is_default", PropertyName = nameof(MdRouting.IsDefault), DataType = "bit", DefaultValue = "0", IsNullable = false, PropertyType = typeof(bool) });
        EnsureColumnIfTableExists(db, "md_routing", "audited_by",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"audited_by\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "audited_by", PropertyName = nameof(MdRouting.AuditedBy), DataType = "bigint", IsNullable = true, PropertyType = typeof(long?) });
        EnsureColumnIfTableExists(db, "md_routing", "audited_at",
            "ALTER TABLE \"md_routing\" ADD COLUMN \"audited_at\" TEXT NULL",
            new DbColumnInfo { DbColumnName = "audited_at", PropertyName = nameof(MdRouting.AuditedAt), DataType = "datetime", IsNullable = true, PropertyType = typeof(DateTime?) });

        // md_routing_step 升级列
        EnsureColumnIfTableExists(db, "md_routing_step", "work_center_id",
            "ALTER TABLE \"md_routing_step\" ADD COLUMN \"work_center_id\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "work_center_id", PropertyName = nameof(MdRoutingStep.WorkCenterId), DataType = "bigint", IsNullable = true, PropertyType = typeof(long?) });
        EnsureColumnIfTableExists(db, "md_routing_step", "qc_checkpoint_type",
            "ALTER TABLE \"md_routing_step\" ADD COLUMN \"qc_checkpoint_type\" VARCHAR(16) NOT NULL DEFAULT 'none'",
            new DbColumnInfo { DbColumnName = "qc_checkpoint_type", PropertyName = nameof(MdRoutingStep.QcCheckpointType), DataType = "varchar", Length = 16, DefaultValue = "'none'", IsNullable = false, PropertyType = typeof(string) });
        EnsureColumnIfTableExists(db, "md_routing_step", "predecessor_step_seq",
            "ALTER TABLE \"md_routing_step\" ADD COLUMN \"predecessor_step_seq\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "predecessor_step_seq", PropertyName = nameof(MdRoutingStep.PredecessorStepSeq), DataType = "int", IsNullable = true, PropertyType = typeof(int?) });
        EnsureColumnIfTableExists(db, "md_routing_step", "successor_step_seq",
            "ALTER TABLE \"md_routing_step\" ADD COLUMN \"successor_step_seq\" INTEGER NULL",
            new DbColumnInfo { DbColumnName = "successor_step_seq", PropertyName = nameof(MdRoutingStep.SuccessorStepSeq), DataType = "int", IsNullable = true, PropertyType = typeof(int?) });
        EnsureColumnIfTableExists(db, "md_routing_step", "setup_minutes",
            "ALTER TABLE \"md_routing_step\" ADD COLUMN \"setup_minutes\" DECIMAL(12,2) NOT NULL DEFAULT 0",
            new DbColumnInfo { DbColumnName = "setup_minutes", PropertyName = nameof(MdRoutingStep.SetupMinutes), DataType = "decimal", Length = 12, DecimalDigits = 2, DefaultValue = "0", IsNullable = false, PropertyType = typeof(decimal) });
        EnsureColumnIfTableExists(db, "md_routing_step", "run_minutes",
            "ALTER TABLE \"md_routing_step\" ADD COLUMN \"run_minutes\" DECIMAL(12,2) NOT NULL DEFAULT 0",
            new DbColumnInfo { DbColumnName = "run_minutes", PropertyName = nameof(MdRoutingStep.RunMinutes), DataType = "decimal", Length = 12, DecimalDigits = 2, DefaultValue = "0", IsNullable = false, PropertyType = typeof(decimal) });
    }

    private static void EnsureColumnIfTableExists(
        ISqlSugarClient db,
        string tableName,
        string columnName,
        string sqliteAddColumnSql,
        DbColumnInfo nonSqliteColumn)
    {
        if (!db.DbMaintenance.IsAnyTable(tableName, false))
        {
            return;
        }

        var cols = db.DbMaintenance.GetColumnInfosByTableName(tableName, false);
        if (cols.Any(c => string.Equals(c.DbColumnName, columnName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            db.Ado.ExecuteCommand(sqliteAddColumnSql);
            return;
        }

        db.DbMaintenance.AddColumn(tableName, nonSqliteColumn);
    }

    private static void BackfillLegacyNullDefaults(ISqlSugarClient db)
    {
        if (db.DbMaintenance.IsAnyTable("md_bom", false))
        {
            if (db.DbMaintenance.IsAnyColumn("md_bom", "doc_status", false))
                db.Ado.ExecuteCommand("UPDATE \"md_bom\" SET \"doc_status\" = 0 WHERE \"doc_status\" IS NULL");
            if (db.DbMaintenance.IsAnyColumn("md_bom", "is_default", false))
                db.Ado.ExecuteCommand("UPDATE \"md_bom\" SET \"is_default\" = 0 WHERE \"is_default\" IS NULL");
        }

        if (db.DbMaintenance.IsAnyTable("md_routing", false))
        {
            if (db.DbMaintenance.IsAnyColumn("md_routing", "routing_version", false))
                db.Ado.ExecuteCommand("UPDATE \"md_routing\" SET \"routing_version\" = 'V1.0' WHERE \"routing_version\" IS NULL OR \"routing_version\" = ''");
            if (db.DbMaintenance.IsAnyColumn("md_routing", "doc_status", false))
                db.Ado.ExecuteCommand("UPDATE \"md_routing\" SET \"doc_status\" = 0 WHERE \"doc_status\" IS NULL");
            if (db.DbMaintenance.IsAnyColumn("md_routing", "is_default", false))
                db.Ado.ExecuteCommand("UPDATE \"md_routing\" SET \"is_default\" = 0 WHERE \"is_default\" IS NULL");
        }

        if (db.DbMaintenance.IsAnyTable("md_routing_step", false))
        {
            if (db.DbMaintenance.IsAnyColumn("md_routing_step", "qc_checkpoint_type", false))
                db.Ado.ExecuteCommand("UPDATE \"md_routing_step\" SET \"qc_checkpoint_type\" = 'none' WHERE \"qc_checkpoint_type\" IS NULL OR \"qc_checkpoint_type\" = ''");
            if (db.DbMaintenance.IsAnyColumn("md_routing_step", "setup_minutes", false))
                db.Ado.ExecuteCommand("UPDATE \"md_routing_step\" SET \"setup_minutes\" = 0 WHERE \"setup_minutes\" IS NULL");
            if (db.DbMaintenance.IsAnyColumn("md_routing_step", "run_minutes", false))
                db.Ado.ExecuteCommand("UPDATE \"md_routing_step\" SET \"run_minutes\" = 0 WHERE \"run_minutes\" IS NULL");
        }
    }
}
