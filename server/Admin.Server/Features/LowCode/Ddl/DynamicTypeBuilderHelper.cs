using System.Text;
using Admin.Framework.Persistence;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Ddl;

/// <summary>
/// 动态低代码实体基类（包含租户、软删除、机构数据权限、乐观锁版本号 <c>version</c> 与执行进度 <c>progress</c>）。
/// <para>
/// SqlSugar 5.1.4.221 <c>DynamicBuilder.CreateProperty</c> 会生成非虚访问器，
/// 通过基类直接实现 <see cref="EntityBase"/> 与 <see cref="IOrgScoped"/> 可原生接入全局查询过滤器。
/// </para>
/// </summary>
public abstract class LowCodeDynamicEntityBase : EntityBase, IOrgScoped
{
    [SugarColumn(ColumnName = "org_id")]
    public long OrgId { get; set; }

    [SugarColumn(ColumnName = "version")]
    public int Version { get; set; } = 1;

    [SugarColumn(ColumnName = "progress")]
    public int Progress { get; set; }
}

/// <summary>
/// 启用审核或单据流转时的单头动态实体基类。
/// 在基础系统列之外注入 <c>doc_status</c>、<c>confirmed_by/at</c>、<c>audited_by/at</c>、<c>closed_by/at</c> 与 <c>no_source</c>。
/// </summary>
public abstract class LowCodeAuditHeaderDynamicEntityBase : LowCodeDynamicEntityBase
{
    [SugarColumn(ColumnName = "doc_status")]
    public int DocStatus { get; set; }

    [SugarColumn(ColumnName = "confirmed_by", IsNullable = true)]
    public long? ConfirmedBy { get; set; }

    [SugarColumn(ColumnName = "confirmed_at", IsNullable = true)]
    public DateTime? ConfirmedAt { get; set; }

    [SugarColumn(ColumnName = "audited_by", IsNullable = true)]
    public long? AuditedBy { get; set; }

    [SugarColumn(ColumnName = "audited_at", IsNullable = true)]
    public DateTime? AuditedAt { get; set; }

    [SugarColumn(ColumnName = "closed_by", IsNullable = true)]
    public long? ClosedBy { get; set; }

    [SugarColumn(ColumnName = "closed_at", IsNullable = true)]
    public DateTime? ClosedAt { get; set; }

    [SugarColumn(ColumnName = "no_source")]
    public bool NoSource { get; set; }
}

/// <summary>
/// 低代码明细表动态实体基类，包含 <c>header_id</c> 与 <c>sort</c> 系统列。
/// </summary>
public abstract class LowCodeDetailDynamicEntityBase : LowCodeDynamicEntityBase
{
    [SugarColumn(ColumnName = "header_id")]
    public long HeaderId { get; set; }

    [SugarColumn(ColumnName = "sort")]
    public int Sort { get; set; }
}

/// <summary>
/// SqlSugar 动态实体类型构建辅助类。
/// </summary>
public static class DynamicTypeBuilderHelper
{
    /// <summary>
    /// 解析字段对应的物理列名：扩展字段固定加上 <c>ext_</c> 前缀（若已带 <c>ext_</c> 前缀则不重复拼接）。
    /// </summary>
    public static string ToPhysicalColumnName(string code, bool isExtension)
    {
        var trimmed = code?.Trim() ?? string.Empty;
        if (!isExtension || string.IsNullOrEmpty(trimmed))
        {
            return trimmed;
        }

        return trimmed.StartsWith("ext_", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"ext_{trimmed}";
    }
    /// <summary>根据物理表名、角色、是否包含审核列与列定义构建动态 CLR 类型。</summary>
    public static Type BuildEntityType(
        ISqlSugarClient db,
        string physicalName,
        int role,
        IReadOnlyList<CompiledColumnMeta> columns,
        bool hasAuditColumns = false,
        string? classNameSuffix = null)
    {
        var baseType = role == LcTableRole.Detail
            ? typeof(LowCodeDetailDynamicEntityBase)
            : (hasAuditColumns ? typeof(LowCodeAuditHeaderDynamicEntityBase) : typeof(LowCodeDynamicEntityBase));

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

    /// <summary>根据元数据实体构建动态 CLR 类型（仅包含启用列）。</summary>
    public static Type BuildEntityType(
        ISqlSugarClient db,
        LcTable table,
        IReadOnlyList<LcColumn> columns,
        bool hasAuditColumns = false,
        string? classNameSuffix = null)
    {
        var compiledCols = columns
            .Where(c => c.Status == LcMetaStatus.Active)
            .OrderBy(c => c.Sort)
            .Select(ToCompiledColumn)
            .ToArray();

        return BuildEntityType(db, table.PhysicalName, table.Role, compiledCols, hasAuditColumns, classNameSuffix);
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
