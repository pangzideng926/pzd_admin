using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Menus;

public interface IMenuService
{
    Task<IReadOnlyList<MenuTreeNodeDto>> GetTreeAsync(string? client, bool tenantAvailable, CancellationToken cancellationToken = default);
    Task<MenuTreeNodeDto> GetByIdAsync(long id, CancellationToken cancellationToken = default);
    Task<MenuTreeNodeDto> CreateAsync(MenuSaveRequest request, CancellationToken cancellationToken = default);
    Task<MenuTreeNodeDto> UpdateAsync(long id, MenuSaveRequest request, CancellationToken cancellationToken = default);
    Task DeleteAsync(long id, CancellationToken cancellationToken = default);
}

public sealed class MenuService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMemoryCache cache) : IMenuService
{
    public async Task<IReadOnlyList<MenuTreeNodeDto>> GetTreeAsync(
        string? client,
        bool tenantAvailable,
        CancellationToken cancellationToken = default)
    {
        var allMenus = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted)
            .ToListAsync(cancellationToken);

        IEnumerable<SysMenu> filtered = allMenus;

        var restrictToTenant = tenantAvailable || !currentUser.IsSuperAdmin;
        if (restrictToTenant)
        {
            var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
            using (db.WithoutTenantFilter())
            {
                var allowedIds = (await db.Queryable<SysTenantMenu>()
                        .Where(tm => tm.TenantId == tenantId && !tm.IsDeleted)
                        .Select(tm => tm.MenuId)
                        .ToListAsync(cancellationToken))
                    .ToHashSet();

                filtered = filtered.Where(m => allowedIds.Contains(m.Id));
            }

            var enableMes = await MesFeatureGuard.IsTenantMesEnabledAsync(db, tenantId, cancellationToken);
            filtered = MesFeatureGuard.FilterMenusIfDisabled(filtered, enableMes);
        }

        if (!string.IsNullOrWhiteSpace(client))
        {
            if (!MenuClientNames.TryParse(client, out var parsedClient))
                throw new BizException("适用终端只能为 web、mobile 或 all");

            filtered = parsedClient == MenuClient.All
                ? filtered.Where(m => m.Client == MenuClient.All)
                : filtered.Where(m => m.Client == parsedClient || m.Client == MenuClient.All);
        }

