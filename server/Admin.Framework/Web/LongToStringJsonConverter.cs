using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Admin.Framework.Web;

public sealed class LongToStringJsonConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            throw new JsonException($"Invalid Int64 string value: '{text}'.");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var number))
            return number;

        throw new JsonException($"Unexpected token {reader.TokenType} when parsing Int64.");
    }

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}

public sealed class NullableLongToStringJsonConverter : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (string.IsNullOrWhiteSpace(text))
                return null;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            throw new JsonException($"Invalid nullable Int64 string value: '{text}'.");
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var number))
            return number;

        throw new JsonException($"Unexpected token {reader.TokenType} when parsing nullable Int64.");
    }

    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
            writer.WriteStringValue(value.Value.ToString(CultureInfo.InvariantCulture));
        else
            writer.WriteNullValue();
    }
}
