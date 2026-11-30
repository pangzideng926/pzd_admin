using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Http;

namespace Admin.Framework.Tenancy;

public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public const string TenantHeaderName = "X-Tenant-Id";

    public async Task InvokeAsync(
        HttpContext context,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant)
    {
        long? resolvedTenantId = currentUser.TenantId;

        if (context.Request.Headers.TryGetValue(TenantHeaderName, out var headerValues))
        {
            var rawHeader = headerValues.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(rawHeader))
            {
                var parsed = long.TryParse(rawHeader, out var headerTenantId);

                if (currentUser.IsAuthenticated)
                {
                    if (currentUser.IsSuperAdmin)
                    {
                        if (!parsed)
                        {
                            await WriteForbiddenAsync(context, "无效的租户标识");
                            return;
                        }
                        resolvedTenantId = headerTenantId;
                    }
                    else if (!parsed || headerTenantId != currentUser.TenantId)
                    {
                        await WriteForbiddenAsync(context, "无权访问其他租户数据");
                        return;
                    }
                }
            }
        }

        using (currentTenant.Change(resolvedTenantId))
        {
            await next(context);
        }
    }

    private static async Task WriteForbiddenAsync(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            ApiResult.Fail(StatusCodes.Status403Forbidden, message),
            AdminJsonOptions.Default);
    }
}
