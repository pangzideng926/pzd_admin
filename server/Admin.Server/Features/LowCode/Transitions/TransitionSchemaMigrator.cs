using Admin.Framework.Persistence;
using SqlSugar;
using DbType = SqlSugar.DbType;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// WP5 单据流转表结构与唯一索引幂等迁移器：
/// 1. 为既有 <c>lc_doc_link</c> 补齐 <c>is_superseded</c> 与 <c>superseded_by_id</c>；
/// 2. 为 <c>lc_transition</c>、<c>lc_push_log</c>、<c>lc_writeback_log</c> 幂等创建唯一索引。
/// </summary>
public static class TransitionSchemaMigrator
{
    public static async Task MigrateAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ct.ThrowIfCancellationRequested();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            await EnsureDocLinkColumnsAsync(db);
            await EnsureUniqueIndexesAsync(db);
        }
    }

    private static async Task EnsureDocLinkColumnsAsync(ISqlSugarClient db)
    {
        const string tableName = "lc_doc_link";
        if (!db.DbMaintenance.IsAnyTable(tableName, false))
        {
            return;
        }

        var existingColumns = db.DbMaintenance
            .GetColumnInfosByTableName(tableName, false)
            .Select(c => c.DbColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!existingColumns.Contains("is_superseded"))
        {
            if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
            {
                await db.Ado.ExecuteCommandAsync(
                    "ALTER TABLE \"lc_doc_link\" ADD COLUMN \"is_superseded\" INTEGER NOT NULL DEFAULT 0");
            }
            else
            {
                db.DbMaintenance.AddColumn(tableName, new DbColumnInfo
                {
                    DbColumnName = "is_superseded",
                    PropertyName = "IsSuperseded",
                    DataType = "bit",
                    DefaultValue = "0",
                    IsNullable = false,
                    PropertyType = typeof(bool)
                });
            }
        }

        if (!existingColumns.Contains("superseded_by_id"))
        {
            if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
            {
                await db.Ado.ExecuteCommandAsync(
                    "ALTER TABLE \"lc_doc_link\" ADD COLUMN \"superseded_by_id\" INTEGER NULL");
            }
            else
            {
                db.DbMaintenance.AddColumn(tableName, new DbColumnInfo
                {
                    DbColumnName = "superseded_by_id",
                    PropertyName = "SupersededById",
                    DataType = "bigint",
                    IsNullable = true,
                    PropertyType = typeof(long?)
                });
            }
        }
    }

    private static async Task EnsureUniqueIndexesAsync(ISqlSugarClient db)
    {
        var dbType = db.CurrentConnectionConfig.DbType;

        if (db.DbMaintenance.IsAnyTable("lc_transition", false))
        {
            await EnsureUniqueIndexAsync(
                db,
                dbType,
                tableName: "lc_transition",
                indexName: "uq_lc_transition_code",
                sqliteOrPgSql: "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_lc_transition_code\" ON \"lc_transition\" (\"tenant_id\", \"code\") WHERE \"is_deleted\" = 0",
                fallbackColumns: ["tenant_id", "code"]);
        }

        if (db.DbMaintenance.IsAnyTable("lc_push_log", false))
        {
            await EnsureUniqueIndexAsync(
                db,
                dbType,
                tableName: "lc_push_log",
                indexName: "uq_lc_push_log_key",
                sqliteOrPgSql: "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_lc_push_log_key\" ON \"lc_push_log\" (\"tenant_id\", \"rule_code\", \"source_id\", COALESCE(\"source_line_id\", 0), \"event\") WHERE \"is_deleted\" = 0",
                fallbackColumns: ["tenant_id", "rule_code", "source_id", "source_line_id", "event"]);
        }

        if (db.DbMaintenance.IsAnyTable("lc_writeback_log", false))
        {
            await EnsureUniqueIndexAsync(
                db,
                dbType,
                tableName: "lc_writeback_log",
                indexName: "uq_lc_writeback_key",
                sqliteOrPgSql: "CREATE UNIQUE INDEX IF NOT EXISTS \"uq_lc_writeback_key\" ON \"lc_writeback_log\" (\"tenant_id\", \"unique_key\") WHERE \"is_deleted\" = 0",
                fallbackColumns: ["tenant_id", "unique_key"]);
        }
    }

    private static async Task EnsureUniqueIndexAsync(
        ISqlSugarClient db,
        DbType dbType,
        string tableName,
        string indexName,
        string sqliteOrPgSql,
        string[] fallbackColumns)
    {
        if (dbType is DbType.Sqlite or DbType.PostgreSQL)
        {
            await db.Ado.ExecuteCommandAsync(sqliteOrPgSql);
            return;
        }

        if (!db.DbMaintenance.IsAnyIndex(indexName))
        {
            db.DbMaintenance.CreateIndex(tableName, fallbackColumns, indexName, isUnique: true);
        }
    }
}
