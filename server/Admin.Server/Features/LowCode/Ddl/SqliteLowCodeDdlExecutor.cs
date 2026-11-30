using System.Globalization;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Ddl;

/// <summary>
/// SQLite 专用低代码 DDL 执行器（不支持的改列操作通过临时表重建并无损迁移数据）。
/// </summary>
public sealed class SqliteLowCodeDdlExecutor : ILowCodeDdlExecutor
{
    public async Task ExecuteAsync(ISqlSugarClient db, DdlDiffResult diff, CancellationToken ct = default)
    {
        foreach (var plan in diff.TablePlans)
        {
            ct.ThrowIfCancellationRequested();

            switch (plan.Action)
            {
                case TableDdlAction.CreateTable:
                    await CreateTableAsync(db, plan);
                    break;
                case TableDdlAction.AlterTable:
                    await AlterTableAsync(db, plan);
                    break;
                case TableDdlAction.DisableTable:
                case TableDdlAction.None:
                    // 停用的表保留物理结构与历史数据
                    break;
            }
        }
    }

    private static async Task CreateTableAsync(ISqlSugarClient db, TableDdlPlan plan)
    {
        var activeColumns = plan.Columns
            .Where(c => c.Target is not null)
            .Select(c => c.Target!)
            .ToArray();

        var dynamicType = DynamicTypeBuilderHelper.BuildEntityType(
            db,
            plan.PhysicalName,
            plan.Role,
            activeColumns,
            plan.HasAuditColumns);

        db.CodeFirst.InitTables(dynamicType);

        foreach (var col in activeColumns.Where(c => c.Unique))
        {
            await CreateUniqueIndexAsync(db, plan.PhysicalName, col.Code);
        }
    }

    private static async Task AlterTableAsync(ISqlSugarClient db, TableDdlPlan plan)
    {
        var needsTableRebuild = plan.Columns.Any(c =>
            c.RequiresColumnRebuild
            || (c.Action == ColumnDdlAction.Add && c.Target?.Required == true));

        if (!needsTableRebuild)
        {
            // 快速路径：仅含可空加列、审核列追加或唯一索引增删
            foreach (var colPlan in plan.Columns)
            {
                if (colPlan.Action == ColumnDdlAction.Add && colPlan.Target is not null)
                {
                    var dbCol = DynamicTypeBuilderHelper.ToDbColumnInfo(colPlan.Target);
                    db.DbMaintenance.AddColumn(plan.PhysicalName, dbCol);
                }

                if (colPlan.DropUniqueIndex)
                {
                    var colCode = colPlan.Target?.Code ?? colPlan.Existing?.Code;
                    if (!string.IsNullOrEmpty(colCode))
                        await DropUniqueIndexAsync(db, plan.PhysicalName, colCode);
                }

                if (colPlan.AddUniqueIndex && colPlan.Target is not null)
                {
                    await CreateUniqueIndexAsync(db, plan.PhysicalName, colPlan.Target.Code);
                }
            }

            if (plan.Role == LcTableRole.Header && plan.HasAuditColumns)
            {
                await EnsureAuditColumnsExistAsync(db, plan.PhysicalName);
            }

            return;
        }

        // 重建路径：建临时表 -> 迁移数据 -> 删旧表 -> 重命名临时表 -> 重建唯一索引
        await RebuildTableAsync(db, plan);
    }

