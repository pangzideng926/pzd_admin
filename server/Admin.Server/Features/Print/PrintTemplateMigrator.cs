using System.Text.Json;
using System.Text.Json.Nodes;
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

            await PatchSeededBarcodeLabelLayoutAsync(db, ct);

            return addedColumns;
        }
    }

    private static bool TryGetDouble(JsonNode? node, out double value)
    {
        if (node is JsonValue jv && jv.TryGetValue<double>(out value))
            return true;
        value = 0d;
        return false;
    }

    private static bool IsBarcodeElement(JsonObject el)
    {
        var elType = el["printElementType"]?["type"]?.ToString();
        if (string.Equals(elType, "barcode", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var textType = el["options"]?["textType"]?.ToString();
        return string.Equals(textType, "barcode", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task PatchSeededBarcodeLabelLayoutAsync(ISqlSugarClient db, CancellationToken ct)
    {
        var templates = await db.Queryable<PrintTemplate>()
            .Where(t => !t.IsDeleted && (t.Code == "bc_unit_label" || t.Code == "bc_lot_label"))
            .ToListAsync(ct);

        foreach (var template in templates)
        {
            if (string.IsNullOrWhiteSpace(template.TemplateJson))
            {
                continue;
            }

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(template.TemplateJson);
            }
            catch (JsonException)
            {
                continue;
            }

            if (root?["panels"] is not JsonArray panels)
            {
                continue;
            }

            var modified = false;
            foreach (var panel in panels.OfType<JsonObject>())
            {
                if (panel["printElements"] is not JsonArray elements)
                {
                    continue;
                }

                var hasLegacyBarcode = elements.OfType<JsonObject>().Any(el =>
                    IsBarcodeElement(el)
                    && TryGetDouble(el["options"]?["top"], out var bTop) && bTop == 106d
                    && TryGetDouble(el["options"]?["height"], out var bHeight) && bHeight == 28d);

                if (!hasLegacyBarcode)
                {
                    continue;
                }

                foreach (var el in elements.OfType<JsonObject>())
                {
                    if (el["options"] is not JsonObject opts)
                    {
                        continue;
                    }

                    if (!TryGetDouble(opts["top"], out var top) || !TryGetDouble(opts["height"], out var height))
                    {
                        continue;
                    }

                    if (IsBarcodeElement(el) && top == 106d && height == 28d)
                    {
                        opts["top"] = 98;
                        opts["height"] = 36;
                        modified = true;
                    }
                    else if (top == 88d && height == 16d)
                    {
                        opts["top"] = 84;
                        opts["height"] = 14;
                        modified = true;
                    }
                    else if (top == 70d && height == 16d)
                    {
                        opts["top"] = 68;
                        opts["height"] = 15;
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                var updatedJson = root.ToJsonString();
                await db.Updateable<PrintTemplate>()
                    .SetColumns(t => t.TemplateJson == updatedJson)
                    .Where(t => t.Id == template.Id)
                    .ExecuteCommandAsync(ct);
            }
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
