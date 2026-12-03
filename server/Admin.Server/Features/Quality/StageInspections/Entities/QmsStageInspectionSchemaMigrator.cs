using SqlSugar;

namespace Admin.Server.Features.Quality.StageInspections.Entities;

/// <summary>
/// 阶段质量检验单（IPQC/FQC/OQC）物理表及索引幂等迁移器（S6 B6-03/B6-04）。
/// </summary>
public static class QmsStageInspectionSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(QmStageInspection),
        typeof(QmStageInspectionItem)
    ];

    private sealed record IndexSpec(string TableName, string IndexName, string[] Columns, bool IsUnique);

    private static readonly IndexSpec[] StandardIndexes =
    [
        new("qm_stage_inspection", "uq_qm_stage_inspect_no", ["tenant_id", "inspect_no"], true),
        new("qm_stage_inspection", "ix_qm_stage_inspect_stage_res", ["tenant_id", "stage", "result", "created_at"], false),
        new("qm_stage_inspection", "ix_qm_stage_inspect_source", ["tenant_id", "stage", "source_page", "source_id"], false),
        new("qm_stage_inspection", "ix_qm_stage_inspect_wo", ["tenant_id", "work_order_id", "wo_operation_id", "is_wip_frozen", "wip_freeze_released"], false),
        new("qm_stage_inspection", "ix_qm_stage_inspect_report", ["tenant_id", "report_id"], false),
        new("qm_stage_inspection_item", "ix_qm_stage_inspect_item_hdr", ["tenant_id", "inspection_id", "seq"], false)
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
