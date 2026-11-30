using Admin.Framework.Auth;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Admin.Server.Features.System.Tenants;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class SuperAdminOnlyAttribute : Attribute, IAsyncAuthorizationFilter, IOrderedFilter
{
    public int Order => 10;

    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var currentUser = context.HttpContext.RequestServices.GetRequiredService<ICurrentUser>();

        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            context.Result = new JsonResult(ApiResult.Fail(StatusCodes.Status401Unauthorized, "未登录或登录已过期"))
            {
                StatusCode = StatusCodes.Status401Unauthorized
            };
            return Task.CompletedTask;
        }

        if (!currentUser.IsSuperAdmin)
        {
            context.Result = new JsonResult(ApiResult.Fail(StatusCodes.Status403Forbidden, "仅平台超级管理员可操作"))
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
        }

        return Task.CompletedTask;
    }
}
