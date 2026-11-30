using System.Data;
using System.Globalization;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码列表 SQL 聚合汇总计算器（支持 sum / avg / count）。
/// </summary>
public sealed class LowCodeSummaryCalculator(ISqlSugarClient db) : ILowCodeSummaryService
{
    /// <summary>
    /// 按给定物理表、WHERE 子句及参数计算可见汇总字段的聚合值。
    /// </summary>
    public async Task<Dictionary<string, decimal?>> ComputeSummaryAsync(
        string physicalTable,
        string whereClause,
        IReadOnlyList<SugarParameter> parameters,
        IReadOnlyList<FieldConfig> visibleSummaryFields,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? physicalColumnMap = null)
    {
        ct.ThrowIfCancellationRequested();
        var result = new Dictionary<string, decimal?>(StringComparer.Ordinal);
        if (visibleSummaryFields.Count == 0)
            return result;

        var selectExprs = new List<string>(visibleSummaryFields.Count);
        var summaryFields = new List<FieldConfig>(visibleSummaryFields.Count);

        foreach (var field in visibleSummaryFields)
        {
            var summaryType = field.List?.Summary?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(summaryType))
                continue;

            var physCol = physicalColumnMap is not null && physicalColumnMap.TryGetValue(field.Code, out var mapped)
                ? mapped
                : field.Code;
            var quotedCol = QuoteIdent(physCol);
            var quotedAlias = QuoteIdent($"sum_{field.Code}");
            var expr = summaryType switch
            {
                "sum" => $"SUM({quotedCol}) AS {quotedAlias}",
                "avg" => $"AVG({quotedCol}) AS {quotedAlias}",
                "count" => $"COUNT({quotedCol}) AS {quotedAlias}",
                _ => throw new BizException($"不支持的汇总类型 '{field.List?.Summary}'")
            };

            selectExprs.Add(expr);
            summaryFields.Add(field);
        }

        if (selectExprs.Count == 0)
            return result;

        var quotedTable = NormalizeTableIdentifier(physicalTable);
        var sql = $"SELECT {string.Join(", ", selectExprs)} FROM {quotedTable} WHERE {whereClause}";
        var table = await db.Ado.GetDataTableAsync(sql, parameters.ToArray());

        if (table.Rows.Count == 0)
        {
            foreach (var field in summaryFields)
            {
                result[field.Code] = null;
            }
            return result;
        }

        var row = table.Rows[0];
        foreach (var field in summaryFields)
        {
            var rawVal = row[$"sum_{field.Code}"];
            result[field.Code] = rawVal is null or DBNull
                ? null
                : Convert.ToDecimal(rawVal, CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static string NormalizeTableIdentifier(string physicalTable)
    {
        var trimmed = physicalTable.Trim();
        if (trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2)
        {
            return trimmed;
        }

        return QuoteIdent(trimmed);
    }

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
