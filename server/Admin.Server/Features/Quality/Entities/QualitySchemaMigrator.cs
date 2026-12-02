using SqlSugar;

namespace Admin.Server.Features.Quality.Entities;

public static class QualitySchemaMigrator
{
    public static void InitializeTables(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.CodeFirst.InitTables(typeof(QmNonconformingReview));
        EnsureIndexes(db);
    }

    public static void EnsureIndexes(ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var dbType = db.CurrentConnectionConfig.DbType;
        var specs = new (string Index, string[] Columns, bool Unique)[]
        {
            ("uq_qm_mrb_review_no", ["tenant_id", "review_no"], true),
            ("ix_qm_mrb_iqc", ["tenant_id", "iqc_id", "iqc_line_id"], false),
            ("ix_qm_mrb_status", ["tenant_id", "status", "created_at"], false)
        };

        foreach (var (index, columns, isUnique) in specs)
        {
            if (dbType is DbType.Sqlite or DbType.PostgreSQL)
            {
                var cols = string.Join(", ", columns.Select(c => $"\"{c}\""));
                var uniquePrefix = isUnique ? "UNIQUE " : string.Empty;
                db.Ado.ExecuteCommand(
                    $"CREATE {uniquePrefix}INDEX IF NOT EXISTS \"{index}\" ON \"qm_nonconforming_review\" ({cols}) WHERE \"is_deleted\" = 0");
            }
            else if (!db.DbMaintenance.IsAnyIndex(index))
            {
                db.DbMaintenance.CreateIndex("qm_nonconforming_review", columns, index, isUnique: isUnique);
            }
        }
    }
}
