using System.Data;
using System.Globalization;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Rules;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Extensibility;

/// <summary>
/// 采购订单内置示例处理器：保存前规范化文本并校验业务金额非负。
/// </summary>
public sealed class PurchaseOrderPageHandler : IPageHandler
{
    public string PageCode => "purchase_order";
    public string Description => "采购订单内置处理器：规范化供应商编码并校验采购总额非负";

    public Task BeforeSaveAsync(PageSaveContext context, CancellationToken ct = default)
    {
        if (context.HeaderValues.TryGetValue("supplier_code", out var supObj) && supObj is string supStr)
        {
            context.HeaderValues["supplier_code"] = supStr.Trim();
        }

        if (context.HeaderValues.TryGetValue("amount", out var amtObj) && amtObj is decimal amt && amt < 0m)
        {
            throw new BizException("采购总额不能为负数", 400, 400);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 全局内置自定义操作：按已发布的 compute 规则重新计算选中单据的明细与单头汇总字段。
/// </summary>
public sealed class RecalculatePageAction(ILowCodeRuleEngine ruleEngine) : IPageAction
{
    public string Code => "recalculate";
    public string Label => "重新计算";
    public string PageCode => "*";
    public string Description => "按页面已发布的计算规则重新计算选中单据的明细与单头字段";

    public async Task<object?> ExecuteAsync(PageActionContext context, CancellationToken ct = default)
    {
        if (context.Records.Count == 0)
            throw new BizException("请选择需要重新计算的单据", 400, 400);

        var headerFields = context.Config.Header?.Fields ?? [];
        var detailConfigs = context.Config.Details ?? [];
        var now = DateTime.UtcNow;
        var updatedIds = new List<string>(context.Records.Count);

        foreach (var rawHeader in context.Records)
        {
            var headerId = Convert.ToInt64(rawHeader["id"], CultureInfo.InvariantCulture);
            var version = ReadRecordVersion(rawHeader);

            var headerValues = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var f in headerFields)
            {
                rawHeader.TryGetValue(f.Code, out var rawVal);
                headerValues[f.Code] = ReadRawValue(rawVal, f);
            }

            var detailRowsByCode = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
            var rawDetailsByCode = new Dictionary<string, List<(long Id, Dictionary<string, object?> Raw)>>(StringComparer.Ordinal);

            foreach (var detail in detailConfigs)
            {
                var detailTableName = $"lc_{context.PageCode}_{detail.Code}";
                var sql =
                    $"SELECT * FROM {QuoteIdent(detailTableName)} " +
                    "WHERE \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 " +
                    "ORDER BY \"sort\" ASC, \"id\" ASC";
                var table = await context.Db.Ado.GetDataTableAsync(sql, new[]
                {
                    new SugarParameter("@headerId", headerId),
                    new SugarParameter("@tenantId", context.TenantId)
                });

                var typedRows = new List<Dictionary<string, object?>>(table.Rows.Count);
                var rawRows = new List<(long Id, Dictionary<string, object?> Raw)>(table.Rows.Count);

                foreach (DataRow dr in table.Rows)
                {
                    var rawDict = DataRowToDictionary(dr);
                    var dId = Convert.ToInt64(rawDict["id"], CultureInfo.InvariantCulture);
                    var typed = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (var df in detail.Fields ?? [])
                    {
                        rawDict.TryGetValue(df.Code, out var rawCell);
                        typed[df.Code] = ReadRawValue(rawCell, df);
                    }

                    typedRows.Add(typed);
                    rawRows.Add((dId, rawDict));
                }

                detailRowsByCode[detail.Code] = typedRows;
                rawDetailsByCode[detail.Code] = rawRows;
            }

            // 重新执行计算规则
            ruleEngine.ApplyComputeRules(context.Config, headerValues, detailRowsByCode);

            // 回写明细行计算结果
            foreach (var detail in detailConfigs)
            {
                var detailTableName = $"lc_{context.PageCode}_{detail.Code}";
                var detailFields = detail.Fields ?? [];
                if (detailFields.Count == 0)
                    continue;

                var typedRows = detailRowsByCode[detail.Code];
                var rawRows = rawDetailsByCode[detail.Code];
                for (var i = 0; i < typedRows.Count; i++)
                {
                    var (detailId, beforeDetail) = rawRows[i];
                    var afterVals = typedRows[i];

                    var setClauses = new List<string>
                    {
                        "\"updated_by\" = @updatedBy",
                        "\"updated_at\" = @updatedAt",
                        "\"version\" = \"version\" + 1"
                    };
                    var pars = new List<SugarParameter>
                    {
                        new("@updatedBy", context.UserId),
                        new("@updatedAt", now),
                        new("@detailId", detailId),
                        new("@headerId", headerId),
                        new("@tenantId", context.TenantId)
                    };

                    var idx = 0;
                    foreach (var df in detailFields)
                    {
                        var pName = $"@dcol_{idx++}";
                        setClauses.Add($"{QuoteIdent(df.Code)} = {pName}");
                        pars.Add(new SugarParameter(pName, afterVals.GetValueOrDefault(df.Code) ?? DBNull.Value));
                    }

                    var updateDetailSql =
                        $"UPDATE {QuoteIdent(detailTableName)} SET {string.Join(", ", setClauses)} " +
                        "WHERE \"id\" = @detailId AND \"header_id\" = @headerId AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0";
                    await context.Db.Ado.ExecuteCommandAsync(updateDetailSql, pars.ToArray());

                    var afterDetail = new Dictionary<string, object?>(beforeDetail, StringComparer.Ordinal)
                    {
                        ["updated_by"] = context.UserId,
                        ["updated_at"] = now,
                        ["version"] = ReadRecordVersion(beforeDetail) + 1
                    };
                    foreach (var df in detailFields)
                    {
                        afterDetail[df.Code] = afterVals.GetValueOrDefault(df.Code);
                    }

                    context.AddDiffLog(BuildDiffLog(
                        context,
                        detailTableName,
                        detailId.ToString(CultureInfo.InvariantCulture),
                        beforeDetail,
                        afterDetail,
                        now));
                }
            }

            // 回写单头计算结果并递增乐观锁版本号
            var headerTableName = $"lc_{context.PageCode}";
            var headerSetClauses = new List<string>
            {
                "\"updated_by\" = @updatedBy",
                "\"updated_at\" = @updatedAt",
                "\"version\" = \"version\" + 1"
            };
            var hPars = new List<SugarParameter>
            {
                new("@updatedBy", context.UserId),
                new("@updatedAt", now),
                new("@id", headerId),
                new("@tenantId", context.TenantId),
                new("@version", version)
            };

            var hIdx = 0;
            foreach (var hf in headerFields)
            {
                var pName = $"@hcol_{hIdx++}";
                headerSetClauses.Add($"{QuoteIdent(hf.Code)} = {pName}");
                hPars.Add(new SugarParameter(pName, headerValues.GetValueOrDefault(hf.Code) ?? DBNull.Value));
            }

            var updateHeaderSql =
                $"UPDATE {QuoteIdent(headerTableName)} SET {string.Join(", ", headerSetClauses)} " +
                "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"version\" = @version";
            var affected = await context.Db.Ado.ExecuteCommandAsync(updateHeaderSql, hPars.ToArray());
            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }

            var afterHeader = new Dictionary<string, object?>(rawHeader, StringComparer.Ordinal)
            {
                ["updated_by"] = context.UserId,
                ["updated_at"] = now,
                ["version"] = version + 1
            };
            foreach (var hf in headerFields)
            {
                afterHeader[hf.Code] = headerValues.GetValueOrDefault(hf.Code);
            }

            context.AddDiffLog(BuildDiffLog(
                context,
                headerTableName,
                headerId.ToString(CultureInfo.InvariantCulture),
                rawHeader,
                afterHeader,
                now));

            updatedIds.Add(headerId.ToString(CultureInfo.InvariantCulture));
        }

        return new { recalculatedCount = updatedIds.Count, ids = updatedIds };
    }

    private static object? ReadRawValue(object? rawVal, FieldConfig field)
    {
        if (rawVal is null or DBNull)
            return null;

        return field.DataType switch
        {
            "int" => Convert.ToInt32(rawVal, CultureInfo.InvariantCulture),
            "decimal" => Convert.ToDecimal(rawVal, CultureInfo.InvariantCulture),
            "bool" => rawVal switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1",
                _ => Convert.ToInt64(rawVal, CultureInfo.InvariantCulture) != 0
            },
            "date" => ConvertToUtcDateTime(rawVal)?.Date,
            "datetime" => ConvertToUtcDateTime(rawVal),
            _ => Convert.ToString(rawVal, CultureInfo.InvariantCulture)
        };
    }

