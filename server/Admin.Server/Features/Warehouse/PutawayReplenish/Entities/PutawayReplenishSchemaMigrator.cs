using SqlSugar;

namespace Admin.Server.Features.Warehouse.PutawayReplenish.Entities;

/// <summary>
/// 上架策略与补货管理 4 张物理表幂等建表与索引迁移器（S2 B2-01 / B2-02）。
/// </summary>
public static class PutawayReplenishSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(WmsPutawayRule),
        typeof(WmsPutawayLog),
        typeof(WmsReplenishRule),
        typeof(WmsReplenishTask)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new(PutawayReplenishTables.PutawayRule, "uq_wms_putaway_rule_code", ["tenant_id", "rule_code"], true),
        new(PutawayReplenishTables.PutawayRule, "ix_wms_putaway_rule_match", ["tenant_id", "warehouse_id", "enabled", "priority"], false),

        new(PutawayReplenishTables.PutawayLog, "ix_wms_putaway_log_wh_time", ["tenant_id", "warehouse_id", "occurred_at"], false),
        new(PutawayReplenishTables.PutawayLog, "ix_wms_putaway_log_mat_time", ["tenant_id", "material_id", "occurred_at"], false),

        new(PutawayReplenishTables.ReplenishRule, "uq_wms_replenish_rule_dim", ["tenant_id", "warehouse_id", "material_id", "pick_location_id"], true),
        new(PutawayReplenishTables.ReplenishRule, "ix_wms_replenish_rule_wh", ["tenant_id", "warehouse_id", "enabled"], false),

        new(PutawayReplenishTables.ReplenishTask, "uq_wms_replenish_task_no", ["tenant_id", "task_no"], true),
        new(PutawayReplenishTables.ReplenishTask, "ix_wms_replenish_task_wh_status", ["tenant_id", "warehouse_id", "status", "created_at"], false),
        new(PutawayReplenishTables.ReplenishTask, "ix_wms_replenish_task_rule_status", ["tenant_id", "rule_id", "status"], false)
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
