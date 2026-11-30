using SqlSugar;

namespace Admin.Server.Features.Barcode.Entities;

/// <summary>
/// 条码与容器中心 6 张物理表清单及幂等索引迁移器（供 <c>DatabaseInitializer</c> 与测试初始化调用）。
/// </summary>
public static class BarcodeSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(BcGenerateBatch),
        typeof(BcBarcode),
        typeof(BcBarcodeLog),
        typeof(BcBarcodeRelation),
        typeof(BcContainer),
        typeof(BcContainerLog)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new("bc_generate_batch", "uq_bc_generate_batch_tenant_no", ["tenant_id", "batch_no"], true),
        new("bc_barcode", "uq_bc_barcode_tenant_code", ["tenant_id", "code"], true),
        new("bc_container", "uq_bc_container_tenant_barcode_id", ["tenant_id", "barcode_id"], true),
        new("bc_container", "uq_bc_container_tenant_code", ["tenant_id", "code"], true),
        new("bc_barcode", "ix_bc_barcode_material_lot", ["tenant_id", "material_id", "lot_no"], false),
        new("bc_barcode", "ix_bc_barcode_batch", ["tenant_id", "generate_batch_id"], false),
        new("bc_barcode", "ix_bc_barcode_container", ["tenant_id", "container_id"], false),
        new("bc_barcode_log", "ix_bc_barcode_log_barcode", ["tenant_id", "barcode_id"], false),
        new("bc_barcode_relation", "ix_bc_barcode_rel_parent", ["tenant_id", "parent_id"], false),
        new("bc_barcode_relation", "ix_bc_barcode_rel_child", ["tenant_id", "child_id"], false),
        new("bc_container_log", "ix_bc_container_log_container", ["tenant_id", "container_id"], false)
    ];

    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.CodeFirst.InitTables(AllEntityTypes);
        EnsureIndexes(db);
    }

    public static void EnsureIndexes(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var dbType = db.CurrentConnectionConfig.DbType;

        foreach (var spec in Indexes)
        {
            if (dbType is DbType.Sqlite or DbType.PostgreSQL)
            {
                var cols = string.Join(", ", spec.Columns.Select(c => $"\"{c}\""));
                var uniquePrefix = spec.IsUnique ? "UNIQUE " : string.Empty;
                db.Ado.ExecuteCommand(
                    $"CREATE {uniquePrefix}INDEX IF NOT EXISTS \"{spec.IndexName}\" ON \"{spec.TableName}\" ({cols}) WHERE \"is_deleted\" = 0");
            }
            else if (!db.DbMaintenance.IsAnyIndex(spec.IndexName))
            {
                db.DbMaintenance.CreateIndex(spec.TableName, spec.Columns, spec.IndexName, isUnique: spec.IsUnique);
            }
        }
    }
}
