using SqlSugar;

namespace Admin.Server.Features.Mes.Completion.Entities;

/// <summary>
/// MES 完工入库与生产谱系表及索引幂等迁移器（S7）。
/// </summary>
public static class MesCompletionSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MesCompletionReceipt),
        typeof(MesGenealogy)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new("mes_completion_receipt", "uq_mes_completion_receipt_tenant_no", ["tenant_id", "receipt_no"], true),
        new("mes_completion_receipt", "ix_mes_completion_receipt_wo", ["tenant_id", "work_order_id", "doc_status"], false),
        new("mes_completion_receipt", "ix_mes_completion_receipt_mat_lot", ["tenant_id", "material_id", "lot_no"], false),
        new("mes_genealogy", "ix_mes_genealogy_receipt", ["tenant_id", "completion_receipt_id", "is_reversed"], false),
        new("mes_genealogy", "ix_mes_genealogy_parent", ["tenant_id", "parent_material_id", "parent_lot_no", "is_reversed"], false),
        new("mes_genealogy", "ix_mes_genealogy_parent_bc", ["tenant_id", "parent_barcode_code", "is_reversed"], false),
        new("mes_genealogy", "ix_mes_genealogy_child", ["tenant_id", "child_material_id", "child_lot_no", "is_reversed"], false),
        new("mes_genealogy", "ix_mes_genealogy_child_bc", ["tenant_id", "child_barcode_code", "is_reversed"], false)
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
