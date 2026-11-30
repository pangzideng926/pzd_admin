using System.Data;
using System.Globalization;
using Admin.Framework.Persistence;
using Admin.Server.Features.LowCode.Entities;
using SqlSugar;
using DbType = SqlSugar.DbType;

namespace Admin.Server.Features.LowCode.Ddl;

/// <summary>
/// 低代码物理表系统列幂等迁移器：
/// 扫描 <c>lc_table</c>（单头与明细），将旧版 <c>row_version</c> 无损升级为 <c>version</c>，
/// 并安全补齐 <c>progress</c>、<c>doc_status</c>、<c>closed_by</c>、<c>closed_at</c>、<c>no_source</c>。
/// </summary>
public static class LowCodeSystemColumnsMigrator
{
    internal sealed record SqlitePragmaColumn(
        string Name,
        string Type,
        bool NotNull,
        string? DefaultValue,
        int PrimaryKeyOrder);

    /// <summary>
    /// 扫描全部未删除的 <c>lc_table</c> 并原地无损升级物理表系统列，返回实际执行过迁移的表数量。
    /// </summary>
    public static async Task<int> MigrateAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var updatedTables = 0;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tables = await db.Queryable<LcTable>()
                .Where(t => !t.IsDeleted)
                .OrderBy(t => t.Id)
                .ToListAsync(ct);

