using SqlSugar;

namespace Admin.Server.Features.Mes.Entities;

/// <summary>
/// MES 模块物理表与索引幂等迁移器。
/// </summary>
public static class MesSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MesWorkCenter),
        typeof(MesWorkCenterOperation),
        typeof(MesShiftCalendar)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new("mes_work_center", "uq_mes_work_center_tenant_code", ["tenant_id", "code"], true),
        new("mes_work_center", "ix_mes_work_center_wh", ["tenant_id", "warehouse_id"], false),
        new("mes_work_center_operation", "uq_mes_wc_op_pair", ["tenant_id", "work_center_id", "operation_id"], true),
        new("mes_work_center_operation", "ix_mes_wc_op_op", ["tenant_id", "operation_id"], false),
        new("mes_shift_calendar", "ix_mes_shift_calendar_wc_code", ["tenant_id", "work_center_id", "shift_code"], false)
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