        return MenuTreeBuilder.BuildTree(filtered);
    }

    public async Task<MenuTreeNodeDto> GetByIdAsync(long id, CancellationToken cancellationToken = default)
    {
        var menu = await db.Queryable<SysMenu>()
            .Where(m => m.Id == id && !m.IsDeleted)
            .FirstAsync(cancellationToken)
            ?? throw new BizException("菜单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return MenuTreeBuilder.ToDto(menu);
    }

    public async Task<MenuTreeNodeDto> CreateAsync(MenuSaveRequest request, CancellationToken cancellationToken = default)
    {
        var parentId = request.ParentId ?? 0;
        var permCode = NormalizePermissionCode(request.PermissionCode);

        if (request.Type == MenuType.Button && string.IsNullOrWhiteSpace(permCode))
            throw new BizException("按钮类型菜单必须填写权限标识");

        if (!MenuClientNames.TryParse(request.Client, out var client))
            throw new BizException("适用终端只能为 web、mobile 或 all");

        if (permCode is not null)
        {
            var codeExists = await db.Queryable<SysMenu>()
                .AnyAsync(m => !m.IsDeleted && m.PermissionCode == permCode, cancellationToken);
            if (codeExists)
                throw new BizException($"权限标识 '{permCode}' 已存在");
        }

        if (parentId > 0)
        {
            var parentExists = await db.Queryable<SysMenu>()
                .AnyAsync(m => m.Id == parentId && !m.IsDeleted, cancellationToken);
            if (!parentExists)
                throw new BizException("上级菜单不存在");
        }

        var entity = new SysMenu
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            ParentId = parentId,
            Type = request.Type,
            Title = request.Title.Trim(),
            Path = NormalizeOptional(request.Path),
            Component = NormalizeOptional(request.Component),
            Icon = NormalizeOptional(request.Icon),
            PermissionCode = permCode,
            Sort = request.Sort,
            Visible = request.Visible,
            KeepAlive = request.KeepAlive,
            LowCodeFormId = request.LowCodeFormId,
            Client = client
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(cancellationToken);
        PermissionCacheKeys.BumpGlobalVersion(cache);

        return MenuTreeBuilder.ToDto(entity);
    }

    public async Task<MenuTreeNodeDto> UpdateAsync(long id, MenuSaveRequest request, CancellationToken cancellationToken = default)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => m.Id == id && !m.IsDeleted)
            .FirstAsync(cancellationToken)
            ?? throw new BizException("菜单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var parentId = request.ParentId ?? 0;
        if (parentId == id)
            throw new BizException("上级菜单不能是自身");

        var permCode = NormalizePermissionCode(request.PermissionCode);
        if (request.Type == MenuType.Button && string.IsNullOrWhiteSpace(permCode))
            throw new BizException("按钮类型菜单必须填写权限标识");

        if (!MenuClientNames.TryParse(request.Client, out var client))
            throw new BizException("适用终端只能为 web、mobile 或 all");

        if (permCode is not null)
        {
            var codeConflict = await db.Queryable<SysMenu>()
                .AnyAsync(m => m.Id != id && !m.IsDeleted && m.PermissionCode == permCode, cancellationToken);
            if (codeConflict)
                throw new BizException($"权限标识 '{permCode}' 已存在");
        }

        if (parentId > 0)
        {
            var allMenus = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted)
                .ToListAsync(cancellationToken);

            var byId = allMenus.ToDictionary(m => m.Id);
            if (!byId.ContainsKey(parentId))
                throw new BizException("上级菜单不存在");

            var cursor = parentId;
            while (cursor > 0 && byId.TryGetValue(cursor, out var node))
            {
                if (node.ParentId == id)
                    throw new BizException("上级菜单不能是当前菜单的子孙节点");
                cursor = node.ParentId;
            }
        }

        existing.ParentId = parentId;
        existing.Type = request.Type;
        existing.Title = request.Title.Trim();
        existing.Path = NormalizeOptional(request.Path);
        existing.Component = NormalizeOptional(request.Component);
        existing.Icon = NormalizeOptional(request.Icon);
        existing.PermissionCode = permCode;
        existing.Sort = request.Sort;
        existing.Visible = request.Visible;
        existing.KeepAlive = request.KeepAlive;
        existing.LowCodeFormId = request.LowCodeFormId;
        existing.Client = client;

        await db.Updateable(existing)
            .UpdateColumns(m => new
            {
                m.ParentId,
                m.Type,
                m.Title,
                m.Path,
                m.Component,
                m.Icon,
                m.PermissionCode,
                m.Sort,
                m.Visible,
                m.KeepAlive,
                m.LowCodeFormId,
                m.Client,
                m.UpdatedAt,
                m.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(cancellationToken);

        PermissionCacheKeys.BumpGlobalVersion(cache);
        return MenuTreeBuilder.ToDto(existing);
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var existing = await db.Queryable<SysMenu>()
            .Where(m => m.Id == id && !m.IsDeleted)
            .FirstAsync(cancellationToken)
            ?? throw new BizException("菜单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var hasChildren = await db.Queryable<SysMenu>()
            .AnyAsync(m => m.ParentId == id && !m.IsDeleted, cancellationToken);
        if (hasChildren)
            throw new BizException("存在子菜单，请先删除子菜单");

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            await db.SoftDeleteByIdAsync<SysMenu>(existing.Id, currentUser.UserId);

            using (db.WithoutTenantFilter())
            {
                await db.Deleteable<SysTenantMenu>()
                    .Where(tm => tm.MenuId == existing.Id)
                    .ExecuteCommandAsync(cancellationToken);

                await db.Deleteable<SysRoleMenu>()
                    .Where(rm => rm.MenuId == existing.Id)
                    .ExecuteCommandAsync(cancellationToken);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("删除菜单失败");

        PermissionCacheKeys.BumpGlobalVersion(cache);
    }

    private static string? NormalizePermissionCode(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
