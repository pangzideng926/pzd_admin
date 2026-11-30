using System.Diagnostics;
using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Admin.Framework.Web;

public sealed class GlobalExceptionMiddleware(
    RequestDelegate next,
    ILogger<GlobalExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        context.Request.EnableBuffering();

        try
        {
            await next(context);
        }
        catch (BizException ex)
        {
            if (ex.DataPayload is not null)
            {
                await WriteJsonAsync(
                    context,
                    ex.HttpStatusCode,
                    ApiResult<object?>.Fail(ex.Code, ex.Message, ex.DataPayload).WithTraceId(TraceContext.CurrentTraceId));
            }
            else
            {
                await WriteJsonAsync(
                    context,
                    ex.HttpStatusCode,
                    ApiResult.Fail(ex.Code, ex.Message).WithTraceId(TraceContext.CurrentTraceId));
            }
        }
        catch (ValidationException ex)
        {
            await WriteJsonAsync(
                context,
                StatusCodes.Status400BadRequest,
                ValidationErrorFormatter.ToApiResult(ex.Errors).WithTraceId(TraceContext.CurrentTraceId));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);
            await TryEnqueueExceptionLogAsync(context, ex);
            await WriteJsonAsync(
                context,
                StatusCodes.Status500InternalServerError,
                ApiResult.Fail(StatusCodes.Status500InternalServerError, "服务器内部错误").WithTraceId(TraceContext.CurrentTraceId));
        }
    }

    private static async Task TryEnqueueExceptionLogAsync(HttpContext context, Exception ex)
    {
        try
        {
            var queue = context.RequestServices.GetService<IBackgroundLogQueue>();
            if (queue is null)
                return;

            var currentUser = context.RequestServices.GetService<ICurrentUser>();
            var currentTenant = context.RequestServices.GetService<ICurrentTenant>();
            var rawBody = await HttpLogContextHelper.ReadRawBodyAsync(context.Request, CancellationToken.None);
            var requestParams = LogSanitizer.SanitizeRequestParams(context.Request.QueryString.Value, rawBody);

            queue.Enqueue(new ExLogEntry
            {
                TenantId = currentTenant?.TenantId ?? currentUser?.TenantId,
                ExceptionType = ex.GetType().FullName ?? ex.GetType().Name,
                Message = LogSanitizer.Truncate(ex.Message, 2000) ?? string.Empty,
                StackTrace = ex.ToString(),
                Method = context.Request.Method,
                Url = context.Request.Path.Value ?? "/",
                RequestParams = requestParams,
                TraceId = TraceContext.CurrentTraceId ?? Activity.Current?.Id ?? context.TraceIdentifier,
                UserId = currentUser?.UserId,
                Ip = HttpLogContextHelper.GetClientIp(context),
                CreatedAt = DateTime.UtcNow
            });
        }
        catch
        {
            // Never let exception logging disrupt the 500 response
        }
    }

    private static async Task WriteJsonAsync<T>(HttpContext context, int statusCode, T payload)
        where T : IApiResult
    {
        if (context.Response.HasStarted)
            return;

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(context.Response.Body, payload, AdminJsonOptions.Default);
    }
}
