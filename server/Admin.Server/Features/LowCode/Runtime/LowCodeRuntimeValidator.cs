using System.Globalization;
using System.Text.Json;
using Admin.Server.Features.LowCode.Entities;
using FluentValidation;
using FluentValidation.Results;

namespace Admin.Server.Features.LowCode.Runtime;

public sealed class ValidatedDetailRow
{
    public long? ExistingId { get; init; }
    public int Sort { get; init; }
    public Dictionary<string, object?> Values { get; init; } = new(StringComparer.Ordinal);
}

public sealed class ValidatedDetailTableSubmission
{
    public required LcTable Table { get; init; }
    public required IReadOnlyList<LcColumn> ActiveColumns { get; init; }
    public required IReadOnlyList<LcColumn> EditableColumns { get; init; }
    public required List<ValidatedDetailRow> Rows { get; init; }
    public required List<long> DeletedRowIds { get; init; }
    public bool IsReadOnlyOrHidden { get; init; }
}

public sealed class ValidatedRuntimeSubmission
{
    public required Dictionary<string, object?> MainValues { get; init; }
    public required IReadOnlyList<LcColumn> EditableMainColumns { get; init; }
    public required List<ValidatedDetailTableSubmission> DetailTables { get; init; }
}

public static class LowCodeRuntimeValidator
{
    public static async Task<ValidatedRuntimeSubmission> ValidateAndConvertAsync(
        IReadOnlyDictionary<string, JsonElement> payload,
        LcTable mainTable,
        IReadOnlyList<LcColumn> mainColumns,
        IReadOnlyList<(LcTable Table, IReadOnlyList<LcColumn> Columns)> detailTables,
        IReadOnlyDictionary<string, string> fieldPermissions,
        IReadOnlyDictionary<string, HashSet<string>> dictValuesByCode,
        Func<LcTable, LcColumn, object, IReadOnlyCollection<long>, CancellationToken, Task<bool>> existsUniqueAsync,
        long? existingMainId,
        IReadOnlyDictionary<long, HashSet<long>>? existingDetailIdsByTable,
        CancellationToken ct)
    {
        var failures = new List<ValidationFailure>();
        var isCreate = !existingMainId.HasValue;

        var mainValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        var editableMainColumns = new List<LcColumn>();

        foreach (var col in mainColumns)
        {
            var perm = ResolveMainFieldPermission(fieldPermissions, col.Code);
            if (perm is FieldPermissionMode.Hidden or FieldPermissionMode.ReadOnly)
            {
                if (isCreate)
                {
                    mainValues[col.Code] = ParseDefaultValueOrRequiredFallback(col);
                }
                continue;
            }

            editableMainColumns.Add(col);
            payload.TryGetValue(col.Code, out var rawElement);
            var hasKey = payload.ContainsKey(col.Code);

            var converted = ConvertAndValidateField(
                col.Code,
                col,
                hasKey ? rawElement : default,
                hasKey,
                dictValuesByCode,
                failures);

            mainValues[col.Code] = converted;

            if (col.Unique && converted is not null && !HasFailureForField(failures, col.Code))
            {
                var excludedIds = existingMainId.HasValue ? new[] { existingMainId.Value } : Array.Empty<long>();
                var duplicate = await existsUniqueAsync(mainTable, col, converted, excludedIds, ct);
                if (duplicate)
                {
                    failures.Add(new ValidationFailure(col.Code, $"{col.Name} '{converted}' 已存在"));
                }
            }
        }

        var detailSubmissions = new List<ValidatedDetailTableSubmission>(detailTables.Count);

        foreach (var (detailTable, detailCols) in detailTables)
        {
            var tablePerm = ResolveDetailTablePermission(fieldPermissions, detailTable.Code);
            var isTableLocked = tablePerm is FieldPermissionMode.Hidden or FieldPermissionMode.ReadOnly;

            var editableDetailCols = detailCols
                .Where(c => ResolveDetailColumnPermission(fieldPermissions, detailTable.Code, c.Code) == FieldPermissionMode.Editable)
                .ToList();

            var allColsReadOnlyOrHidden = detailCols.Count > 0 && editableDetailCols.Count == 0;
            if (isTableLocked || (!isCreate && allColsReadOnlyOrHidden && !payload.ContainsKey(detailTable.Code)))
            {
                detailSubmissions.Add(new ValidatedDetailTableSubmission
                {
                    Table = detailTable,
                    ActiveColumns = detailCols,
                    EditableColumns = editableDetailCols,
                    Rows = [],
                    DeletedRowIds = [],
                    IsReadOnlyOrHidden = true
                });
                continue;
            }

            var existingIdsForTable = existingDetailIdsByTable is not null &&
                                      existingDetailIdsByTable.TryGetValue(detailTable.Id, out var set)
                ? set
                : new HashSet<long>();

            var validatedRows = new List<ValidatedDetailRow>();
            var submittedExistingIds = new HashSet<long>();

            if (payload.TryGetValue(detailTable.Code, out var detailElement)
                && detailElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
            {
                if (detailElement.ValueKind != JsonValueKind.Array)
                {
                    failures.Add(new ValidationFailure(detailTable.Code, $"{detailTable.Name}必须为数组"));
                }
                else
                {
                    var rowIndex = 0;
                    foreach (var rowElement in detailElement.EnumerateArray())
                    {
                        var rowPrefix = $"{detailTable.Code}[{rowIndex}]";
                        if (rowElement.ValueKind != JsonValueKind.Object)
                        {
                            failures.Add(new ValidationFailure(rowPrefix, $"{detailTable.Name}第 {rowIndex + 1} 行必须为对象"));
                            rowIndex++;
                            continue;
                        }

                        long? rowExistingId = null;
                        if (!isCreate && TryExtractRowId(rowElement, out var parsedId, out var idError))
                        {
                            if (idError is not null)
                            {
                                failures.Add(new ValidationFailure($"{rowPrefix}.id", idError));
                            }
                            else if (parsedId.HasValue)
                            {
                                if (!existingIdsForTable.Contains(parsedId.Value))
                                {
                                    failures.Add(new ValidationFailure($"{rowPrefix}.id", $"{detailTable.Name}记录 ID '{parsedId.Value}' 不存在或无权修改"));
                                }
                                else if (!submittedExistingIds.Add(parsedId.Value))
                                {
                                    failures.Add(new ValidationFailure($"{rowPrefix}.id", $"{detailTable.Name}中存在重复的记录 ID '{parsedId.Value}'"));
                                }
                                else
                                {
                                    rowExistingId = parsedId.Value;
                                }
                            }
                        }

                        var rowValues = new Dictionary<string, object?>(StringComparer.Ordinal);
                        var isRowInsert = isCreate || !rowExistingId.HasValue;

                        foreach (var col in detailCols)
                        {
                            var colPerm = ResolveDetailColumnPermission(fieldPermissions, detailTable.Code, col.Code);
                            if (colPerm is FieldPermissionMode.Hidden or FieldPermissionMode.ReadOnly)
                            {
                                if (isRowInsert)
                                {
                                    rowValues[col.Code] = ParseDefaultValueOrRequiredFallback(col);
                                }
                                continue;
                            }

                            var hasProp = rowElement.TryGetProperty(col.Code, out var cellElement);
                            var fieldPath = $"{rowPrefix}.{col.Code}";
                            var converted = ConvertAndValidateField(
                                fieldPath,
                                col,
                                hasProp ? cellElement : default,
                                hasProp,
                                dictValuesByCode,
                                failures);

                            rowValues[col.Code] = converted;
                        }

                        validatedRows.Add(new ValidatedDetailRow
                        {
                            ExistingId = rowExistingId,
                            Sort = rowIndex + 1,
                            Values = rowValues
                        });

                        rowIndex++;
                    }
                }
            }

            var deletedIds = existingIdsForTable
                .Where(id => !submittedExistingIds.Contains(id))
                .ToList();

            // Check detail column uniqueness within submitted batch and against DB (excluding updated + deleted rows)
            foreach (var col in editableDetailCols.Where(c => c.Unique))
            {
                var seenInBatch = new HashSet<string>(StringComparer.Ordinal);
                var excludedDbIds = new List<long>(submittedExistingIds.Count + deletedIds.Count);
                excludedDbIds.AddRange(submittedExistingIds);
                excludedDbIds.AddRange(deletedIds);

                for (var i = 0; i < validatedRows.Count; i++)
                {
                    var fieldPath = $"{detailTable.Code}[{i}].{col.Code}";
                    if (HasFailureForField(failures, fieldPath))
                        continue;

                    if (!validatedRows[i].Values.TryGetValue(col.Code, out var val) || val is null)
                        continue;

                    var normKey = Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
                    if (!seenInBatch.Add(normKey))
                    {
                        failures.Add(new ValidationFailure(fieldPath, $"{col.Name} '{val}' 在明细中重复"));
                        continue;
                    }

                    if (await existsUniqueAsync(detailTable, col, val, excludedDbIds, ct))
                    {
                        failures.Add(new ValidationFailure(fieldPath, $"{col.Name} '{val}' 已存在"));
                    }
                }
            }

            detailSubmissions.Add(new ValidatedDetailTableSubmission
            {
                Table = detailTable,
                ActiveColumns = detailCols,
                EditableColumns = editableDetailCols,
                Rows = validatedRows,
                DeletedRowIds = deletedIds,
                IsReadOnlyOrHidden = false
            });
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        return new ValidatedRuntimeSubmission
        {
            MainValues = mainValues,
            EditableMainColumns = editableMainColumns,
            DetailTables = detailSubmissions
        };
    }

    public static object? ConvertFilterScalar(LcColumn col, JsonElement element)
    {
        var failures = new List<ValidationFailure>();
        var result = ConvertValue(col.Code, col, element, failures, skipLengthAndPrecision: true);
        if (failures.Count > 0)
        {
            throw new Admin.Framework.Web.BizException(failures[0].ErrorMessage);
        }

        return result;
    }

    public static string ResolveMainFieldPermission(IReadOnlyDictionary<string, string> perms, string code)
    {
        if (perms.TryGetValue(code, out var mode))
            return mode;
        if (perms.TryGetValue($"main.{code}", out mode))
            return mode;
        return FieldPermissionMode.Editable;
    }

    public static string ResolveDetailTablePermission(IReadOnlyDictionary<string, string> perms, string tableCode)
    {
        return perms.TryGetValue(tableCode, out var mode)
            ? mode
            : FieldPermissionMode.Editable;
    }

    public static string ResolveDetailColumnPermission(
        IReadOnlyDictionary<string, string> perms,
        string tableCode,
        string colCode)
    {
        var tableMode = ResolveDetailTablePermission(perms, tableCode);
        if (tableMode == FieldPermissionMode.Hidden)
            return FieldPermissionMode.Hidden;
        if (tableMode == FieldPermissionMode.ReadOnly)
            return FieldPermissionMode.ReadOnly;

        return perms.TryGetValue($"{tableCode}.{colCode}", out var colMode)
            ? colMode
            : FieldPermissionMode.Editable;
    }

    public static object? ParseDefaultValueOrRequiredFallback(LcColumn col)
    {
        var parsed = ParseDefaultValue(col);
        if (parsed is not null || !col.Required)
            return parsed;

        return col.DataType switch
        {
            "string" or "text" or "dict" => string.Empty,
            "int" => 0,
            "decimal" => 0m,
            "bool" => false,
            "date" => DateTime.UtcNow.Date,
            "datetime" => DateTime.UtcNow,
            _ => string.Empty
        };
    }

    public static object? ParseDefaultValue(LcColumn col)
    {
        if (string.IsNullOrEmpty(col.DefaultValue))
            return null;

        return col.DataType switch
        {
            "string" or "text" or "dict" => col.DefaultValue,
            "int" => int.TryParse(col.DefaultValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : null,
            "decimal" => decimal.TryParse(col.DefaultValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null,
            "bool" => bool.TryParse(col.DefaultValue, out var b)
                ? b
                : col.DefaultValue == "1" ? true : col.DefaultValue == "0" ? false : null,
            "date" => DateTime.TryParse(col.DefaultValue, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt)
                ? dt.Date
                : null,
            "datetime" => DateTime.TryParse(col.DefaultValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out var dtm)
                ? NormalizeUtcDateTime(dtm)
                : null,
            _ => col.DefaultValue
        };
    }

    private static object? ConvertAndValidateField(
        string fieldPath,
        LcColumn col,
        JsonElement rawElement,
        bool hasKey,
        IReadOnlyDictionary<string, HashSet<string>> dictValuesByCode,
        List<ValidationFailure> failures)
    {
        if (!hasKey || rawElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            if (col.Required)
            {
                failures.Add(new ValidationFailure(fieldPath, $"{col.Name}不能为空"));
            }
            return null;
        }

        if (rawElement.ValueKind == JsonValueKind.String)
        {
            var str = rawElement.GetString();
            if (string.IsNullOrWhiteSpace(str))
            {
                if (col.Required)
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}不能为空"));
                    return null;
                }

                if (col.DataType is "int" or "decimal" or "date" or "datetime" or "bool" or "dict")
                {
                    return null;
                }
            }
        }

        var converted = ConvertValue(fieldPath, col, rawElement, failures, skipLengthAndPrecision: false);
        if (HasFailureForField(failures, fieldPath))
            return null;

        if (converted is null && col.Required)
        {
            failures.Add(new ValidationFailure(fieldPath, $"{col.Name}不能为空"));
            return null;
        }

        if (col.DataType == "dict" && converted is string dictVal && !string.IsNullOrEmpty(dictVal))
        {
            var dictCode = col.DictCode?.Trim();
            if (string.IsNullOrEmpty(dictCode)
                || !dictValuesByCode.TryGetValue(dictCode, out var validValues)
                || !validValues.Contains(dictVal))
            {
                failures.Add(new ValidationFailure(fieldPath, $"{col.Name}的值 '{dictVal}' 不在字典 '{dictCode}' 有效选项中"));
            }
        }

        return converted;
    }

    private static object? ConvertValue(
        string fieldPath,
        LcColumn col,
        JsonElement element,
        List<ValidationFailure> failures,
        bool skipLengthAndPrecision)
    {
        switch (col.DataType)
        {
            case "string":
            case "text":
            case "dict":
            {
                string? strVal;
                if (element.ValueKind == JsonValueKind.String)
                {
                    strVal = element.GetString();
                }
                else if (element.ValueKind == JsonValueKind.Number)
                {
                    strVal = element.GetRawText();
                }
                else
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}格式不正确，必须为字符串"));
                    return null;
                }

                if (!skipLengthAndPrecision && strVal is not null)
                {
                    if (col.DataType == "string")
                    {
                        var maxLen = col.Length ?? 200;
                        if (strVal.Length > maxLen)
                        {
                            failures.Add(new ValidationFailure(fieldPath, $"{col.Name}长度不能超过 {maxLen} 个字符"));
                            return null;
                        }
                    }
                    else if (col.DataType == "dict")
                    {
                        var maxLen = col.Length ?? 64;
                        if (strVal.Length > maxLen)
                        {
                            failures.Add(new ValidationFailure(fieldPath, $"{col.Name}长度不能超过 {maxLen} 个字符"));
                            return null;
                        }
                    }
                }

                return strVal;
            }

            case "int":
            {
                if (element.ValueKind == JsonValueKind.Number)
                {
                    if (element.TryGetInt32(out var intVal))
                        return intVal;
                }
                else if (element.ValueKind == JsonValueKind.String)
                {
                    var s = element.GetString();
                    if (string.IsNullOrWhiteSpace(s))
                        return null;
                    if (int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                        return intVal;
                }

                failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为有效整数"));
                return null;
            }

            case "decimal":
            {
                decimal decVal;
                if (element.ValueKind == JsonValueKind.Number)
                {
                    if (!element.TryGetDecimal(out decVal))
                    {
                        failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为有效数字"));
                        return null;
                    }
                }
                else if (element.ValueKind == JsonValueKind.String)
                {
                    var s = element.GetString();
                    if (string.IsNullOrWhiteSpace(s))
                        return null;
                    if (!decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decVal))
                    {
                        failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为有效数字"));
                        return null;
                    }
                }
                else
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为有效数字"));
                    return null;
                }

                if (!skipLengthAndPrecision)
                {
                    var precision = col.Precision ?? 18;
                    var scale = col.Scale ?? 2;
                    var (intDigits, effectiveScale) = MeasureDecimal(decVal);
                    var maxIntDigits = Math.Max(0, precision - scale);

                    if (effectiveScale > scale || intDigits > maxIntDigits)
                    {
                        failures.Add(new ValidationFailure(
                            fieldPath,
                            $"{col.Name}数值超出精度限制（总位数不超过 {precision}，小数位不超过 {scale}）"));
                        return null;
                    }
                }

                return decVal;
            }

            case "date":
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为有效日期"));
                    return null;
                }

