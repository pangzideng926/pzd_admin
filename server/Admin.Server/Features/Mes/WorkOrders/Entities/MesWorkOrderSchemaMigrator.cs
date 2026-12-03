using SqlSugar;

namespace Admin.Server.Features.Mes.WorkOrders.Entities;

/// <summary>
/// 生产工单（<c>mes_work_order</c> / <c>mes_wo_material</c> / <c>mes_wo_operation</c>）幂等表与索引迁移器。
/// </summary>
public static class MesWorkOrderSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MesWorkOrder),
        typeof(MesWorkOrderMaterial),
        typeof(MesWorkOrderOperation)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new("mes_work_order", "uq_mes_wo_tenant_no", ["tenant_id", "wo_no"], true),
        new("mes_work_order", "ix_mes_wo_tenant_status", ["tenant_id", "status"], false),
        new("mes_work_order", "ix_mes_wo_source", ["tenant_id", "source_page", "source_id", "source_line_id"], false),
        new("mes_wo_material", "uq_mes_wo_mat_line", ["tenant_id", "work_order_id", "line_no"], true),
        new("mes_wo_material", "ix_mes_wo_mat_wo", ["tenant_id", "work_order_id"], false),
        new("mes_wo_operation", "uq_mes_wo_op_seq", ["tenant_id", "work_order_id", "step_seq"], true),
        new("mes_wo_operation", "ix_mes_wo_op_wo", ["tenant_id", "work_order_id"], false)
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
