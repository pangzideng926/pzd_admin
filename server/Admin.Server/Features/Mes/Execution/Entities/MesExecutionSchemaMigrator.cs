using SqlSugar;

namespace Admin.Server.Features.Mes.Execution.Entities;

/// <summary>
/// MES 派工（<c>mes_dispatch</c>）与报工（<c>mes_report</c>）幂等建表与索引迁移器。
/// </summary>
public static class MesExecutionSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MesDispatch),
        typeof(MesReport)
    ];

    private sealed record IndexSpec(
        string TableName,
        string IndexName,
        string[] Columns,
        bool IsUnique,
        string? ExtraPredicate = null);

    private static readonly IndexSpec[] Indexes =
    [
        new("mes_dispatch", "uq_mes_dispatch_tenant_no", ["tenant_id", "dispatch_no"], true),
        new("mes_dispatch", "ix_mes_dispatch_wc_date", ["tenant_id", "work_center_id", "scheduled_date", "status"], false),
        new("mes_dispatch", "ix_mes_dispatch_wo_op", ["tenant_id", "work_order_id", "wo_operation_id"], false),
        new("mes_report", "uq_mes_report_tenant_no", ["tenant_id", "report_no"], true),
        new("mes_report", "ix_mes_report_wo_op", ["tenant_id", "work_order_id", "wo_operation_id", "action_type"], false),
        new("mes_report", "ix_mes_report_occurred", ["tenant_id", "occurred_at"], false),
        new("mes_report", "uq_mes_report_idempotency", ["tenant_id", "action_type", "idempotency_key"], true, "\"idempotency_key\" IS NOT NULL")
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
