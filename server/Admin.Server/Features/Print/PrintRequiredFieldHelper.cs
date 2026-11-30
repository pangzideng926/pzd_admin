using System.Text.Json;
using Admin.Framework.Web;

namespace Admin.Server.Features.Print;

/// <summary>
/// 模板必填字段解析、规范化与记录核验共用工具。
/// </summary>
internal static class PrintRequiredFieldHelper
{
    public static List<string> Normalize(IEnumerable<string>? fields)
    {
        if (fields is null)
            return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var raw in fields)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var trimmed = raw.Trim();
            if (seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }

    public static string? SerializeOrNull(IEnumerable<string>? fields)
    {
        var normalized = Normalize(fields);
        return normalized.Count == 0
            ? null
            : JsonSerializer.Serialize(normalized, AdminJsonOptions.Default);
    }

    public static List<string> Deserialize(string? requiredFieldsJson)
    {
        if (string.IsNullOrWhiteSpace(requiredFieldsJson))
            return [];

        try
        {
            var items = JsonSerializer.Deserialize<List<string>>(requiredFieldsJson, AdminJsonOptions.Default);
            return Normalize(items);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static List<string> ExtractFromFieldsJson(string? fieldsJson)
    {
        if (string.IsNullOrWhiteSpace(fieldsJson))
            return [];

        try
        {
            using var doc = JsonDocument.Parse(fieldsJson);
            var root = doc.RootElement;
            var result = new List<string>();

            if (root.ValueKind == JsonValueKind.Array)
            {
                CollectRequiredItems(root, result);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (TryGetPropertyIgnoreCase(root, "mainFields", out var mainFields)
                    && mainFields.ValueKind == JsonValueKind.Array)
                {
                    CollectRequiredItems(mainFields, result);
                }
            }

            return Normalize(result);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static List<string> MergeEffective(string? requiredFieldsJson, string? fieldsJson)
    {
        var explicitFields = Deserialize(requiredFieldsJson);
        var fromFieldsJson = ExtractFromFieldsJson(fieldsJson);
        if (explicitFields.Count == 0 && fromFieldsJson.Count == 0)
            return [];

        var combined = new List<string>(explicitFields.Count + fromFieldsJson.Count);
        combined.AddRange(explicitFields);
        combined.AddRange(fromFieldsJson);
        return Normalize(combined);
    }

    public static List<string> FindMissingFields(
        IReadOnlyList<string> requiredFields,
        IReadOnlyList<Dictionary<string, object?>> records)
    {
        if (requiredFields.Count == 0 || records.Count == 0)
            return [];

        var missingSet = new HashSet<string>(StringComparer.Ordinal);
        var missingOrdered = new List<string>();

        foreach (var record in records)
        {
            foreach (var field in requiredFields)
            {
                if (missingSet.Contains(field))
                    continue;

                if (!TryGetValueCaseFallback(record, field, out var value) || IsMissingValue(value))
                {
                    missingSet.Add(field);
                    missingOrdered.Add(field);
                }
            }
        }

        return missingOrdered;
    }

    private static void CollectRequiredItems(JsonElement arrayElement, List<string> target)
    {
        foreach (var item in arrayElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            if (!TryGetPropertyIgnoreCase(item, "required", out var reqProp)
                || reqProp.ValueKind != JsonValueKind.True)
            {
                continue;
            }

            if (TryGetPropertyIgnoreCase(item, "field", out var fieldProp)
                && fieldProp.ValueKind == JsonValueKind.String)
            {
                var name = fieldProp.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    target.Add(name.Trim());
            }
            else if (TryGetPropertyIgnoreCase(item, "code", out var codeProp)
                && codeProp.ValueKind == JsonValueKind.String)
            {
                var name = codeProp.GetString();
                if (!string.IsNullOrWhiteSpace(name))
                    target.Add(name.Trim());
            }
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetValueCaseFallback(
        Dictionary<string, object?> record,
        string field,
        out object? value)
    {
        if (record.TryGetValue(field, out value))
            return true;

        foreach (var kv in record)
        {
            if (string.Equals(kv.Key, field, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool IsMissingValue(object? value)
    {
        if (value is null)
            return true;

        if (value is string s)
            return string.IsNullOrWhiteSpace(s);

        if (value is JsonElement el)
        {
            return el.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => true,
                JsonValueKind.String => string.IsNullOrWhiteSpace(el.GetString()),
                _ => false
            };
        }

        return false;
    }
}
