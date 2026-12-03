using SqlSugar;

namespace Admin.Server.Features.Warehouse.Stocktake.CycleCount;

/// <summary>
/// 循环盘点 3 张物理表及幂等索引迁移器（B2-03）。
/// </summary>
public static class CycleCountSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(WmsMaterialAbc),
        typeof(WmsCycleCountRule),
        typeof(WmsCycleCountRunLog)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new(CycleCountTables.MaterialAbc, "ix_wms_material_abc_mat_wh", ["tenant_id", "material_id", "warehouse_id"], false),
        new(CycleCountTables.MaterialAbc, "ix_wms_material_abc_next", ["tenant_id", "next_count_date", "abc_class"], false),
        new(CycleCountTables.CycleCountRule, "ix_wms_cycle_count_rule_wh_abc", ["tenant_id", "warehouse_id", "abc_class", "enabled"], false),
        new(CycleCountTables.CycleCountRunLog, "ix_wms_cycle_count_run_log_wh_date", ["tenant_id", "warehouse_id", "run_date", "abc_class"], false),
        new(CycleCountTables.CycleCountRunLog, "ix_wms_cycle_count_run_log_plan", ["tenant_id", "generated_plan_id"], false)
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
