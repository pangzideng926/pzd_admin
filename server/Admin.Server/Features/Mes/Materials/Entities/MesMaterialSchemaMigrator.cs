using SqlSugar;

namespace Admin.Server.Features.Mes.Materials.Entities;

/// <summary>
/// MES 生产领退料、倒扣料与 WIP 在制表及索引幂等迁移器（S4）。
/// </summary>
public static class MesMaterialSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(MesProdIssue),
        typeof(MesProdIssueLine),
        typeof(MesProdReturn),
        typeof(MesProdReturnLine),
        typeof(MesBackflushLog),
        typeof(MesWipBalance),
        typeof(MesWipLedger)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] Indexes =
    [
        new("mes_prod_issue", "uq_mes_prod_issue_tenant_no", ["tenant_id", "issue_no"], true),
        new("mes_prod_issue", "ix_mes_prod_issue_wo", ["tenant_id", "work_order_id", "doc_status"], false),
        new("mes_prod_issue_line", "ix_mes_prod_issue_line_issue", ["tenant_id", "issue_id"], false),
        new("mes_prod_return", "uq_mes_prod_return_tenant_no", ["tenant_id", "return_no"], true),
        new("mes_prod_return", "ix_mes_prod_return_wo", ["tenant_id", "work_order_id", "doc_status"], false),
        new("mes_prod_return_line", "ix_mes_prod_return_line_return", ["tenant_id", "return_id"], false),
        new("mes_backflush_log", "uq_mes_backflush_tenant_no", ["tenant_id", "backflush_no"], true),
        new("mes_backflush_log", "ix_mes_backflush_wo_report", ["tenant_id", "work_order_id", "report_id"], false),
        new("mes_wip_balance", "uq_mes_wip_bal_dim", ["tenant_id", "work_order_id", "material_id", "line_side_warehouse_id"], true),
        new("mes_wip_balance", "ix_mes_wip_bal_wo", ["tenant_id", "work_order_id"], false),
        new("mes_wip_ledger", "ix_mes_wip_ledger_wo", ["tenant_id", "work_order_id", "occurred_at"], false),
        new("mes_wip_ledger", "ix_mes_wip_ledger_source", ["tenant_id", "source_page", "source_id"], false)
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
