namespace Admin.Framework.Web;

public sealed class BizException(string message, int code = 400, int httpStatusCode = 400)
    : Exception(message)
{
    public int Code { get; } = code;
    public int HttpStatusCode { get; } = httpStatusCode;
}