            var processedPhysicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var table in tables)
            {
                ct.ThrowIfCancellationRequested();

                var physicalName = table.PhysicalName?.Trim();
                if (string.IsNullOrWhiteSpace(physicalName) || !processedPhysicalNames.Add(physicalName))
                    continue;

                if (!db.DbMaintenance.IsAnyTable(physicalName, false))
                    continue;

                var existingColumns = db.DbMaintenance
                    .GetColumnInfosByTableName(physicalName, false)
                    .Select(c => c.DbColumnName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var changed = false;

                // 1. row_version -> version（优先 RENAME COLUMN，失败则走重建表复制）
                if (existingColumns.Contains("row_version") && !existingColumns.Contains("version"))
                {
                    await RenameRowVersionToVersionAsync(db, physicalName);
                    existingColumns.Remove("row_version");
                    existingColumns.Add("version");
                    changed = true;
                }

                // 2. 单头与明细统一补齐 progress
                if (!existingColumns.Contains("progress"))
                {
                    await AddNonNullIntColumnAsync(db, physicalName, "progress", "Progress", 0);
                    existingColumns.Add("progress");
                    changed = true;
                }

                // 3. 单头表补齐流转与来源标记系统列
                if (table.Role == LcTableRole.Header)
                {
                    if (!existingColumns.Contains("doc_status"))
                    {
                        await AddNonNullIntColumnAsync(db, physicalName, "doc_status", "DocStatus", 0);
                        existingColumns.Add("doc_status");
                        changed = true;
                    }

                    if (!existingColumns.Contains("closed_by"))
                    {
                        await AddNullableColumnAsync(db, physicalName, "closed_by", "ClosedBy", "INTEGER", "bigint", typeof(long?));
                        existingColumns.Add("closed_by");
                        changed = true;
                    }

                    if (!existingColumns.Contains("closed_at"))
                    {
                        await AddNullableColumnAsync(db, physicalName, "closed_at", "ClosedAt", "DATETIME", "datetime", typeof(DateTime?));
                        existingColumns.Add("closed_at");
                        changed = true;
                    }

                    if (!existingColumns.Contains("no_source"))
                    {
                        await AddNonNullBoolColumnAsync(db, physicalName, "no_source", "NoSource");
                        existingColumns.Add("no_source");
                        changed = true;
                    }
                }

                if (changed)
                {
                    updatedTables++;
                }
            }
        }

        return updatedTables;
    }

    private static async Task RenameRowVersionToVersionAsync(ISqlSugarClient db, string physicalName)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.SqlServer)
        {
            var escapedObj = $"dbo.{physicalName}.row_version".Replace("'", "''");
            await db.Ado.ExecuteCommandAsync($"EXEC sp_rename '{escapedObj}', 'version', 'COLUMN'");
            return;
        }

        try
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} RENAME COLUMN {QuoteIdent("row_version")} TO {QuoteIdent("version")}");
        }
        catch when (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await RebuildSqliteTableRenamingColumnAsync(db, physicalName, "row_version", "version");
        }
    }

    public static async Task RebuildSqliteTableRenamingColumnAsync(
        ISqlSugarClient db,
        string physicalName,
        string oldColumnName,
        string newColumnName)
    {
        var columns = await ReadSqliteTableColumnsAsync(db, physicalName);
        var indexes = await ReadSqliteTableIndexSqlsAsync(db, physicalName);

        var tempTableName = $"{physicalName}__mig_{Guid.NewGuid():N}";
        var columnDefs = new List<string>(columns.Count);
        var destCols = new List<string>(columns.Count);
        var selectCols = new List<string>(columns.Count);

        foreach (var col in columns)
        {
            var targetColName = string.Equals(col.Name, oldColumnName, StringComparison.OrdinalIgnoreCase)
                ? newColumnName
                : col.Name;

            columnDefs.Add(FormatSqlitePragmaColumnDef(col with { Name = targetColName }));
            destCols.Add(QuoteIdent(targetColName));
            selectCols.Add(QuoteIdent(col.Name));
        }

        await db.Ado.ExecuteCommandAsync(
            $"CREATE TABLE {QuoteIdent(tempTableName)} ({string.Join(", ", columnDefs)})");

        await db.Ado.ExecuteCommandAsync(
            $"INSERT INTO {QuoteIdent(tempTableName)} ({string.Join(", ", destCols)}) " +
            $"SELECT {string.Join(", ", selectCols)} FROM {QuoteIdent(physicalName)}");

        db.DbMaintenance.DropTable(physicalName);
        db.DbMaintenance.RenameTable(tempTableName, physicalName);

        foreach (var indexSql in indexes)
        {
            await db.Ado.ExecuteCommandAsync(indexSql);
        }
    }

    internal static async Task<List<SqlitePragmaColumn>> ReadSqliteTableColumnsAsync(ISqlSugarClient db, string physicalName)
    {
        var list = new List<SqlitePragmaColumn>();
        using var reader = await db.Ado.GetDataReaderAsync($"PRAGMA table_info({QuoteIdent(physicalName)})");
        while (reader.Read())
        {
            var name = reader.IsDBNull(reader.GetOrdinal("name"))
                ? string.Empty
                : Convert.ToString(reader["name"], CultureInfo.InvariantCulture) ?? string.Empty;
            var type = reader.IsDBNull(reader.GetOrdinal("type"))
                ? string.Empty
                : Convert.ToString(reader["type"], CultureInfo.InvariantCulture) ?? string.Empty;
            var notNull = !reader.IsDBNull(reader.GetOrdinal("notnull"))
                && Convert.ToInt32(reader["notnull"], CultureInfo.InvariantCulture) != 0;
            var dfltOrd = reader.GetOrdinal("dflt_value");
            var dfltValue = reader.IsDBNull(dfltOrd)
                ? null
                : Convert.ToString(reader[dfltOrd], CultureInfo.InvariantCulture);
            var pk = reader.IsDBNull(reader.GetOrdinal("pk"))
                ? 0
                : Convert.ToInt32(reader["pk"], CultureInfo.InvariantCulture);

            list.Add(new SqlitePragmaColumn(name, type, notNull, dfltValue, pk));
        }

        return list;
    }

    internal static async Task<List<string>> ReadSqliteTableIndexSqlsAsync(ISqlSugarClient db, string physicalName)
    {
        var result = new List<string>();
        using var reader = await db.Ado.GetDataReaderAsync(
            "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = @tbl AND sql IS NOT NULL",
            new[] { new SugarParameter("@tbl", physicalName) });
        while (reader.Read())
        {
            if (reader.IsDBNull(0))
                continue;

            var sql = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(sql))
            {
                result.Add(sql);
            }
        }

        return result;
    }

    internal static string FormatSqlitePragmaColumnDef(SqlitePragmaColumn col)
    {
        var parts = new List<string> { QuoteIdent(col.Name) };
        if (!string.IsNullOrWhiteSpace(col.Type))
        {
            parts.Add(col.Type);
        }

        if (col.PrimaryKeyOrder > 0)
        {
            parts.Add("PRIMARY KEY");
        }

        if (col.NotNull)
        {
            parts.Add("NOT NULL");
        }

        if (!string.IsNullOrWhiteSpace(col.DefaultValue))
        {
            parts.Add($"DEFAULT {col.DefaultValue}");
        }

        return string.Join(" ", parts);
    }

    private static async Task AddNonNullIntColumnAsync(
        ISqlSugarClient db,
        string physicalName,
        string colName,
        string propName,
        int defaultValue)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent(colName)} INTEGER NOT NULL DEFAULT {defaultValue.ToString(CultureInfo.InvariantCulture)}");
            return;
        }

        db.DbMaintenance.AddColumn(physicalName, new DbColumnInfo
        {
            DbColumnName = colName,
            PropertyName = propName,
            DataType = "integer",
            DefaultValue = defaultValue.ToString(CultureInfo.InvariantCulture),
            IsNullable = false,
            PropertyType = typeof(int)
        });
    }

    private static async Task AddNonNullBoolColumnAsync(
        ISqlSugarClient db,
        string physicalName,
        string colName,
        string propName)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent(colName)} INTEGER NOT NULL DEFAULT 0");
            return;
        }

        db.DbMaintenance.AddColumn(physicalName, new DbColumnInfo
        {
            DbColumnName = colName,
            PropertyName = propName,
            DataType = "bit",
            DefaultValue = "0",
            IsNullable = false,
            PropertyType = typeof(bool)
        });
    }

    private static async Task AddNullableColumnAsync(
        ISqlSugarClient db,
        string physicalName,
        string colName,
        string propName,
        string sqliteType,
        string genericType,
        Type clrType)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent(colName)} {sqliteType} NULL");
            return;
        }

        db.DbMaintenance.AddColumn(physicalName, new DbColumnInfo
        {
            DbColumnName = colName,
            PropertyName = propName,
            DataType = genericType,
            IsNullable = true,
            PropertyType = clrType
        });
    }

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";
}
