using System.Diagnostics;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Serilog;

namespace Admin.Framework.Logging;

public sealed class OpLogActionFilter(
    IBackgroundLogQueue logQueue,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IAsyncActionFilter
{
    private static readonly ILogger Logger = Log.ForContext<OpLogActionFilter>();

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var opLogAttr = context.ActionDescriptor.EndpointMetadata.OfType<OpLogAttribute>().FirstOrDefault();
        if (opLogAttr is null)
        {
            await next();
            return;
        }

        var sw = Stopwatch.StartNew();
        var requestParams = await CaptureRequestParamsAsync(context);
        var executed = await next();
        sw.Stop();

        try
        {
            var httpContext = context.HttpContext;
            var module = !string.IsNullOrWhiteSpace(opLogAttr.Module)
                ? opLogAttr.Module!
                : context.Controller.GetType().Name.Replace("Controller", string.Empty, StringComparison.Ordinal);

            var entry = new OpLogEntry
            {
                TenantId = currentTenant.TenantId ?? currentUser.TenantId,
                TraceId = TraceContext.CurrentTraceId ?? httpContext.TraceIdentifier,
                Module = module,
                Action = opLogAttr.Action,
                Method = httpContext.Request.Method,
                Url = httpContext.Request.Path.Value ?? "/",
                RequestParams = requestParams,
                ResultCode = ResolveResultCode(executed, httpContext),
                ElapsedMs = sw.ElapsedMilliseconds,
                OperatorId = currentUser.UserId,
                OperatorAccount = currentUser.Account,
                Ip = HttpLogContextHelper.GetClientIp(httpContext),
                UserAgent = HttpLogContextHelper.GetUserAgent(httpContext),
                CreatedAt = DateTime.UtcNow
            };

            logQueue.Enqueue(entry);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to capture operation log for {Action}", opLogAttr.Action);
        }
    }

    private static async Task<string?> CaptureRequestParamsAsync(ActionExecutingContext context)
    {
        var query = context.HttpContext.Request.QueryString.Value;
        var rawBody = await HttpLogContextHelper.ReadRawBodyAsync(
            context.HttpContext.Request,
            context.HttpContext.RequestAborted);

        if (!string.IsNullOrWhiteSpace(rawBody) || !string.IsNullOrWhiteSpace(query))
        {
            return LogSanitizer.SanitizeRequestParams(query, rawBody);
        }

        var args = context.ActionArguments
            .Where(kv => kv.Value is not null
                         && kv.Value is not CancellationToken
                         && kv.Value is not HttpContext
                         && kv.Value is not IFormFile
                         && kv.Value is not IReadOnlyCollection<IFormFile>)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        if (args.Count == 0)
            return null;

        try
        {
            var json = JsonSerializer.Serialize(args, AdminJsonOptions.Default);
            return LogSanitizer.SanitizeJson(json);
        }
        catch
        {
            return null;
        }
    }

    private static int ResolveResultCode(ActionExecutedContext executed, HttpContext httpContext)
    {
        if (executed.Exception is not null && !executed.ExceptionHandled)
        {
            return executed.Exception switch
            {
                BizException biz => biz.Code,
                ValidationException => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status500InternalServerError
            };
        }

        if (executed.Result is ObjectResult obj)
        {
            if (obj.Value is IApiResult apiResult)
                return apiResult.Code;

            var status = obj.StatusCode ?? httpContext.Response.StatusCode;
            return status == StatusCodes.Status200OK ? 0 : status;
        }

        if (executed.Result is StatusCodeResult sc)
            return sc.StatusCode == StatusCodes.Status200OK ? 0 : sc.StatusCode;

        var responseCode = httpContext.Response.StatusCode;
        return responseCode == StatusCodes.Status200OK ? 0 : responseCode;
    }
}
