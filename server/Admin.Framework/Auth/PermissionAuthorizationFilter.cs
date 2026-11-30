using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Admin.Framework.Auth;

public sealed class PermissionAuthorizationFilter(
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var endpointMetadata = context.ActionDescriptor.EndpointMetadata;
        if (endpointMetadata.OfType<IAllowAnonymous>().Any())
            return;

        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            context.Result = new JsonResult(
                ApiResult.Fail(StatusCodes.Status401Unauthorized, "未登录或登录已过期")
                    .WithTraceId(TraceContext.CurrentTraceId))
            {
                StatusCode = StatusCodes.Status401Unauthorized
            };
            return;
        }

        var requiredPermissions = endpointMetadata.OfType<PermissionAttribute>().ToArray();
        if (requiredPermissions.Length == 0)
            return;

        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
            return;

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var userPermissions = await permissionProvider.GetPermissionsAsync(
            currentUser.UserId.Value,
            tenantId,
            context.HttpContext.RequestAborted);

        foreach (var permission in requiredPermissions)
        {
            if (!userPermissions.Contains(permission.Code))
            {
                context.Result = new JsonResult(
                    ApiResult.Fail(StatusCodes.Status403Forbidden, "没有操作权限")
                        .WithTraceId(TraceContext.CurrentTraceId))
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
                return;
            }
        }
    }
}
