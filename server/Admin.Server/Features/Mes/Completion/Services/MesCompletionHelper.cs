using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Params;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Mes.Completion.Services;

/// <summary>
/// MES 完工入库与谱系追溯共用校验与分仓数据权限辅助。
/// </summary>
internal static class MesCompletionHelper
{
    public static long ResolveTenantId(ICurrentTenant currentTenant, ICurrentUser currentUser)
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    public static bool TryGetRestrictedWarehouses(IDataScopeContext? dataScopeContext, out IReadOnlyList<long> allowedWarehouseIds)
    {
        if (dataScopeContext is { IsFilterEnabled: true } && !dataScopeContext.Current.IsAllWarehouses)
        {
            allowedWarehouseIds = dataScopeContext.Current.AllowedWarehouseIds;
            return true;
        }

        allowedWarehouseIds = [];
        return false;
    }

    public static void EnsureWarehouseAccess(IDataScopeContext? dataScopeContext, params long?[] warehouseIds)
    {
        if (!TryGetRestrictedWarehouses(dataScopeContext, out _))
        {
            return;
        }

        var scope = dataScopeContext!.Current;
        foreach (var whId in warehouseIds)
        {
            if (whId is > 0 && !scope.HasWarehouseAccess(whId.Value))
            {
                throw new BizException("当前用户无权操作所选仓库的单据或库存", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }
        }
    }

    public static async Task EnsureSelfAuditAllowedAsync(
        IParamResolver paramResolver,
        long createdBy,
        long currentUserId,
        long? warehouseId,
        CancellationToken ct)
    {
        if (createdBy <= 0 || createdBy != currentUserId)
        {
            return;
        }

        var ctx = warehouseId is > 0
            ? new ParamResolveContext(WarehouseId: warehouseId.Value)
            : ParamResolveContext.Empty;

        try
        {
            var raw = await paramResolver.GetRawAsync("doc.forbid_self_audit", ctx, ct);
            var trimmed = raw.Trim();
            if (string.Equals(trimmed, "1", StringComparison.Ordinal)
                || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new BizException("已启用禁止自审，制单人不能审核自己创建的单据", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }
        }
        catch (BizException ex) when (ex.Code == 404)
        {
            // 未配置该参数时默认不限制
        }
    }

    public static async Task<bool> IsAdminOrHasPermissionAsync(
        ISqlSugarClient db,
        IPermissionProvider permissionProvider,
        long tenantId,
        long userId,
        string permissionCode,
        CancellationToken ct)
    {
        if (userId <= 0)
        {
            return false;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted && u.Status == 1)
                .FirstAsync(ct);

            if (user is null)
            {
                return false;
            }

            if (user.IsSuperAdmin)
            {
                return true;
            }

            if (user.TenantId != tenantId)
            {
                return false;
            }

            if (user.IsTenantAdmin)
            {
                return true;
            }
        }

        var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        return perms.Contains(permissionCode, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<MdWarehouse> RequireEnabledWarehouseAsync(
        ISqlSugarClient db,
        long tenantId,
        long warehouseId,
        string roleLabel,
        CancellationToken ct)
    {
        if (warehouseId <= 0)
        {
            throw new BizException($"{roleLabel}不能为空", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        var wh = await db.Queryable<MdWarehouse>()
            .Where(w => w.Id == warehouseId && w.TenantId == tenantId && !w.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException($"指定的{roleLabel}不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (wh.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"{roleLabel}「{wh.Code}」已停用", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        return wh;
    }

    public static async Task<long> ResolveAndValidateLocationAsync(
        ISqlSugarClient db,
        long tenantId,
        long warehouseId,
        long? requestedLocationId,
        long? materialDefaultLocationId,
        CancellationToken ct)
    {
        if (requestedLocationId is > 0)
        {
            var loc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == requestedLocationId.Value && l.TenantId == tenantId && !l.IsDeleted)
                .FirstAsync(ct)
                ?? throw new BizException("指定的库位不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (loc.Status != MasterDataStatus.Enabled)
            {
                throw new BizException($"库位「{loc.Code}」已停用", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            if (loc.WarehouseId != warehouseId)
            {
                throw new BizException($"库位「{loc.Code}」不属于所选仓库", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
            }

            return loc.Id;
        }

        if (materialDefaultLocationId is > 0)
        {
            var defLoc = await db.Queryable<MdLocation>()
                .Where(l => l.Id == materialDefaultLocationId.Value
                            && l.WarehouseId == warehouseId
                            && l.TenantId == tenantId
                            && !l.IsDeleted
                            && l.Status == MasterDataStatus.Enabled)
                .FirstAsync(ct);
            if (defLoc is not null)
            {
                return defLoc.Id;
            }
        }

        var whDefault = await db.Queryable<MdLocation>()
            .Where(l => l.WarehouseId == warehouseId
                        && l.TenantId == tenantId
                        && !l.IsDeleted
                        && l.Status == MasterDataStatus.Enabled)
            .OrderByDescending(l => l.IsDefault)
            .OrderBy(l => l.Id)
            .FirstAsync(ct);

        if (whDefault is null)
        {
            throw new BizException("所选仓库下未找到可用库位，请指定库位", StatusCodes.Status422UnprocessableEntity, StatusCodes.Status422UnprocessableEntity);
        }

        return whDefault.Id;
    }

    public static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
