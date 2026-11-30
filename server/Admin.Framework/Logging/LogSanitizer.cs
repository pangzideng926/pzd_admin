using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Admin.Framework.Logging;

public static partial class LogSanitizer
{
    public const int MaxLength = 4096;
    public const string TruncatedSuffix = "...(truncated)";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex("password|pwd|token|secret", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveKeyRegex();

    public static bool IsSensitiveKey(string? key)
        => !string.IsNullOrWhiteSpace(key) && SensitiveKeyRegex().IsMatch(key);

    public static string? Sanitize(string? input, int maxLength = MaxLength)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var trimmed = input.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return SanitizeJson(input, maxLength);
        }

        if (trimmed.StartsWith('?') || input.Contains('=', StringComparison.Ordinal))
        {
            return SanitizeQueryString(input, maxLength);
        }

        return Truncate(input, maxLength);
    }

    public static string? SanitizeJson(string? json, int maxLength = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(json))
            return json;

        try
        {
            var node = JsonNode.Parse(json);
            if (node is null)
                return Truncate(json, maxLength);

            SanitizeJsonNode(node);
            var sanitized = node.ToJsonString(SerializerOptions);
            return Truncate(sanitized, maxLength);
        }
        catch (JsonException)
        {
            return Truncate(json, maxLength);
        }
    }

    public static string? SanitizeQueryString(string? queryString, int maxLength = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(queryString))
            return queryString;

        var hasLeadingQuestion = queryString.StartsWith('?');
        var body = hasLeadingQuestion ? queryString[1..] : queryString;
        if (string.IsNullOrEmpty(body))
            return queryString;

        var parts = body.Split('&');
        for (var i = 0; i < parts.Length; i++)
        {
            var segment = parts[i];
            var eqIdx = segment.IndexOf('=');
            if (eqIdx < 0)
                continue;

            var rawKey = segment[..eqIdx];
            var decodedKey = DecodeUrlComponent(rawKey);
            if (IsSensitiveKey(decodedKey))
            {
                parts[i] = string.Concat(rawKey, "=***");
            }
        }

        var joined = string.Join('&', parts);
        var result = hasLeadingQuestion ? string.Concat("?", joined) : joined;
        return Truncate(result, maxLength);
    }

    public static string? SanitizeRequestParams(string? queryString, string? body, int maxLength = MaxLength)
    {
        var hasQuery = !string.IsNullOrWhiteSpace(queryString) && queryString != "?";
        var hasBody = !string.IsNullOrWhiteSpace(body);

        if (!hasQuery && !hasBody)
            return null;

        var sanitizedQuery = hasQuery ? SanitizeQueryString(queryString, int.MaxValue) : null;

        if (!hasBody)
            return Truncate(sanitizedQuery, maxLength);

        var trimmedBody = body!.TrimStart();
        string sanitizedBody;
        JsonNode? bodyNode = null;

        if (trimmedBody.StartsWith('{') || trimmedBody.StartsWith('['))
        {
            try
            {
                bodyNode = JsonNode.Parse(body);
                if (bodyNode is not null)
                {
                    SanitizeJsonNode(bodyNode);
                    sanitizedBody = bodyNode.ToJsonString(SerializerOptions);
                }
                else
                {
                    sanitizedBody = body;
                }
            }
            catch (JsonException)
            {
                sanitizedBody = body;
            }
        }
        else if (body.Contains('=', StringComparison.Ordinal))
        {
            sanitizedBody = SanitizeQueryString(body, int.MaxValue) ?? body;
        }
        else
        {
            sanitizedBody = body;
        }

        if (!hasQuery)
            return Truncate(sanitizedBody, maxLength);

        if (bodyNode is not null)
        {
            var combined = new JsonObject
            {
                ["query"] = sanitizedQuery,
                ["body"] = bodyNode
            };
            return Truncate(combined.ToJsonString(SerializerOptions), maxLength);
        }

        return Truncate($"{sanitizedQuery}\n{sanitizedBody}", maxLength);
    }

    public static string? SanitizeDictionary(IReadOnlyDictionary<string, object?>? values, int maxLength = MaxLength)
    {
        if (values is null || values.Count == 0)
            return null;

        var json = JsonSerializer.Serialize(values, SerializerOptions);
        return SanitizeJson(json, maxLength);
    }

    public static string? Truncate(string? value, int maxLength = MaxLength)
    {
        if (string.IsNullOrEmpty(value) || maxLength <= 0)
            return value;

        if (value.Length <= maxLength && Encoding.UTF8.GetByteCount(value) <= maxLength)
            return value;

        var suffixBytes = Encoding.UTF8.GetByteCount(TruncatedSuffix);
        if (maxLength <= TruncatedSuffix.Length || maxLength <= suffixBytes)
        {
            return value[..Math.Min(value.Length, maxLength)];
        }

        var maxPrefixChars = Math.Min(value.Length, maxLength - TruncatedSuffix.Length);
        var maxPrefixBytes = maxLength - suffixBytes;

        var len = maxPrefixChars;
        while (len > 0 && (char.IsHighSurrogate(value[len - 1]) || Encoding.UTF8.GetByteCount(value.AsSpan(0, len)) > maxPrefixBytes))
        {
            len--;
        }

        return string.Concat(value.AsSpan(0, len), TruncatedSuffix);
    }

    private static void SanitizeJsonNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (IsSensitiveKey(key))
                    {
                        obj[key] = JsonValue.Create("***");
                    }
                    else if (child is not null)
                    {
                        SanitizeJsonNode(child);
                    }
                }
                break;

            case JsonArray arr:
                foreach (var item in arr)
                {
                    if (item is not null)
                    {
                        SanitizeJsonNode(item);
                    }
                }
                break;
        }
    }

    private static string DecodeUrlComponent(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return value;
        }
    }
}
