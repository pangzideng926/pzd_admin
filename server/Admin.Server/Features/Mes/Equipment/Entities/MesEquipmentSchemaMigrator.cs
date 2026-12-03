using SqlSugar;

namespace Admin.Server.Features.Mes.Equipment.Entities;

/// <summary>
/// S9 设备台账、停机日志、点检保养与安灯呼叫表结构及索引幂等迁移器。
/// </summary>
public static class MesEquipmentSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MesEquipment),
        typeof(MesDowntimeLog),
        typeof(MesMaintenancePlan),
        typeof(MesMaintenanceRecord),
        typeof(MesAndonCall)
    ];

    private sealed record IndexSpec(
        string TableName,
        string IndexName,
        string[] Columns,
        bool IsUnique,
        string? ExtraPredicate = null);

    private static readonly IndexSpec[] Indexes =
    [
        new("mes_equipment", "uq_mes_equipment_tenant_code", ["tenant_id", "equipment_code"], true),
        new("mes_equipment", "ix_mes_equipment_wc_status", ["tenant_id", "work_center_id", "status"], false),
        new("mes_downtime_log", "ix_mes_downtime_equip_start", ["tenant_id", "equipment_id", "start_at"], false),
        new("mes_downtime_log", "ix_mes_downtime_wc_start", ["tenant_id", "work_center_id", "start_at"], false),
        new("mes_maintenance_plan", "uq_mes_maint_plan_tenant_code", ["tenant_id", "plan_code"], true),
        new("mes_maintenance_plan", "ix_mes_maint_plan_due", ["tenant_id", "enabled", "next_due_date"], false),
        new("mes_maintenance_record", "ix_mes_maint_rec_plan_status", ["tenant_id", "plan_id", "status"], false),
        new("mes_maintenance_record", "ix_mes_maint_rec_equip_status", ["tenant_id", "equipment_id", "status"], false),
        new("mes_andon_call", "uq_mes_andon_tenant_no", ["tenant_id", "call_no"], true),
        new("mes_andon_call", "ix_mes_andon_status_type", ["tenant_id", "status", "call_type", "reported_at"], false)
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
                var predicate = string.IsNullOrWhiteSpace(spec.ExtraPredicate)
                    ? "\"is_deleted\" = 0"
                    : $"\"is_deleted\" = 0 AND {spec.ExtraPredicate}";

                db.Ado.ExecuteCommand(
                    $"CREATE {uniquePrefix}INDEX IF NOT EXISTS \"{spec.IndexName}\" ON \"{spec.TableName}\" ({cols}) WHERE {predicate}");
            }
            else if (!db.DbMaintenance.IsAnyIndex(spec.IndexName))
            {
                db.DbMaintenance.CreateIndex(spec.TableName, spec.Columns, spec.IndexName, isUnique: spec.IsUnique);
            }
        }
    }
}
