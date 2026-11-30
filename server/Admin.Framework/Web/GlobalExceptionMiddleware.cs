using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Admin.Framework.Web;

public sealed class GlobalExceptionMiddleware(
    RequestDelegate next,
    ILogger<GlobalExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (BizException ex)
        {
            await WriteJsonAsync(context, ex.HttpStatusCode, ApiResult.Fail(ex.Code, ex.Message));
        }
        catch (ValidationException ex)
        {
            await WriteJsonAsync(
                context,
                StatusCodes.Status400BadRequest,
                ValidationErrorFormatter.ToApiResult(ex.Errors));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);
            await WriteJsonAsync(
                context,
                StatusCodes.Status500InternalServerError,
                ApiResult.Fail(StatusCodes.Status500InternalServerError, "服务器内部错误"));
        }
    }

    private static async Task WriteJsonAsync(HttpContext context, int statusCode, ApiResult payload)
    {
        if (context.Response.HasStarted)
            return;

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(context.Response.Body, payload, AdminJsonOptions.Default);
    }
}
