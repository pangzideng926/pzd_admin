using SqlSugar;

namespace Admin.Server.Features.Quality.Engine.Entities;

/// <summary>
/// 检验方案、抽样引擎与统一质量门禁物理表及索引幂等迁移器（S6 B6-01/B6-02/B6-05）。
/// </summary>
public static class QmsEngineSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(QmInspectPlan),
        typeof(QmInspectPlanItem),
        typeof(QmAqlSwitchState),
        typeof(QmGateOverride),
        typeof(QmGateLog)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] StandardIndexes =
    [
        new("qm_inspect_plan", "uq_qm_inspect_plan_code_ver", ["tenant_id", "plan_code", "version"], true),
        new("qm_inspect_plan", "ix_qm_inspect_plan_resolve", ["tenant_id", "stage", "doc_status", "material_id", "partner_id"], false),
        new("qm_inspect_plan", "ix_qm_inspect_plan_cat", ["tenant_id", "stage", "doc_status", "material_category_id", "partner_id"], false),
        new("qm_inspect_plan_item", "ix_qm_inspect_plan_item_plan", ["tenant_id", "plan_id", "seq"], false),
        new("qm_gate_override", "ix_qm_gate_override_lookup", ["tenant_id", "stage", "status", "material_id", "partner_id"], false),
        new("qm_gate_log", "ix_qm_gate_log_query", ["tenant_id", "stage", "decision", "evaluated_at"], false),
        new("qm_gate_log", "ix_qm_gate_log_material", ["tenant_id", "material_id", "partner_id", "evaluated_at"], false)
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

        foreach (var spec in StandardIndexes)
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

        // qm_aql_switch_state.partner_id 可为空，SQLite/PostgreSQL 使用 COALESCE 表达式唯一索引确保 (tenant_id, stage, material_id, null) 也唯一
        if (dbType is DbType.Sqlite or DbType.PostgreSQL)
        {
            db.Ado.ExecuteCommand(
                "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_qm_aql_switch_dim\" ON \"qm_aql_switch_state\" (\"tenant_id\", \"stage\", \"material_id\", COALESCE(\"partner_id\", 0)) WHERE \"is_deleted\" = 0");
        }
        else if (!db.DbMaintenance.IsAnyIndex("uq_qm_aql_switch_dim"))
        {
            db.DbMaintenance.CreateIndex(
                "qm_aql_switch_state",
                ["tenant_id", "stage", "material_id", "partner_id"],
                "uq_qm_aql_switch_dim",
                isUnique: false);
        }
    }
}
