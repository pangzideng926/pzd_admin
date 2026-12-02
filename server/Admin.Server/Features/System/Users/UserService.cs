using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using Admin.Server.Features.System.Auth.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Users;

public interface IUserService
{
    Task<PagedResult<UserDto>> GetPageAsync(UserPageQuery query, CancellationToken ct = default);
    Task<UserDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<UserDto> CreateAsync(UserSaveRequest request, CancellationToken ct = default);
    Task<UserDto> UpdateAsync(long id, UserSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task ResetPasswordAsync(long id, ResetPasswordRequest request, CancellationToken ct = default);
    Task ForceLogoutAsync(long id, ForceLogoutRequest? request, CancellationToken ct = default);
}

public sealed class UserService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IMemoryCache cache) : IUserService
{
    public async Task<PagedResult<UserDto>> GetPageAsync(UserPageQuery query, CancellationToken ct = default)
    {
        List<long>? filterOrgIds = null;
        if (query.OrgId.HasValue && query.OrgId.Value > 0)
        {
            var org = await db.Queryable<SysOrg>()
                .Where(o => o.Id == query.OrgId.Value)
                .FirstAsync(ct);

            if (org is not null && !string.IsNullOrEmpty(org.TreePath))
            {
                filterOrgIds = await db.Queryable<SysOrg>()
                    .Where(o => o.TreePath.StartsWith(org.TreePath))
                    .Select(o => o.Id)
                    .ToListAsync(ct);
            }
            else
            {
                filterOrgIds = [query.OrgId.Value];
            }
        }

        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<SysUser>()
            .WhereIF(filterOrgIds is not null, u => filterOrgIds!.Contains(u.OrgId))
            .WhereIF(query.Status.HasValue, u => u.Status == query.Status!.Value)
            .WhereIF(!string.IsNullOrEmpty(keyword), u =>
                u.Account.Contains(keyword!)
                || u.Name.Contains(keyword!)
                || (u.Phone != null && u.Phone.Contains(keyword!))
                || (u.Email != null && u.Email.Contains(keyword!)))
            .OrderByDescending(u => u.Id);

        RefAsync<int> total = 0;
        var users = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        if (users.Count == 0)
        {
            return new PagedResult<UserDto>
            {
                Items = [],
                Total = total.Value,
                Page = query.Page,
                PageSize = query.PageSize
            };
        }

        var userIds = users.Select(u => u.Id).ToList();
        var orgIds = users.Where(u => u.OrgId > 0).Select(u => u.OrgId).Distinct().ToList();

        var orgNames = orgIds.Count > 0
            ? (await db.Queryable<SysOrg>().Where(o => orgIds.Contains(o.Id)).ToListAsync(ct))
                .ToDictionary(o => o.Id, o => o.Name)
            : new Dictionary<long, string>();

        var userRoles = await db.Queryable<SysUserRole>()
            .Where(ur => userIds.Contains(ur.UserId))
            .ToListAsync(ct);
        var rolesByUser = userRoles
            .GroupBy(ur => ur.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<long>)g.Select(x => x.RoleId).ToList());