    private static async Task EnsureAuditColumnsExistAsync(ISqlSugarClient db, string physicalName)
    {
        var existingCols = db.DbMaintenance
            .GetColumnInfosByTableName(physicalName, false)
            .Select(c => c.DbColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!existingCols.Contains("doc_status"))
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent("doc_status")} INTEGER NOT NULL DEFAULT 0");
        }

        if (!existingCols.Contains("confirmed_by"))
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent("confirmed_by")} INTEGER NULL");
        }

        if (!existingCols.Contains("confirmed_at"))
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent("confirmed_at")} DATETIME NULL");
        }

        if (!existingCols.Contains("audited_by"))
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent("audited_by")} INTEGER NULL");
        }

        if (!existingCols.Contains("audited_at"))
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE {QuoteIdent(physicalName)} ADD COLUMN {QuoteIdent("audited_at")} DATETIME NULL");
        }
    }

    private static async Task RebuildTableAsync(ISqlSugarClient db, TableDdlPlan plan)
    {
        var physicalName = plan.PhysicalName;
        var tempTableName = $"{physicalName}__tmp_{Guid.NewGuid():N}";

        var targetPhysicalColumns = new List<CompiledColumnMeta>();
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var colPlan in plan.Columns)
        {
            if (colPlan.Target is not null && seenCodes.Add(colPlan.Target.Code))
            {
                targetPhysicalColumns.Add(colPlan.Target);
            }
            else if (colPlan.Target is null && colPlan.Existing is not null && seenCodes.Add(colPlan.Existing.Code))
            {
                var existing = colPlan.Existing;
                targetPhysicalColumns.Add(new CompiledColumnMeta(
                    Code: existing.Code,
                    Name: existing.Name,
                    DataType: existing.DataType,
                    Length: existing.Length,
                    Precision: existing.Precision,
                    Scale: existing.Scale,
                    Required: false,
                    Unique: false,
                    DefaultValue: existing.DefaultValue,
                    DictCode: existing.DictCode,
                    Sort: existing.Sort));
            }
        }

        var oldColumnNames = db.DbMaintenance
            .GetColumnInfosByTableName(physicalName, false)
            .Select(c => c.DbColumnName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var keepAuditColumns = plan.HasAuditColumns || oldColumnNames.Contains("doc_status");

        var tempType = DynamicTypeBuilderHelper.BuildEntityType(
            db,
            tempTableName,
            plan.Role,
            targetPhysicalColumns,
            keepAuditColumns);

        db.CodeFirst.InitTables(tempType);

        var destColumns = new List<string>();
        var selectExpressions = new List<string>();

        foreach (var sysCol in GetSystemColumnNames(plan.Role, keepAuditColumns))
        {
            if (oldColumnNames.Contains(sysCol))
            {
                destColumns.Add(QuoteIdent(sysCol));
                selectExpressions.Add(QuoteIdent(sysCol));
            }
            else if (sysCol == "row_version")
            {
                destColumns.Add(QuoteIdent(sysCol));
                selectExpressions.Add("1");
            }
            else if (sysCol == "doc_status")
            {
                destColumns.Add(QuoteIdent(sysCol));
                selectExpressions.Add("0");
            }
        }

        var planByCode = plan.Columns
            .Where(c => c.Target is not null || c.Existing is not null)
            .ToDictionary(
                c => c.Target?.Code ?? c.Existing!.Code,
                StringComparer.OrdinalIgnoreCase);

        foreach (var col in targetPhysicalColumns)
        {
            var quotedCol = QuoteIdent(col.Code);

            if (oldColumnNames.Contains(col.Code))
            {
                destColumns.Add(quotedCol);
                planByCode.TryGetValue(col.Code, out var colPlan);

                var typeChanged = colPlan?.Existing is not null
                    && colPlan.Target is not null
                    && !string.Equals(colPlan.Existing.DataType, colPlan.Target.DataType, StringComparison.Ordinal);

                var expr = typeChanged
                    ? BuildCastExpression(quotedCol, col.DataType)
                    : quotedCol;

                if (col.Required && !string.IsNullOrEmpty(col.DefaultValue))
                {
                    var fallbackLiteral = FormatSqlLiteral(col.DataType, col.DefaultValue);
                    if (fallbackLiteral is not null)
                        expr = $"COALESCE({expr}, {fallbackLiteral})";
                }

                selectExpressions.Add(expr);
            }
            else if (col.Required)
            {
                destColumns.Add(quotedCol);
                var defaultLit = FormatSqlLiteral(col.DataType, col.DefaultValue) ?? ZeroDefaultLiteral(col.DataType);
                selectExpressions.Add(defaultLit);
            }
        }

        var copySql =
            $"INSERT INTO {QuoteIdent(tempTableName)} ({string.Join(", ", destColumns)}) " +
            $"SELECT {string.Join(", ", selectExpressions)} FROM {QuoteIdent(physicalName)}";

        try
        {
            await db.Ado.ExecuteCommandAsync(copySql);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new BizException("现有数据存在空值或约束冲突，无法完成表结构变更");
        }

        db.DbMaintenance.DropTable(physicalName);
        db.DbMaintenance.RenameTable(tempTableName, physicalName);

        foreach (var colPlan in plan.Columns)
        {
            if (colPlan.Target is not null && colPlan.Target.Unique)
            {
                await CreateUniqueIndexAsync(db, physicalName, colPlan.Target.Code);
            }
        }
    }

    private static IEnumerable<string> GetSystemColumnNames(int role, bool hasAuditColumns)
    {
        yield return "id";
        yield return "tenant_id";
        yield return "org_id";
        yield return "created_by";
        yield return "created_at";
        yield return "updated_by";
        yield return "updated_at";
        yield return "is_deleted";
        yield return "row_version";

        if (role == LcTableRole.Header && hasAuditColumns)
        {
            yield return "doc_status";
            yield return "confirmed_by";
            yield return "confirmed_at";
            yield return "audited_by";
            yield return "audited_at";
        }

        if (role == LcTableRole.Detail)
        {
            yield return "header_id";
            yield return "sort";
        }
    }

    private static async Task CreateUniqueIndexAsync(ISqlSugarClient db, string physicalName, string columnCode)
    {
        var indexName = BuildUniqueIndexName(physicalName, columnCode);
        var sql =
            $"CREATE UNIQUE INDEX IF NOT EXISTS {QuoteIdent(indexName)} " +
            $"ON {QuoteIdent(physicalName)} ({QuoteIdent("tenant_id")}, {QuoteIdent(columnCode)}) " +
            $"WHERE {QuoteIdent("is_deleted")} = 0";

        try
        {
            await db.Ado.ExecuteCommandAsync(sql);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            throw new BizException($"字段 '{columnCode}' 存在重复数据，无法创建唯一约束");
        }
    }

    private static async Task DropUniqueIndexAsync(ISqlSugarClient db, string physicalName, string columnCode)
    {
        var indexName = BuildUniqueIndexName(physicalName, columnCode);
        await db.Ado.ExecuteCommandAsync($"DROP INDEX IF EXISTS {QuoteIdent(indexName)}");
    }

    private static string BuildUniqueIndexName(string physicalName, string columnCode)
        => $"uq_{physicalName}_{columnCode}";

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";

    private static string BuildCastExpression(string quotedCol, string targetDataType)
        => targetDataType switch
        {
            "int" => $"CAST({quotedCol} AS INTEGER)",
            "decimal" => $"CAST({quotedCol} AS NUMERIC)",
            "bool" => $"CASE WHEN {quotedCol} IN (1, '1', 'true', 'TRUE') THEN 1 ELSE 0 END",
            "string" or "text" => $"CAST({quotedCol} AS TEXT)",
            _ => quotedCol
        };

    private static string? FormatSqlLiteral(string dataType, string? raw)
    {
        if (raw is null)
            return null;

        return dataType switch
        {
            "int" => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                ? i.ToString(CultureInfo.InvariantCulture)
                : null,
            "decimal" => decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
                ? d.ToString(CultureInfo.InvariantCulture)
                : null,
            "bool" => raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1" ? "1" : "0",
            _ => $"'{raw.Replace("'", "''")}'"
        };
    }

    private static string ZeroDefaultLiteral(string dataType)
        => dataType switch
        {
            "int" or "decimal" or "bool" => "0",
            "date" or "datetime" => "'1970-01-01 00:00:00'",
            _ => "''"
        };
}
