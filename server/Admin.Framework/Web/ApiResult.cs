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

    public static ApiResult Ok()
        => new() { Code = 0, Message = "ok", Data = null };

    public static ApiResult<T> Ok<T>(T data, string message = "ok")
        => new() { Code = 0, Message = message, Data = data };

    public static ApiResult Fail(int code, string message, object? data = null)
        => new() { Code = code, Message = message, Data = data };
}

public class ApiResult<T> : IApiResult
{
    public int Code { get; init; }
    public string Message { get; init; } = "ok";
    public T? Data { get; init; }

    public static ApiResult<T> Ok(T data, string message = "ok")
        => new() { Code = 0, Message = message, Data = data };

    public static ApiResult<T> Fail(int code, string message, T? data = default)
        => new() { Code = code, Message = message, Data = data };
}
