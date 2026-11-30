using System.Text;
using Admin.Framework.Persistence;
using Admin.Server.Features.LowCode.Designs;
using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Ddl;

/// <summary>
/// Base class for dynamically emitted low-code main table entities.
/// <para>
/// Verified against SqlSugar 5.1.4.221 (Spec Section 12 risk check):
/// <c>DynamicBuilder.CreateProperty</c> emits non-virtual property getters/setters, so passing
/// <c>interfaces: [typeof(IOrgScoped)]</c> directly throws <c>TypeLoadException</c>
/// ("Method 'get_OrgId' ... does not have an implementation").
/// Inheriting from <see cref="LowCodeDynamicEntityBase"/> (which implements <see cref="EntityBase"/>
/// and <see cref="IOrgScoped"/> directly) causes <c>DynamicBuilder</c> types to inherit
/// <see cref="ISoftDelete"/>, <see cref="ITenantScoped"/>, and <see cref="IOrgScoped"/>, and
/// SqlSugar's global <c>QueryFilter.AddTableFilter</c> automatically applies all three filters on
/// <c>db.QueryableByObject(dynType)</c>.
/// </para>
/// </summary>
public abstract class LowCodeDynamicEntityBase : EntityBase, IOrgScoped
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }
}

/// <summary>
/// Base class for dynamically emitted low-code detail (sub-table) entities.
/// Includes <c>main_id</c> and <c>sort</c> in addition to <see cref="LowCodeDynamicEntityBase"/> system columns.
/// </summary>
public abstract class LowCodeDetailDynamicEntityBase : LowCodeDynamicEntityBase
{
    [SugarColumn(ColumnName = "main_id")]
    public long MainId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }
}

public static class DynamicTypeBuilderHelper
{
    public static Type BuildEntityType(
        ISqlSugarClient db,
        string physicalName,
        int role,
        IReadOnlyList<CompiledColumnMeta> columns,
        string? classNameSuffix = null)
    {
        var baseType = role == LcTableRole.Detail
            ? typeof(LowCodeDetailDynamicEntityBase)
            : typeof(LowCodeDynamicEntityBase);

        var suffix = string.IsNullOrWhiteSpace(classNameSuffix)
            ? Guid.NewGuid().ToString("N")
            : classNameSuffix;

        var className = $"LcDyn_{physicalName}_{suffix}";
        var builder = db.DynamicBuilder()
            .CreateClass(
                entityName: className,
                table: new SugarTable(physicalName),
                baseType: baseType)
            .WithCache(false);

        foreach (var col in columns)
        {
            var (clrType, sugarCol) = ToClrAndSugarColumn(col);
            builder.CreateProperty(ToPascalCase(col.Code), clrType, sugarCol);
        }

        return builder.BuilderType();
    }

    public static Type BuildEntityType(
        ISqlSugarClient db,
        LcTable table,
        IReadOnlyList<LcColumn> columns,
        string? classNameSuffix = null)
    {
        var compiledCols = columns
            .Where(c => c.Status == LcMetaStatus.Active)
            .OrderBy(c => c.Sort)
            .Select(ToCompiledColumn)
            .ToArray();

        return BuildEntityType(db, table.PhysicalName, table.Role, compiledCols, classNameSuffix);
    }

    public static CompiledColumnMeta ToCompiledColumn(LcColumn col) => new(
        Code: col.Code,
        Name: col.Name,
        DataType: col.DataType,
        Length: col.Length,
        Precision: col.Precision,
        Scale: col.Scale,
        Required: col.Required,
        Unique: col.Unique,
        DefaultValue: col.DefaultValue,
        DictCode: col.DictCode,
        Sort: col.Sort);

    public static (Type ClrType, SugarColumn SugarColumn) ToClrAndSugarColumn(CompiledColumnMeta col)
    {
        var nullable = !col.Required;
        var sugarCol = new SugarColumn
        {
            ColumnName = col.Code,
            IsNullable = nullable
        };

        Type clrType;
        switch (col.DataType)
        {
            case "string":
                clrType = typeof(string);
                sugarCol.Length = col.Length ?? 200;
                break;
            case "text":
                clrType = typeof(string);
                sugarCol.ColumnDataType = "text";
                break;
            case "dict":
                clrType = typeof(string);
                sugarCol.Length = col.Length ?? 64;
                break;
            case "int":
                clrType = nullable ? typeof(int?) : typeof(int);
                break;
            case "decimal":
                clrType = nullable ? typeof(decimal?) : typeof(decimal);
                sugarCol.Length = col.Precision ?? 18;
                sugarCol.DecimalDigits = col.Scale ?? 2;
                break;
            case "date":
                clrType = nullable ? typeof(DateTime?) : typeof(DateTime);
                sugarCol.ColumnDataType = "date";
                break;
            case "datetime":
                clrType = nullable ? typeof(DateTime?) : typeof(DateTime);
                break;
            case "bool":
                clrType = nullable ? typeof(bool?) : typeof(bool);
                break;
            default:
                clrType = typeof(string);
                sugarCol.Length = 200;
                break;
        }

        return (clrType, sugarCol);
    }

    public static DbColumnInfo ToDbColumnInfo(CompiledColumnMeta col)
    {
        var info = new DbColumnInfo
        {
            DbColumnName = col.Code,
            PropertyName = ToPascalCase(col.Code),
            IsNullable = !col.Required
        };

        switch (col.DataType)
        {
            case "string":
                info.DataType = "varchar";
                info.Length = col.Length ?? 200;
                info.PropertyType = typeof(string);
                break;
            case "text":
                info.DataType = "text";
                info.PropertyType = typeof(string);
                break;
            case "dict":
                info.DataType = "varchar";
                info.Length = col.Length ?? 64;
                info.PropertyType = typeof(string);
                break;
            case "int":
                info.DataType = "integer";
                info.PropertyType = col.Required ? typeof(int) : typeof(int?);
                break;
            case "decimal":
                info.DataType = "decimal";
                info.Length = col.Precision ?? 18;
                info.DecimalDigits = col.Scale ?? 2;
                info.Scale = col.Scale ?? 2;
                info.PropertyType = col.Required ? typeof(decimal) : typeof(decimal?);
                break;
            case "date":
                info.DataType = "date";
                info.PropertyType = col.Required ? typeof(DateTime) : typeof(DateTime?);
                break;
            case "datetime":
                info.DataType = "datetime";
                info.PropertyType = col.Required ? typeof(DateTime) : typeof(DateTime?);
                break;
            case "bool":
                info.DataType = "bit";
                info.PropertyType = col.Required ? typeof(bool) : typeof(bool?);
                break;
            default:
                info.DataType = "varchar";
                info.Length = 200;
                info.PropertyType = typeof(string);
                break;
        }

        return info;
    }

    public static string ToPascalCase(string snakeCase)
    {
        if (string.IsNullOrWhiteSpace(snakeCase))
            return string.Empty;

        var sb = new StringBuilder(snakeCase.Length);
        var upperNext = true;
        foreach (var ch in snakeCase)
        {
            if (ch == '_')
            {
                upperNext = true;
                continue;
            }

            sb.Append(upperNext ? char.ToUpperInvariant(ch) : ch);
            upperNext = false;
        }

        return sb.ToString();
    }
}
