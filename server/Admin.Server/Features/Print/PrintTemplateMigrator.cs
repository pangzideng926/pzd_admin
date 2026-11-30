using Admin.Framework.Persistence;
using Admin.Server.Features.Print.Entities;
using SqlSugar;
using DbType = SqlSugar.DbType;

namespace Admin.Server.Features.Print;

/// <summary>
/// <c>print_template</c> 表结构幂等迁移器：
/// 为既有数据库补齐 <c>template_type</c> 与 <c>required_fields_json</c> 列。
/// </summary>
public static class PrintTemplateMigrator
{
    private const string TableName = "print_template";

    public static async Task<int> MigrateAsync(ISqlSugarClient db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ct.ThrowIfCancellationRequested();

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            if (!db.DbMaintenance.IsAnyTable(TableName, false))
            {
                return 0;
            }

            var existingColumns = db.DbMaintenance
                .GetColumnInfosByTableName(TableName, false)
                .Select(c => c.DbColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var addedColumns = 0;

            if (!existingColumns.Contains("template_type"))
            {
                await AddTemplateTypeColumnAsync(db);
                addedColumns++;
            }

            if (!existingColumns.Contains("required_fields_json"))
            {
                await AddRequiredFieldsColumnAsync(db);
                addedColumns++;
            }

            return addedColumns;
        }
    }

    private static async Task AddTemplateTypeColumnAsync(ISqlSugarClient db)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE \"{TableName}\" ADD COLUMN \"template_type\" VARCHAR(32) NOT NULL DEFAULT '{PrintTemplateTypes.Document}'");
            return;
        }

        db.DbMaintenance.AddColumn(TableName, new DbColumnInfo
        {
            DbColumnName = "template_type",
            PropertyName = nameof(PrintTemplate.TemplateType),
            DataType = "varchar",
            Length = 32,
            DefaultValue = $"'{PrintTemplateTypes.Document}'",
            IsNullable = false,
            PropertyType = typeof(string)
        });
    }

    private static async Task AddRequiredFieldsColumnAsync(ISqlSugarClient db)
    {
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await db.Ado.ExecuteCommandAsync(
                $"ALTER TABLE \"{TableName}\" ADD COLUMN \"required_fields_json\" TEXT NULL");
            return;
        }

        db.DbMaintenance.AddColumn(TableName, new DbColumnInfo
        {
            DbColumnName = "required_fields_json",
            PropertyName = nameof(PrintTemplate.RequiredFieldsJson),
            DataType = "text",
            IsNullable = true,
            PropertyType = typeof(string)
        });
    }
}