        var userPosts = await db.Queryable<SysUserPost>()
            .Where(up => userIds.Contains(up.UserId))
            .ToListAsync(ct);
        var postsByUser = userPosts
            .GroupBy(up => up.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<long>)g.Select(x => x.PostId).ToList());

        var userWarehouses = await db.Queryable<SysUserWarehouse>()
            .Where(uw => userIds.Contains(uw.UserId))
            .ToListAsync(ct);
        var whIdsByUser = userWarehouses
            .GroupBy(uw => uw.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<long>)g.Select(x => x.WarehouseId).ToList());

        var allWhIds = userWarehouses.Select(uw => uw.WarehouseId).Distinct().ToList();
        var whNameMap = allWhIds.Count > 0
            ? (await db.Queryable<MdWarehouse>().Where(w => allWhIds.Contains(w.Id)).ToListAsync(ct))
                .ToDictionary(w => w.Id, w => w.Name)
            : new Dictionary<long, string>();

        var items = users.Select(u =>
        {
            var uWhIds = whIdsByUser.TryGetValue(u.Id, out var wIds) ? wIds : [];
            var uWhNames = uWhIds
                .Select(wId => whNameMap.TryGetValue(wId, out var wName) ? wName : null)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .ToList();
            return MapDto(
                u,
                u.OrgId > 0 && orgNames.TryGetValue(u.OrgId, out var orgName) ? orgName : null,
                rolesByUser.TryGetValue(u.Id, out var rIds) ? rIds : [],
                postsByUser.TryGetValue(u.Id, out var pIds) ? pIds : [],
                uWhIds,
                uWhNames);
        }).ToList();

        return new PagedResult<UserDto>
        {
            Items = items,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<UserDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var user = await db.Queryable<SysUser>()
            .Where(u => u.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("用户不存在", 404, 404);

        return await BuildUserDtoAsync(user, ct);
    }

    public async Task<UserDto> CreateAsync(UserSaveRequest request, CancellationToken ct = default)
    {
        ValidatePasswordPolicy(request.Password, "密码");

        var account = request.Account.Trim();
        bool accountExists;
        using (db.WithoutDataScopeFilter())
        {
            accountExists = await db.Queryable<SysUser>()
                .AnyAsync(u => u.Account == account, ct);
        }

        if (accountExists)
        {
            throw new BizException($"账号 '{account}' 已存在");
        }

        var orgId = request.OrgId.GetValueOrDefault();
        if (orgId > 0)
        {
            var orgExists = await db.Queryable<SysOrg>().AnyAsync(o => o.Id == orgId, ct);
            if (!orgExists)
            {
                throw new BizException("所属机构不存在");
            }
        }

        var roleIds = request.RoleIds?.Distinct().ToList() ?? [];
        var postIds = request.PostIds?.Distinct().ToList() ?? [];
        var warehouseIds = request.WarehouseIds?.Distinct().ToList() ?? [];
        await ValidateRoleAndPostIdsAsync(roleIds, postIds, warehouseIds, ct);

        var user = new SysUser
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            OrgId = orgId,
            Account = account,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            Name = request.Name.Trim(),
            Phone = request.Phone?.Trim(),
            Email = request.Email?.Trim(),
            Status = request.Status
        };

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Insertable(user).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (roleIds.Count > 0)
            {
                var roleLinks = roleIds.Select(rId => new SysUserRole
                {
                    UserId = user.Id,
                    RoleId = rId
                }).ToList();
                await db.Insertable(roleLinks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }

            if (postIds.Count > 0)
            {
                var postLinks = postIds.Select(pId => new SysUserPost
                {
                    UserId = user.Id,
                    PostId = pId
                }).ToList();
                await db.Insertable(postLinks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }

            if (warehouseIds.Count > 0)
            {
                var whLinks = warehouseIds.Select(wId => new SysUserWarehouse
                {
                    UserId = user.Id,
                    WarehouseId = wId
                }).ToList();
                await db.Insertable(whLinks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        });

        InvalidateTenantVersion();
        return await BuildUserDtoAsync(user, ct);
    }

    public async Task<UserDto> UpdateAsync(long id, UserSaveRequest request, CancellationToken ct = default)
    {
        var user = await db.Queryable<SysUser>()
            .Where(u => u.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("用户不存在", 404, 404);

        var account = request.Account.Trim();
        bool accountExists;
        using (db.WithoutDataScopeFilter())
        {
            accountExists = await db.Queryable<SysUser>()
                .AnyAsync(u => u.Account == account && u.Id != id, ct);
        }

        if (accountExists)
        {
            throw new BizException($"账号 '{account}' 已存在");
        }

        var orgId = request.OrgId.GetValueOrDefault();
        if (orgId > 0)
        {
            var orgExists = await db.Queryable<SysOrg>().AnyAsync(o => o.Id == orgId, ct);
            if (!orgExists)
            {
                throw new BizException("所属机构不存在");
            }
        }

        var roleIds = request.RoleIds?.Distinct().ToList();
        var postIds = request.PostIds?.Distinct().ToList();
        var warehouseIds = request.WarehouseIds?.Distinct().ToList();
        await ValidateRoleAndPostIdsAsync(roleIds ?? [], postIds ?? [], warehouseIds ?? [], ct);

        var now = DateTime.UtcNow;
        var isDisabling = request.Status == 0;

        user.OrgId = orgId;
        user.Account = account;
        user.Name = request.Name.Trim();
        user.Phone = request.Phone?.Trim();
        user.Email = request.Email?.Trim();
        user.Status = request.Status;
        if (isDisabling)
        {
            user.TokenInvalidBefore = now;
        }

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(user).EnableDiffLogEvent().ExecuteCommandAsync(ct);

            if (roleIds is not null)
            {
                await db.SoftDeleteAsync<SysUserRole>(ur => ur.UserId == id, currentUser.UserId);
                if (roleIds.Count > 0)
                {
                    var roleLinks = roleIds.Select(rId => new SysUserRole
                    {
                        UserId = id,
                        RoleId = rId
                    }).ToList();
                    await db.Insertable(roleLinks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
            }

            if (postIds is not null)
            {
                await db.SoftDeleteAsync<SysUserPost>(up => up.UserId == id, currentUser.UserId);
                if (postIds.Count > 0)
                {
                    var postLinks = postIds.Select(pId => new SysUserPost
                    {
                        UserId = id,
                        PostId = pId
                    }).ToList();
                    await db.Insertable(postLinks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
            }

            if (warehouseIds is not null)
            {
                await db.SoftDeleteAsync<SysUserWarehouse>(uw => uw.UserId == id, currentUser.UserId);
                if (warehouseIds.Count > 0)
                {
                    var whLinks = warehouseIds.Select(wId => new SysUserWarehouse
                    {
                        UserId = id,
                        WarehouseId = wId
                    }).ToList();
                    await db.Insertable(whLinks).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
            }

            if (isDisabling)
            {
                await RevokeRefreshTokensAsync(id, client: null, now, ct);
            }
        });

        InvalidateTenantVersion();
        return await BuildUserDtoAsync(user, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var user = await db.Queryable<SysUser>()
            .Where(u => u.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("用户不存在", 404, 404);

        if (currentUser.UserId == id)
        {
            throw new BizException("不能删除当前登录用户");
        }

        if (user.IsSuperAdmin)
        {
            throw new BizException("不能删除平台超级管理员");
        }

        var now = DateTime.UtcNow;
        user.TokenInvalidBefore = now;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(user).ExecuteCommandAsync(ct);
            await db.SoftDeleteByIdAsync<SysUser>(id, currentUser.UserId);
            await db.SoftDeleteAsync<SysUserRole>(ur => ur.UserId == id, currentUser.UserId);
            await db.SoftDeleteAsync<SysUserPost>(up => up.UserId == id, currentUser.UserId);
            await db.SoftDeleteAsync<SysUserWarehouse>(uw => uw.UserId == id, currentUser.UserId);
            await RevokeRefreshTokensAsync(id, client: null, now, ct);
        });

        InvalidateTenantVersion();
    }

    public async Task ResetPasswordAsync(long id, ResetPasswordRequest request, CancellationToken ct = default)
    {
        ValidatePasswordPolicy(request.Password, "新密码");

        var user = await db.Queryable<SysUser>()
            .Where(u => u.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("用户不存在", 404, 404);

        var now = DateTime.UtcNow;
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);
        user.TokenInvalidBefore = now;
        user.FailedCount = 0;
        user.LockoutEnd = null;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.Updateable(user).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            await RevokeRefreshTokensAsync(id, client: null, now, ct);
        });
    }

    private static void ValidatePasswordPolicy(string? password, string label)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new BizException($"{label}不能为空", 400, 400);
        }

        if (password.Length < 6)
        {
            throw new BizException($"{label}长度至少 6 位", 400, 400);
        }

        if (password.Length > 128)
        {
            throw new BizException($"{label}长度不能超过128个字符", 400, 400);
        }
    }

    public async Task ForceLogoutAsync(long id, ForceLogoutRequest? request, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysUser>().AnyAsync(u => u.Id == id, ct);
        if (!exists)
        {
            throw new BizException("用户不存在", 404, 404);
        }

        string? normalizedClient = null;
        string[] targetClients;
        if (!string.IsNullOrWhiteSpace(request?.Client))
        {
            normalizedClient = request.Client.Trim().ToLowerInvariant();
            if (normalizedClient is not (AuthClients.Web or AuthClients.App))
            {
                throw new BizException("无效的终端类型，仅支持 web 或 app");
            }
            targetClients = [normalizedClient];
        }
        else
        {
            targetClients = [AuthClients.Web, AuthClients.App];
        }

        var now = DateTime.UtcNow;
        await RevokeRefreshTokensAsync(id, normalizedClient, now, ct);

        foreach (var client in targetClients)
        {
            cache.Set(CacheVersionHelper.TokenCutoffKey(id, client), now, TimeSpan.FromHours(24));
        }
    }

    private async Task ValidateRoleAndPostIdsAsync(
        List<long> roleIds,
        List<long> postIds,
        List<long> warehouseIds,
        CancellationToken ct)
    {
        if (roleIds.Count > 0)
        {
            var foundRoleCount = await db.Queryable<SysRole>()
                .Where(r => roleIds.Contains(r.Id))
                .CountAsync(ct);
            if (foundRoleCount != roleIds.Count)
            {
                throw new BizException("包含无效的角色ID");
            }
        }

        if (postIds.Count > 0)
        {
            var foundPostCount = await db.Queryable<SysPost>()
                .Where(p => postIds.Contains(p.Id))
                .CountAsync(ct);
            if (foundPostCount != postIds.Count)
            {
                throw new BizException("包含无效的岗位ID");
            }
        }

        if (warehouseIds.Count > 0)
        {
            var foundWhCount = await db.Queryable<MdWarehouse>()
                .Where(w => warehouseIds.Contains(w.Id))
                .CountAsync(ct);
            if (foundWhCount != warehouseIds.Count)
            {
                throw new BizException("包含无效的仓库ID");
            }
        }
    }

    private Task RevokeRefreshTokensAsync(long userId, string? client, DateTime now, CancellationToken ct)
    {
        var update = db.Updateable<SysRefreshToken>()
            .SetColumns(t => t.RevokedAt == now)
            .Where(t => t.UserId == userId && t.RevokedAt == null);

        if (!string.IsNullOrEmpty(client))
        {
            update = update.Where(t => t.Client == client);
        }

        return update.ExecuteCommandAsync(ct);
    }

    private async Task<UserDto> BuildUserDtoAsync(SysUser user, CancellationToken ct)
    {
        string? orgName = null;
        if (user.OrgId > 0)
        {
            var org = await db.Queryable<SysOrg>().Where(o => o.Id == user.OrgId).FirstAsync(ct);
            orgName = org?.Name;
        }

        var roleIds = await db.Queryable<SysUserRole>()
            .Where(ur => ur.UserId == user.Id)
            .Select(ur => ur.RoleId)
            .ToListAsync(ct);

        var postIds = await db.Queryable<SysUserPost>()
            .Where(up => up.UserId == user.Id)
            .Select(up => up.PostId)
            .ToListAsync(ct);

        var warehouseIds = await db.Queryable<SysUserWarehouse>()
            .Where(uw => uw.UserId == user.Id)
            .Select(uw => uw.WarehouseId)
            .ToListAsync(ct);

        var warehouseNames = warehouseIds.Count > 0
            ? await db.Queryable<MdWarehouse>()
                .Where(w => warehouseIds.Contains(w.Id))
                .Select(w => w.Name)
                .ToListAsync(ct)
            : [];

        return MapDto(user, orgName, roleIds, postIds, warehouseIds, warehouseNames);
    }

    private void InvalidateTenantVersion()
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        if (tenantId > 0)
        {
            CacheVersionHelper.IncrementTenantVersion(cache, tenantId);
        }
    }

    private static UserDto MapDto(
        SysUser user,
        string? orgName,
        IReadOnlyList<long> roleIds,
        IReadOnlyList<long> postIds,
        IReadOnlyList<long> warehouseIds,
        IReadOnlyList<string> warehouseNames)
        => new()
        {
            Id = user.Id,
            TenantId = user.TenantId,
            OrgId = user.OrgId > 0 ? user.OrgId : null,
            OrgName = orgName,
            Account = user.Account,
            Name = user.Name,
            Phone = user.Phone,
            Email = user.Email,
            Status = user.Status,
            IsSuperAdmin = user.IsSuperAdmin,
            IsTenantAdmin = user.IsTenantAdmin,
            RoleIds = roleIds,
            PostIds = postIds,
            WarehouseIds = warehouseIds,
            WarehouseNames = warehouseNames,
            CreatedAt = user.CreatedAt
        };
}
