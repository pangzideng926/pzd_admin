using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Admin.Server.Persistence;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Tenants;

public interface ITenantService
{
    Task<PagedResult<TenantDto>> GetPagedAsync(TenantQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TenantDto>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<TenantDto> GetByIdAsync(long id, CancellationToken cancellationToken = default);
    Task<TenantDto> CreateAsync(TenantSaveRequest request, CancellationToken cancellationToken = default);
    Task<TenantDto> UpdateAsync(long id, TenantSaveRequest request, CancellationToken cancellationToken = default);
    Task DeleteAsync(long id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<long>> GetMenuIdsAsync(long id, CancellationToken cancellationToken = default);
    Task SetMenusAsync(long id, IReadOnlyCollection<long> menuIds, CancellationToken cancellationToken = default);
}

public sealed class TenantService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    IMemoryCache cache,
    IDocTypeRegistry? docTypeRegistry = null) : ITenantService
{
    public async Task<PagedResult<TenantDto>> GetPagedAsync(TenantQuery query, CancellationToken cancellationToken = default)
    {
        var q = db.Queryable<SysTenant>()
            .Where(t => !t.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var kw = query.Keyword.Trim();
            q = q.Where(t => t.Name.Contains(kw) || t.Code.Contains(kw));
        }

        if (query.Status.HasValue)
            q = q.Where(t => t.Status == query.Status.Value);

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(t => t.CreatedAt)
            .OrderByDescending(t => t.Id)
            .ToPageListAsync(query.Page, query.PageSize, total, cancellationToken);

        return new PagedResult<TenantDto>
        {
            Items = rows.Select(ToDto).ToArray(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<IReadOnlyList<TenantDto>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Queryable<SysTenant>()
            .Where(t => !t.IsDeleted)
            .OrderBy(t => t.CreatedAt)
            .OrderBy(t => t.Id)
            .ToListAsync(cancellationToken);

        return rows.Select(ToDto).ToArray();
    }

    public async Task<TenantDto> GetByIdAsync(long id, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Queryable<SysTenant>()
            .Where(t => t.Id == id && !t.IsDeleted)
            .FirstAsync(cancellationToken)
            ?? throw new BizException("租户不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToDto(tenant);
    }

    public async Task<TenantDto> CreateAsync(TenantSaveRequest request, CancellationToken cancellationToken = default)
    {
        var code = request.Code.Trim();
        var name = request.Name.Trim();

        var exists = await db.Queryable<SysTenant>()
            .AnyAsync(t => t.Code == code && !t.IsDeleted, cancellationToken);
        if (exists)
            throw new BizException($"租户编码 '{code}' 已存在");

        var adminAccount = string.IsNullOrWhiteSpace(request.AdminAccount)
            ? "admin"
            : request.AdminAccount.Trim();
        var adminPassword = string.IsNullOrWhiteSpace(request.AdminPassword)
            ? "Admin@123"
            : request.AdminPassword;
        var adminName = string.IsNullOrWhiteSpace(request.AdminName)
            ? $"{name}管理员"
            : request.AdminName.Trim();

        var tenantId = SnowFlakeSingle.Instance.NextId();
        var rootOrgId = SnowFlakeSingle.Instance.NextId();
        var adminUserId = SnowFlakeSingle.Instance.NextId();
        var now = DateTime.UtcNow;

        var tenant = new SysTenant
        {
            Id = tenantId,
            Name = name,
            Code = code,
            Status = request.Status,
            EnableMes = request.EnableMes,
            ExpireAt = request.ExpireAt,
            AdminUserId = adminUserId,
            CreatedAt = now,
            UpdatedAt = now
        };

        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            using (db.WithoutTenantFilter())
            using (db.WithoutDataScopeFilter())
            {
                await db.Insertable(tenant).EnableDiffLogEvent().ExecuteCommandAsync(cancellationToken);

                var rootOrg = new SysOrg
                {
                    Id = rootOrgId,
                    TenantId = tenantId,
                    ParentId = 0,
                    Name = name,
                    Code = "root",
                    Type = 1,
                    Sort = 0,
                    TreePath = $"/{rootOrgId}/",
                    Status = 1,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(rootOrg).ExecuteCommandAsync(cancellationToken);

                var adminUser = new SysUser
                {
                    Id = adminUserId,
                    TenantId = tenantId,
                    OrgId = rootOrgId,
                    Account = adminAccount,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminPassword),
                    Name = adminName,
                    Status = 1,
                    IsSuperAdmin = false,
                    IsTenantAdmin = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                await db.Insertable(adminUser).ExecuteCommandAsync(cancellationToken);

                var allMenus = await db.Queryable<SysMenu>()
                    .Where(m => !m.IsDeleted)
                    .ToListAsync(cancellationToken);

                var excludedMenuIds = CollectExcludedPlatformMenuIds(allMenus);
                var tenantMenus = allMenus
                    .Where(m => !excludedMenuIds.Contains(m.Id))
                    .Select(m => new SysTenantMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = tenantId,
                        MenuId = m.Id,
                        CreatedAt = now,
                        UpdatedAt = now
                    })
                    .ToList();

                if (tenantMenus.Count > 0)
                    await db.Insertable(tenantMenus).ExecuteCommandAsync(cancellationToken);
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("创建租户失败");

        await DatabaseSeeder.SeedTenantModulesAsync(db, tenantId, docTypeRegistry, cancellationToken);

        PermissionCacheKeys.BumpGlobalVersion(cache);
        PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        return ToDto(tenant);
    }

    public async Task<TenantDto> UpdateAsync(long id, TenantSaveRequest request, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Queryable<SysTenant>()
            .Where(t => t.Id == id && !t.IsDeleted)
            .FirstAsync(cancellationToken)
            ?? throw new BizException("租户不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var code = request.Code.Trim();
        var codeConflict = await db.Queryable<SysTenant>()
            .AnyAsync(t => t.Id != id && t.Code == code && !t.IsDeleted, cancellationToken);
        if (codeConflict)
            throw new BizException($"租户编码 '{code}' 已存在");

        if (string.Equals(tenant.Code, "default", StringComparison.OrdinalIgnoreCase) && request.Status == 0)
            throw new BizException("不能禁用默认平台租户");

        var mesChanged = tenant.EnableMes != request.EnableMes;
        tenant.Name = request.Name.Trim();
        tenant.Code = code;
        tenant.Status = request.Status;
        tenant.EnableMes = request.EnableMes;
        tenant.ExpireAt = request.ExpireAt;

        await db.Updateable(tenant)
            .UpdateColumns(t => new { t.Name, t.Code, t.Status, t.EnableMes, t.ExpireAt, t.UpdatedAt, t.UpdatedBy })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(cancellationToken);

        if (mesChanged)
        {
            PermissionCacheKeys.BumpTenantVersion(cache, tenant.Id);
        }

        return ToDto(tenant);
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Queryable<SysTenant>()
            .Where(t => t.Id == id && !t.IsDeleted)
            .FirstAsync(cancellationToken)
            ?? throw new BizException("租户不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (string.Equals(tenant.Code, "default", StringComparison.OrdinalIgnoreCase))
            throw new BizException("不能删除默认平台租户");

        if (currentUser.TenantId == id)
            throw new BizException("不能删除当前登录租户");

        await db.SoftDeleteByIdAsync<SysTenant>(id, currentUser.UserId);
    }

    public async Task<IReadOnlyList<long>> GetMenuIdsAsync(long id, CancellationToken cancellationToken = default)
    {
        var exists = await db.Queryable<SysTenant>()
            .AnyAsync(t => t.Id == id && !t.IsDeleted, cancellationToken);
        if (!exists)
            throw new BizException("租户不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        using (db.WithoutTenantFilter())
        {
            return await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == id && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(cancellationToken);
        }
    }

    public async Task SetMenusAsync(long id, IReadOnlyCollection<long> menuIds, CancellationToken cancellationToken = default)
    {
        var exists = await db.Queryable<SysTenant>()
            .AnyAsync(t => t.Id == id && !t.IsDeleted, cancellationToken);
        if (!exists)
            throw new BizException("租户不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var distinctIds = menuIds.Distinct().ToList();
        if (distinctIds.Count > 0)
        {
            var validCount = await db.Queryable<SysMenu>()
                .Where(m => !m.IsDeleted && distinctIds.Contains(m.Id))
                .CountAsync(cancellationToken);
            if (validCount != distinctIds.Count)
                throw new BizException("包含无效的菜单ID");
        }

        var now = DateTime.UtcNow;
        var tranResult = await db.Ado.UseTranAsync(async () =>
        {
            using (db.WithoutTenantFilter())
            {
                await db.Deleteable<SysTenantMenu>()
                    .Where(tm => tm.TenantId == id)
                    .ExecuteCommandAsync(cancellationToken);

                if (distinctIds.Count > 0)
                {
                    var items = distinctIds.Select(menuId => new SysTenantMenu
                    {
                        Id = SnowFlakeSingle.Instance.NextId(),
                        TenantId = id,
                        MenuId = menuId,
                        CreatedAt = now,
                        UpdatedAt = now
                    }).ToList();

                    await db.Insertable(items).ExecuteCommandAsync(cancellationToken);
                }
            }
        });

        if (!tranResult.IsSuccess)
            throw tranResult.ErrorException ?? new InvalidOperationException("更新租户可用菜单失败");

        PermissionCacheKeys.BumpTenantVersion(cache, id);
    }

    internal static HashSet<long> CollectExcludedPlatformMenuIds(IReadOnlyList<SysMenu> allMenus)
    {
        var excluded = new HashSet<long>();
        var queue = new Queue<long>();

        foreach (var menu in allMenus)
        {
            if (string.Equals(menu.Path, "/system/tenants", StringComparison.OrdinalIgnoreCase)
                || (menu.PermissionCode?.StartsWith("system:tenant:", StringComparison.OrdinalIgnoreCase) ?? false)
                || string.Equals(menu.PermissionCode, "system:log:other", StringComparison.OrdinalIgnoreCase)
                || string.Equals(menu.PermissionCode, "system:log:clean", StringComparison.OrdinalIgnoreCase)
                || string.Equals(menu.Path, "/lc/datasources", StringComparison.OrdinalIgnoreCase)
                || (menu.PermissionCode?.StartsWith("lowcode:datasource:", StringComparison.OrdinalIgnoreCase) ?? false))
            {
                if (excluded.Add(menu.Id))
                    queue.Enqueue(menu.Id);
            }
        }

        while (queue.Count > 0)
        {
            var parentId = queue.Dequeue();
            foreach (var child in allMenus.Where(m => m.ParentId == parentId))
            {
                if (excluded.Add(child.Id))
                    queue.Enqueue(child.Id);
            }
        }

        return excluded;
    }

    private static TenantDto ToDto(SysTenant tenant) => new(
        tenant.Id,
        tenant.Name,
        tenant.Code,
        tenant.Status,
        tenant.EnableMes,
        tenant.ExpireAt,
        tenant.AdminUserId,
        tenant.CreatedAt);
}
