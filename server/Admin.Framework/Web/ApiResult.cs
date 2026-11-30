using System.Text.Json.Serialization;
using Admin.Framework.Logging;

namespace Admin.Framework.Web;

public interface IApiResult
{
    int Code { get; }
}

public class ApiResult : IApiResult
{
    public int Code { get; init; }
    public string Message { get; init; } = "ok";
    public object? Data { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    public static ApiResult Ok()
        => new() { Code = 0, Message = "ok", Data = null };

    public static ApiResult<T> Ok<T>(T data, string message = "ok")
        => new() { Code = 0, Message = message, Data = data };

    public static ApiResult Fail(int code, string message, object? data = null)
        => Fail(code, message, data, TraceContext.CurrentTraceId);

    public static ApiResult Fail(int code, string message, object? data, string? traceId)
        => new() { Code = code, Message = message, Data = data, TraceId = traceId };

    public ApiResult WithTraceId(string? traceId)
        => new() { Code = Code, Message = Message, Data = Data, TraceId = traceId };

    public ApiResult WithData(object? data)
        => new() { Code = Code, Message = Message, Data = data, TraceId = TraceId };
}

public class ApiResult<T> : IApiResult
{
    public int Code { get; init; }
    public string Message { get; init; } = "ok";
    public T? Data { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    public static ApiResult<T> Ok(T data, string message = "ok")
        => new() { Code = 0, Message = message, Data = data };

    public static ApiResult<T> Fail(int code, string message, T? data = default)
        => Fail(code, message, data, TraceContext.CurrentTraceId);

    public static ApiResult<T> Fail(int code, string message, T? data, string? traceId)
        => new() { Code = code, Message = message, Data = data, TraceId = traceId };

    public ApiResult<T> WithTraceId(string? traceId)
        => new() { Code = Code, Message = Message, Data = Data, TraceId = traceId };
}
