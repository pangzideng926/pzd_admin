using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Microsoft.AspNetCore.Http;

namespace Admin.Framework.DataScope;

public sealed class DataScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant,
        IDataScopeContext dataScopeContext,
        IDataScopeProvider dataScopeProvider)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            await next(context);
            return;
        }

        EffectiveDataScope effectiveScope;
        if (currentUser.IsSuperAdmin || currentUser.IsTenantAdmin)
        {
            effectiveScope = EffectiveDataScope.All();
        }
        else
        {
            var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
            effectiveScope = await dataScopeProvider.GetEffectiveScopeAsync(
                currentUser.UserId.Value,
                tenantId,
                currentUser.OrgId,
                context.RequestAborted);
        }

        using (dataScopeContext.Change(effectiveScope))
        {
            await next(context);
        }
    }
}
