using SqlSugar;

namespace Admin.Server.Features.Quality.ClosedLoop.Entities;

/// <summary>
/// S8 质量闭环（NC、CAPA/8D、供应商质量绩效）物理表与索引幂等迁移器。
/// </summary>
public static class QmsClosedLoopSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(QmNonconformance),
        typeof(QmCapa),
        typeof(QmCapaAction),
        typeof(QmSupplierQualitySnapshot)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] StandardIndexes =
    [
        new("qm_nc", "uq_qm_nc_no", ["tenant_id", "nc_no"], true),
        new("qm_nc", "ix_qm_nc_stage_status", ["tenant_id", "source_stage", "status", "created_at"], false),
        new("qm_nc", "ix_qm_nc_partner_mat", ["tenant_id", "partner_id", "material_id", "created_at"], false),
        new("qm_nc", "ix_qm_nc_source", ["tenant_id", "source_doc_page", "source_doc_id"], false),
        new("qm_capa", "uq_qm_capa_no", ["tenant_id", "capa_no"], true),
        new("qm_capa", "ix_qm_capa_status_due", ["tenant_id", "status", "due_date", "escalated"], false),
        new("qm_capa", "ix_qm_capa_nc", ["tenant_id", "nc_id"], false),
        new("qm_capa_action", "ix_qm_capa_action_capa", ["tenant_id", "capa_id", "status", "due_date"], false),
        new("qm_supplier_quality", "uq_qm_supplier_quality_period", ["tenant_id", "partner_id", "period"], true),
        new("qm_supplier_quality", "ix_qm_supplier_quality_warning", ["tenant_id", "warning_flag", "qualification_suspended", "calculated_at"], false)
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
    }
}
