using SqlSugar;

namespace Admin.Server.Features.Warehouse.Opening.Entities;

/// <summary>
/// 期初库存 3 张物理表及幂等索引迁移器。
/// </summary>
public static class OpeningSchemaMigrator
{
    public static readonly Type[] AllEntityTypes =
    [
        typeof(WmsOpeningHeader),
        typeof(WmsOpeningLine),
        typeof(WmsOpeningBarcode)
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

        var specs = new (string Table, string Index, string[] Columns, bool Unique)[]
        {
            (OpeningTables.OpeningHeader, $"uq_{OpeningTables.OpeningHeader}_doc_no", ["tenant_id", "doc_no"], true),
            (OpeningTables.OpeningHeader, $"ix_{OpeningTables.OpeningHeader}_status_time", ["tenant_id", "doc_status", "created_at"], false),
            (OpeningTables.OpeningLine, $"ix_{OpeningTables.OpeningLine}_header_sort", ["tenant_id", "header_id", "sort"], false),
            (OpeningTables.OpeningLine, $"ix_{OpeningTables.OpeningLine}_material", ["tenant_id", "material_id"], false),
            (OpeningTables.OpeningBarcode, $"ix_{OpeningTables.OpeningBarcode}_header_sort", ["tenant_id", "header_id", "sort"], false),
            (OpeningTables.OpeningBarcode, $"ix_{OpeningTables.OpeningBarcode}_barcode", ["tenant_id", "barcode_id"], false)
        };

        foreach (var (table, index, columns, isUnique) in specs)
        {
            if (dbType is DbType.Sqlite or DbType.PostgreSQL)
            {
                var cols = string.Join(", ", columns.Select(c => $"\"{c}\""));
                var uniquePrefix = isUnique ? "UNIQUE " : string.Empty;
                db.Ado.ExecuteCommand(
                    $"CREATE {uniquePrefix}INDEX IF NOT EXISTS \"{index}\" ON \"{table}\" ({cols}) WHERE \"is_deleted\" = 0");
            }
            else if (!db.DbMaintenance.IsAnyIndex(index))
            {
                db.DbMaintenance.CreateIndex(table, columns, index, isUnique: isUnique);
            }
        }
    }
}