    private static DateTime? ConvertToUtcDateTime(object? rawVal)
    {
        if (rawVal is null or DBNull)
            return null;
        if (rawVal is DateTime dt)
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        var s = Convert.ToString(rawVal, CultureInfo.InvariantCulture);
        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;
    }

    private static Dictionary<string, object?> DataRowToDictionary(DataRow row)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DataColumn col in row.Table.Columns)
        {
            var val = row[col];
            dict[col.ColumnName] = val is DBNull ? null : val;
        }
        return dict;
    }

    private static DiffLogEntry BuildDiffLog(
        PageActionContext ctx,
        string tableName,
        string pk,
        IReadOnlyDictionary<string, object?> beforeDict,
        IReadOnlyDictionary<string, object?> afterDict,
        DateTime now) => new()
        {
            TenantId = ctx.TenantId,
            TableName = tableName,
            PrimaryKey = pk,
            DiffType = "Update",
            BeforeJson = LogSanitizer.SanitizeDictionary(beforeDict),
            AfterJson = LogSanitizer.SanitizeDictionary(afterDict),
            OperatorId = ctx.UserId,
            OperatorAccount = ctx.OperatorAccount,
            CreatedAt = now
        };

    private static int ReadRecordVersion(IReadOnlyDictionary<string, object?> row)
    {
        if (row.TryGetValue("version", out var ver) && ver is not null and not DBNull)
            return Convert.ToInt32(ver, CultureInfo.InvariantCulture);

        if (row.TryGetValue("row_version", out var legacyVer) && legacyVer is not null and not DBNull)
            return Convert.ToInt32(legacyVer, CultureInfo.InvariantCulture);

        return 1;
    }

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";
}

