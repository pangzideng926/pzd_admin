using Admin.Framework.Auth;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Tenants;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Controllers;

internal static class MesControllerGuard
{
    public static async Task EnsureMesEnabledAsync(
        ISqlSugarClient db,
        ICurrentUser currentUser,
        ICurrentTenant currentTenant,
        CancellationToken ct)
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        if (!await MesFeatureGuard.IsTenantMesEnabledAsync(db, tenantId, ct))
        {
            throw new BizException(
                "当前租户未开启 MES 生产制造功能",
                StatusCodes.Status403Forbidden,
                StatusCodes.Status403Forbidden);
        }
    }
}
