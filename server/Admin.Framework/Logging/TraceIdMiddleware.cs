using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Serilog.Context;

namespace Admin.Framework.Logging;

public sealed class TraceIdMiddleware(RequestDelegate next)
{
    public const string TraceIdHeaderName = "X-Trace-Id";
    public const string TraceParentHeaderName = "traceparent";

    public async Task InvokeAsync(HttpContext context)
    {
        var traceId = ResolveTraceId(context);
        context.TraceIdentifier = traceId;
        context.Response.Headers[TraceIdHeaderName] = traceId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[TraceIdHeaderName] = traceId;
            return Task.CompletedTask;
        });

        using (TraceContext.BeginScope(traceId))
        using (LogContext.PushProperty("TraceId", traceId))
        {
            await next(context);
        }
    }

    public static string ResolveTraceId(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue(TraceParentHeaderName, out var values))
        {
            foreach (var raw in values)
            {
                if (TryParseTraceParent(raw, out var extracted))
                    return extracted;
            }
        }

        if (Activity.Current is { TraceId: var activityTraceId } && activityTraceId != default)
        {
            return activityTraceId.ToHexString();
        }

        return Guid.NewGuid().ToString("N");
    }

    public static bool TryParseTraceParent(string? traceParent, out string traceId)
    {
        traceId = string.Empty;
        if (string.IsNullOrWhiteSpace(traceParent))
            return false;

        var parts = traceParent.Trim().Split('-');
        if (parts.Length < 4)
            return false;

        var version = parts[0];
        var rawTraceId = parts[1];
        var parentId = parts[2];
        var flags = parts[3];

        if (version.Length != 2 || !IsHex(version) || string.Equals(version, "ff", StringComparison.OrdinalIgnoreCase))
            return false;

        if (rawTraceId.Length != 32 || !IsHex(rawTraceId) || IsAllZeros(rawTraceId))
            return false;

        if (parentId.Length != 16 || !IsHex(parentId) || IsAllZeros(parentId))
            return false;

        if (flags.Length != 2 || !IsHex(flags))
            return false;

        traceId = rawTraceId.ToLowerInvariant();
        return true;
    }

    private static bool IsHex(string value)
    {
        foreach (var ch in value)
        {
            if (!Uri.IsHexDigit(ch))
                return false;
        }
        return true;
    }

    private static bool IsAllZeros(string value)
    {
        foreach (var ch in value)
        {
            if (ch != '0')
                return false;
        }
        return true;
    }
}