/// <summary>
/// 全局内置自定义操作：将选中单据标记为加急（更新 is_urgent 或 priority 字段）。
/// </summary>
public sealed class MarkUrgentPageAction : IPageAction
{
    public string Code => "mark_urgent";
    public string Label => "标记加急";
    public string PageCode => "*";
    public string Description => "将选中单据标记为加急状态（写入 is_urgent 或 priority 字段）";

    public async Task<object?> ExecuteAsync(PageActionContext context, CancellationToken ct = default)
    {
        if (context.Records.Count == 0)
            throw new BizException("请选择要标记加急的单据", 400, 400);

        var headerFields = context.Config.Header?.Fields ?? [];
        var urgentBoolField = headerFields.FirstOrDefault(f =>
            string.Equals(f.Code, "is_urgent", StringComparison.OrdinalIgnoreCase) && f.DataType == "bool");
        var priorityField = headerFields.FirstOrDefault(f =>
            string.Equals(f.Code, "priority", StringComparison.OrdinalIgnoreCase));

        if (urgentBoolField is null && priorityField is null)
        {
            throw new BizException("当前页面未配置 is_urgent 或 priority 字段，无法标记加急", 400, 400);
        }

        var targetCol = urgentBoolField?.Code ?? priorityField!.Code;
        object targetVal = urgentBoolField is not null ? true : "high";
        var now = DateTime.UtcNow;
        var tableName = $"lc_{context.PageCode}";
        var updatedIds = new List<string>(context.Records.Count);

        foreach (var rawHeader in context.Records)
        {
            var id = Convert.ToInt64(rawHeader["id"], CultureInfo.InvariantCulture);
            var version = ReadRecordVersion(rawHeader);

            var sql =
                $"UPDATE {QuoteIdent(tableName)} " +
                $"SET {QuoteIdent(targetCol)} = @val, \"updated_by\" = @updatedBy, \"updated_at\" = @updatedAt, \"version\" = \"version\" + 1 " +
                "WHERE \"id\" = @id AND \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"version\" = @version";

            var affected = await context.Db.Ado.ExecuteCommandAsync(sql, new[]
            {
                new SugarParameter("@val", targetVal),
                new SugarParameter("@updatedBy", context.UserId),
                new SugarParameter("@updatedAt", now),
                new SugarParameter("@id", id),
                new SugarParameter("@tenantId", context.TenantId),
                new SugarParameter("@version", version)
            });

            if (affected == 0)
            {
                throw new BizException("数据已被他人修改，请刷新后重试", 409, 409);
            }

            var afterHeader = new Dictionary<string, object?>(rawHeader, StringComparer.Ordinal)
            {
                [targetCol] = targetVal,
                ["updated_by"] = context.UserId,
                ["updated_at"] = now,
                ["version"] = version + 1
            };

            context.AddDiffLog(new DiffLogEntry
            {
                TenantId = context.TenantId,
                TableName = tableName,
                PrimaryKey = id.ToString(CultureInfo.InvariantCulture),
                DiffType = "Update",
                BeforeJson = LogSanitizer.SanitizeDictionary(rawHeader),
                AfterJson = LogSanitizer.SanitizeDictionary(afterHeader),
                OperatorId = context.UserId,
                OperatorAccount = context.OperatorAccount,
                CreatedAt = now
            });

            updatedIds.Add(id.ToString(CultureInfo.InvariantCulture));
        }

        return new { markedCount = updatedIds.Count, ids = updatedIds };
    }

    private static int ReadRecordVersion(IReadOnlyDictionary<string, object?> row)
    {
        if (row.TryGetValue("version", out var ver) && ver is not null and not DBNull)
            return Convert.ToInt32(ver, CultureInfo.InvariantCulture);

        if (row.TryGetValue("row_version", out var legacyVer) && legacyVer is not null and not DBNull)
            return Convert.ToInt32(legacyVer, CultureInfo.InvariantCulture);

        return 1;
    }

    private static string QuoteIdent(string ident)
        => $"\"{ident.Replace("\"", "\"\"")}\"";
}
