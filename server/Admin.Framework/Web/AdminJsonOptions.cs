using System.Text.Json;
using System.Text.Json.Serialization;

namespace Admin.Framework.Web;

public static class AdminJsonOptions
{
    public static JsonSerializerOptions Default { get; } = Configure(new JsonSerializerOptions());

    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
        options.Converters.Add(new LongToStringJsonConverter());
        options.Converters.Add(new NullableLongToStringJsonConverter());
        options.Converters.Add(new UtcDateTimeJsonConverter());
        options.Converters.Add(new NullableUtcDateTimeJsonConverter());
        return options;
    }
}
