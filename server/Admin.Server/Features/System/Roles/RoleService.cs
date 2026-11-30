using Admin.Framework.Auth;
using Admin.Framework.DataScope;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Roles;

public interface IRoleService
{
    Task<PagedResult<RoleDto>> GetPageAsync(RolePageQuery query, CancellationToken ct = default);
    Task<List<RoleDto>> GetAllAsync(int? status = null, CancellationToken ct = default);
    Task<RoleDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<RoleDto> CreateAsync(RoleSaveRequest request, CancellationToken ct = default);
    Task<RoleDto> UpdateAsync(long id, RoleSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class RoleService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IMemoryCache cache) : IRoleService
{
    public async Task<PagedResult<RoleDto>> GetPageAsync(RolePageQuery query, CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<SysRole>()
            .WhereIF(!string.IsNullOrEmpty(keyword), r => r.Name.Contains(keyword!) || r.Code.Contains(keyword!))
            .WhereIF(query.Status.HasValue, r => r.Status == query.Status!.Value)
            .OrderBy(r => r.Sort)
            .OrderBy(r => r.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<RoleDto>
        {
            Items = items.Select(r => MapDto(r, null, null)).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<RoleDto>> GetAllAsync(int? status = null, CancellationToken ct = default)
    {
        var items = await db.Queryable<SysRole>()
            .WhereIF(status.HasValue, r => r.Status == status!.Value)
            .OrderBy(r => r.Sort)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        return items.Select(r => MapDto(r, null, null)).ToList();
    }

    public async Task<RoleDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var role = await db.Queryable<SysRole>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("角色不存在", 404, 404);

        var menuIds = await db.Queryable<SysRoleMenu>()
            .Where(rm => rm.RoleId == id)
            .Select(rm => rm.MenuId)
            .ToListAsync(ct);

        var orgIds = await db.Queryable<SysRoleOrg>()
            .Where(ro => ro.RoleId == id)
            .Select(ro => ro.OrgId)
            .ToListAsync(ct);

        return MapDto(role, menuIds, orgIds);
    }

    public async Task<RoleDto> CreateAsync(RoleSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysRole>().AnyAsync(r => r.Code == code, ct);
        if (exists)
        {
            throw new BizException($"角色编码 '{code}' 已存在");
        }

        var menuIds = request.MenuIds?.Distinct().ToList() ?? [];
        var orgIds = request.DataScope == DataScopeType.Custom
            ? (request.OrgIds?.Distinct().ToList() ?? [])
            : [];

        await ValidateMenuAndOrgIdsAsync(menuIds, orgIds, ct);

        var role = new SysRole
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Name = request.Name.Trim(),
            Code = code,
            DataScope = request.DataScope,
            Sort = request.Sort,
            Status = request.Status,
            Remark = request.Remark
        };

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Insertable(role).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (menuIds.Count > 0)
            {
                var roleMenus = menuIds.Select(mId => new SysRoleMenu
                {
                    RoleId = role.Id,
                    MenuId = mId
                }).ToList();
                await db.Insertable(roleMenus).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }

            if (orgIds.Count > 0)
            {
                var roleOrgs = orgIds.Select(oId => new SysRoleOrg
                {
                    RoleId = role.Id,
                    OrgId = oId
                }).ToList();
                await db.Insertable(roleOrgs).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        });

        InvalidateTenantVersion();
        return MapDto(role, menuIds, orgIds);
    }

    public async Task<RoleDto> UpdateAsync(long id, RoleSaveRequest request, CancellationToken ct = default)
    {
        var role = await db.Queryable<SysRole>()
            .Where(r => r.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("角色不存在", 404, 404);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<SysRole>()
            .AnyAsync(r => r.Code == code && r.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"角色编码 '{code}' 已存在");
        }

        var menuIds = request.MenuIds?.Distinct().ToList();
        var orgIds = request.DataScope == DataScopeType.Custom
            ? request.OrgIds?.Distinct().ToList()
            : [];

        await ValidateMenuAndOrgIdsAsync(menuIds ?? [], orgIds ?? [], ct);

        role.Name = request.Name.Trim();
        role.Code = code;
        role.DataScope = request.DataScope;
        role.Sort = request.Sort;
        role.Status = request.Status;
        role.Remark = request.Remark;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(role).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (menuIds is not null)
            {
                await db.SoftDeleteAsync<SysRoleMenu>(rm => rm.RoleId == id, currentUser.UserId);
                if (menuIds.Count > 0)
                {
                    var roleMenus = menuIds.Select(mId => new SysRoleMenu
                    {
                        RoleId = id,
                        MenuId = mId
                    }).ToList();
                    await db.Insertable(roleMenus).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
            }

            if (orgIds is not null)
            {
                await db.SoftDeleteAsync<SysRoleOrg>(ro => ro.RoleId == id, currentUser.UserId);
                if (orgIds.Count > 0)
                {
                    var roleOrgs = orgIds.Select(oId => new SysRoleOrg
                    {
                        RoleId = id,
                        OrgId = oId
                    }).ToList();
                    await db.Insertable(roleOrgs).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
            }
        });

        InvalidateTenantVersion();

        var finalMenuIds = menuIds ?? await db.Queryable<SysRoleMenu>()
            .Where(rm => rm.RoleId == id)
            .Select(rm => rm.MenuId)
            .ToListAsync(ct);
        var finalOrgIds = orgIds ?? [];

        return MapDto(role, finalMenuIds, finalOrgIds);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysRole>().AnyAsync(r => r.Id == id, ct);
        if (!exists)
        {
            throw new BizException("角色不存在", 404, 404);
        }

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteByIdAsync<SysRole>(id, currentUser.UserId);
            await db.SoftDeleteAsync<SysRoleMenu>(rm => rm.RoleId == id, currentUser.UserId);
            await db.SoftDeleteAsync<SysRoleOrg>(ro => ro.RoleId == id, currentUser.UserId);
            await db.SoftDeleteAsync<SysUserRole>(ur => ur.RoleId == id, currentUser.UserId);
        });

        InvalidateTenantVersion();
    }

    private async Task ValidateMenuAndOrgIdsAsync(
        List<long> menuIds,
        List<long> orgIds,
        CancellationToken ct)
    {
        if (menuIds.Count > 0)
        {
            var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
            var allowedCount = await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenantId && menuIds.Contains(tm.MenuId))
                .Select(tm => tm.MenuId)
                .Distinct()
                .CountAsync(ct);

            if (allowedCount != menuIds.Count)
            {
                throw new BizException("角色分配的菜单超出了当前租户的可用菜单范围");
            }
        }

        if (orgIds.Count > 0)
        {
            var foundOrgCount = await db.Queryable<SysOrg>()
                .Where(o => orgIds.Contains(o.Id))
                .CountAsync(ct);

            if (foundOrgCount != orgIds.Count)
            {
                throw new BizException("自定义数据范围包含无效的机构ID");
            }
        }
    }

    private void InvalidateTenantVersion()
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        if (tenantId > 0)
        {
            CacheVersionHelper.IncrementTenantVersion(cache, tenantId);
        }
    }

    private static RoleDto MapDto(
        SysRole role,
        IReadOnlyList<long>? menuIds,
        IReadOnlyList<long>? orgIds)
        => new()
        {
            Id = role.Id,
            Name = role.Name,
            Code = role.Code,
            DataScope = role.DataScope,
            Sort = role.Sort,
            Status = role.Status,
            Remark = role.Remark,
            MenuIds = menuIds,
            OrgIds = orgIds,
            CreatedAt = role.CreatedAt
        };
}
