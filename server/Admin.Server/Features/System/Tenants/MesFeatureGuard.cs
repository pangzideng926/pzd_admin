using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.System.Tenants;

/// <summary>
/// 租户级 MES 模块开关（<see cref="SysTenant.EnableMes"/>）菜单与权限裁剪辅助类。
/// 默认关闭时隐藏 <c>/mes</c> 目录及工序、工艺路线、物料清单页面与按钮权限。
/// </summary>
public static class MesFeatureGuard
{
    public const string MesDirectoryPath = "/mes";
    private const string MesCodePrefix = "mes_";
    private const string MesLowCodePermissionPrefix = "lc:mes_";

    private static readonly string[] MesPageCodes =
    [
        "md_operation",
        "md_routing",
        "md_bom"
    ];

    private static readonly string[] MesPermissionPrefixes =
    [
        "mes:",
        "lc:md_operation:",
        "lc:md_routing:",
        "lc:md_bom:",
        MesLowCodePermissionPrefix
    ];

    public static bool IsMesPageCode(string? pageCode)
    {
        if (string.IsNullOrWhiteSpace(pageCode))
        {
            return false;
        }

        var trimmed = pageCode.Trim();
        return trimmed.StartsWith(MesCodePrefix, StringComparison.OrdinalIgnoreCase)
               || MesPageCodes.Any(code => string.Equals(code, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsMesDocType(string? docTypeCode)
    {
        if (string.IsNullOrWhiteSpace(docTypeCode))
        {
            return false;
        }

        var trimmed = docTypeCode.Trim();
        return trimmed.StartsWith(MesCodePrefix, StringComparison.OrdinalIgnoreCase)
               || MesPageCodes.Any(code => string.Equals(code, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public static async Task EnsureMesEnabledAsync(
        ISqlSugarClient db,
        long tenantId,
        CancellationToken ct = default)
    {
        if (!await IsTenantMesEnabledAsync(db, tenantId, ct))
        {
            throw new BizException(
                "当前租户未开启 MES 生产制造功能",
                StatusCodes.Status403Forbidden,
                StatusCodes.Status403Forbidden);
        }
    }

    public static async Task EnsurePageAllowedForTenantAsync(
        ISqlSugarClient db,
        long tenantId,
        string? pageCode,
        CancellationToken ct = default)
    {
        if (!IsMesPageCode(pageCode))
        {
            return;
        }

        await EnsureMesEnabledAsync(db, tenantId, ct);
    }

    public static async Task EnsureDocTypeAllowedForTenantAsync(
        ISqlSugarClient db,
        long tenantId,
        string? docTypeCode,
        CancellationToken ct = default)
    {
        if (!IsMesDocType(docTypeCode))
        {
            return;
        }

        await EnsureMesEnabledAsync(db, tenantId, ct);
    }

    public static bool IsMesPermission(string? permissionCode)
    {
        if (string.IsNullOrWhiteSpace(permissionCode))
        {
            return false;
        }

        var trimmed = permissionCode.Trim();
        return MesPermissionPrefixes.Any(prefix => trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsMesMenu(SysMenu menu, IReadOnlySet<long>? mesDirectoryIds = null)
    {
        if (mesDirectoryIds is not null && (mesDirectoryIds.Contains(menu.Id) || mesDirectoryIds.Contains(menu.ParentId)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(menu.Path))
        {
            var p = menu.Path.Trim();
            if (string.Equals(p, MesDirectoryPath, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(MesDirectoryPath + "/", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith($"/lc/{MesCodePrefix}", StringComparison.OrdinalIgnoreCase)
                || MesPageCodes.Any(code => string.Equals(p, $"/lc/{code}", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return IsMesPermission(menu.PermissionCode);
    }

    public static IEnumerable<SysMenu> FilterMenusIfDisabled(IEnumerable<SysMenu> menus, bool enableMes)
    {
        if (enableMes)
        {
            return menus;
        }

        var list = menus as IReadOnlyList<SysMenu> ?? menus.ToList();
        var mesRootAndChildIds = new HashSet<long>();
        foreach (var m in list)
        {
            if (IsMesMenu(m))
            {
                mesRootAndChildIds.Add(m.Id);
            }
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in list)
            {
                if (!mesRootAndChildIds.Contains(m.Id) && m.ParentId != 0 && mesRootAndChildIds.Contains(m.ParentId))
                {
                    mesRootAndChildIds.Add(m.Id);
                    changed = true;
                }
            }
        }

        return list.Where(m => !mesRootAndChildIds.Contains(m.Id) && !IsMesMenu(m, mesRootAndChildIds));
    }

    public static async Task<bool> IsTenantMesEnabledAsync(
        ISqlSugarClient db,
        long tenantId,
        CancellationToken ct = default)
    {
        if (tenantId <= 0)
        {
            return false;
        }

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Id == tenantId && !t.IsDeleted)
                .FirstAsync(ct);

            return tenant?.EnableMes ?? false;
        }
    }
}
