namespace Admin.Framework.Web;

public sealed class BizException : Exception
{
    public int Code { get; }
    public int HttpStatusCode { get; }
    public object? DataPayload { get; }

    public BizException(string message, int code = 400, int httpStatusCode = 400)
        : this(message, code, httpStatusCode, null)
    {
    }

    public BizException(string message, int code, int httpStatusCode, object? data)
        : base(message)
    {
        Code = code;
        HttpStatusCode = httpStatusCode;
        DataPayload = data;
    }
}
