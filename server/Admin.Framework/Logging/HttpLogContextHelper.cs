using System.Text;
using Microsoft.AspNetCore.Http;

namespace Admin.Framework.Logging;

public static class HttpLogContextHelper
{
    private const int MaxRawBodyBytes = 64 * 1024;

    public static string? GetClientIp(HttpContext? context)
    {
        if (context is null)
            return null;

        if (context.Request.Headers.TryGetValue("X-Forwarded-For", out var forwarded))
        {
            var first = forwarded.ToString()
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(first))
                return LogSanitizer.Truncate(first, 64);
        }

        var remote = context.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrWhiteSpace(remote) ? null : LogSanitizer.Truncate(remote, 64);
    }

    public static string? GetUserAgent(HttpContext? context)
    {
        if (context is null)
            return null;

        var ua = context.Request.Headers.UserAgent.ToString();
        return string.IsNullOrWhiteSpace(ua) ? null : LogSanitizer.Truncate(ua, 500);
    }

    public static async Task<string?> ReadRawBodyAsync(HttpRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!request.Body.CanSeek)
                return null;

            if (request.ContentLength is 0)
                return null;

            if (!string.IsNullOrWhiteSpace(request.ContentType)
                && request.ContentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            {
                return "[multipart/form-data]";
            }

            request.Body.Position = 0;
            using var reader = new StreamReader(
                request.Body,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 4096,
                leaveOpen: true);

            var buffer = new char[MaxRawBodyBytes];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken);
            request.Body.Position = 0;

            return read == 0 ? null : new string(buffer, 0, read);
        }
        catch
        {
            return null;
        }
    }
}
