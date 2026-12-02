using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Admin.Framework.Web;

/// <summary>
/// 统一将服务端 <see cref="DateTime"/>（含 SQLite 读出的 <see cref="DateTimeKind.Unspecified"/>）按 UTC ISO-8601 带 <c>Z</c> 输出；
/// 反序列化时将带偏移量的时间归约为 UTC，不带偏移量的裸日期或本地时间字符串按原值定为 UTC，避免纯日期发生跨日偏移。
/// </summary>
public sealed partial class UtcDateTimeJsonConverter : JsonConverter<DateTime>
{
    [GeneratedRegex(@"(?:[Zz]|[+-]\d{2}:?\d{2})$")]
    private static partial Regex OffsetSuffixRegex();

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new JsonException("DateTime string cannot be null or empty.");
        }

        return ParseAsUtc(raw);
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(NormalizeToUtc(value).ToString("O", CultureInfo.InvariantCulture));
    }

    internal static DateTime NormalizeToUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };

    internal static DateTime ParseAsUtc(string raw)
    {
        var trimmed = raw.Trim();
        if (OffsetSuffixRegex().IsMatch(trimmed)
            && DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
        {
            return dto.UtcDateTime;
        }

        if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed.Kind == DateTimeKind.Local
                ? parsed.ToUniversalTime()
                : DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        throw new JsonException($"Invalid DateTime format: '{raw}'.");
    }
}

/// <summary>
/// <see cref="Nullable{DateTime}"/> 版本，行为与 <see cref="UtcDateTimeJsonConverter"/> 一致。
/// </summary>
public sealed class NullableUtcDateTimeJsonConverter : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        var raw = reader.GetString();
        return string.IsNullOrWhiteSpace(raw) ? null : UtcDateTimeJsonConverter.ParseAsUtc(raw);
    }

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (!value.HasValue)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(
            UtcDateTimeJsonConverter.NormalizeToUtc(value.Value).ToString("O", CultureInfo.InvariantCulture));
    }
}