                var s = element.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    return null;

                if (!DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt))
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}日期格式不正确"));
                    return null;
                }

                return dt.Date;
            }

            case "datetime":
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为有效日期时间"));
                    return null;
                }

                var s = element.GetString();
                if (string.IsNullOrWhiteSpace(s))
                    return null;

                if (!DateTime.TryParse(
                        s.Trim(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces,
                        out var dt))
                {
                    failures.Add(new ValidationFailure(fieldPath, $"{col.Name}日期时间格式不正确"));
                    return null;
                }

                return NormalizeUtcDateTime(dt);
            }

            case "bool":
            {
                switch (element.ValueKind)
                {
                    case JsonValueKind.True:
                        return true;
                    case JsonValueKind.False:
                        return false;
                    case JsonValueKind.Number when element.TryGetInt32(out var num) && num is 0 or 1:
                        return num == 1;
                    case JsonValueKind.String:
                    {
                        var s = element.GetString()?.Trim();
                        if (string.IsNullOrEmpty(s))
                            return null;
                        if (bool.TryParse(s, out var b))
                            return b;
                        if (s == "1") return true;
                        if (s == "0") return false;
                        break;
                    }
                }

                failures.Add(new ValidationFailure(fieldPath, $"{col.Name}必须为布尔值"));
                return null;
            }

            default:
                return element.ValueKind == JsonValueKind.String ? element.GetString() : element.GetRawText();
        }
    }

    private static bool TryExtractRowId(JsonElement rowObj, out long? rowId, out string? error)
    {
        rowId = null;
        error = null;

        if (!rowObj.TryGetProperty("id", out var idElement)
            || idElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (idElement.ValueKind == JsonValueKind.String)
        {
            var text = idElement.GetString()?.Trim();
            if (string.IsNullOrEmpty(text))
                return false;

            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
            {
                rowId = parsed;
                return true;
            }

            error = $"明细记录 ID '{text}' 格式无效";
            return true;
        }

        if (idElement.ValueKind == JsonValueKind.Number && idElement.TryGetInt64(out var num) && num > 0)
        {
            rowId = num;
            return true;
        }

        error = "明细记录 ID 格式无效";
        return true;
    }

    private static (int IntDigits, int Scale) MeasureDecimal(decimal value)
    {
        var abs = Math.Abs(value);
        var truncated = decimal.Truncate(abs);
        var frac = abs - truncated;

        var effectiveScale = 0;
        if (frac > 0m)
        {
            var s = frac.ToString(CultureInfo.InvariantCulture);
            var dotIdx = s.IndexOf('.');
            if (dotIdx >= 0)
            {
                effectiveScale = s[(dotIdx + 1)..].TrimEnd('0').Length;
            }
        }

        var intDigits = 0;
        if (truncated > 0m)
        {
            var t = truncated;
            while (t >= 1m)
            {
                intDigits++;
                t = decimal.Truncate(t / 10m);
            }
        }

        return (intDigits, effectiveScale);
    }

    private static DateTime NormalizeUtcDateTime(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };

    private static bool HasFailureForField(List<ValidationFailure> failures, string fieldPath)
        => failures.Exists(f => string.Equals(f.PropertyName, fieldPath, StringComparison.Ordinal));
}
