using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Auth.Entities;
using Admin.Server.Features.System.Config;
using Admin.Server.Features.System.Menus;
using Admin.Server.Features.System.Menus.Entities;
using Admin.Server.Features.System.Roles.Entities;
using Admin.Server.Features.System.Tenants;
using Admin.Server.Features.System.Tenants.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace Admin.Server.Features.System.Auth;

public interface IAuthService
{
    Task<TokenPairDto> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<TokenPairDto> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);
    Task LogoutAsync(LogoutRequest? request, CancellationToken cancellationToken = default);
    Task<MeResponseDto> GetMeAsync(CancellationToken cancellationToken = default);
    Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default);
}

public sealed class AuthService(
    ISqlSugarClient db,
    JwtTokenService jwtTokenService,
    IOptions<JwtOptions> jwtOptions,
    ISysConfigService configService,
    IPermissionProvider permissionProvider,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMemoryCache cache,
    IBackgroundLogQueue logQueue,
    IHttpContextAccessor httpContextAccessor) : IAuthService
{
    private readonly JwtOptions _jwtOptions = jwtOptions.Value;

    public async Task<TokenPairDto> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var tenantCode = request.TenantCode.Trim();
        var account = request.Account.Trim();
        var rawClient = string.IsNullOrWhiteSpace(request.Client) ? AuthClients.Web : request.Client.Trim().ToLowerInvariant();
        var now = DateTime.UtcNow;

        if (rawClient != AuthClients.Web && rawClient != AuthClients.App)
        {
            EnqueueLoginLog(null, tenantCode, account, rawClient, success: false, "终端类型只能为 web 或 app");
            throw new BizException("终端类型只能为 web 或 app");
        }

        var client = rawClient;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Code == tenantCode && !t.IsDeleted)
                .FirstAsync(cancellationToken);

            if (tenant is null)
            {
                EnqueueLoginLog(null, tenantCode, account, client, success: false, "租户不存在");
                throw new BizException("租户不存在", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
            }

            if (tenant.Status != 1)
            {
                EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: false, "租户已被禁用");
                throw new BizException("租户已被禁用", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }

            if (tenant.ExpireAt.HasValue && tenant.ExpireAt.Value <= now)
            {
                EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: false, "租户已过期");
                throw new BizException("租户已过期", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }

            var user = await db.Queryable<SysUser>()
                .Where(u => u.TenantId == tenant.Id && u.Account == account && !u.IsDeleted)
                .FirstAsync(cancellationToken);

            if (user is null)
            {
                EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: false, "账号或密码错误");
                throw new BizException("账号或密码错误", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
            }

            if (user.Status != 1)
            {
                EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: false, "账号已被禁用");
                throw new BizException("账号已被禁用", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }

            if (user.LockoutEnd.HasValue && user.LockoutEnd.Value > now)
            {
                EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: false, "账号已被锁定");
                throw new BizException("登录失败次数过多，账号已被锁定，请15分钟后再试", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
            }

            if (!BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
            {
                var nextFailedCount = user.LockoutEnd.HasValue && user.LockoutEnd.Value <= now
                    ? 1
                    : user.FailedCount + 1;
                DateTime? nextLockoutEnd = nextFailedCount >= 5 ? now.AddMinutes(15) : null;

                await db.Updateable<SysUser>()
                    .SetColumns(u => new SysUser
                    {
                        FailedCount = nextFailedCount,
                        LockoutEnd = nextLockoutEnd,
                        UpdatedAt = now
                    })
                    .Where(u => u.Id == user.Id)
                    .ExecuteCommandAsync(cancellationToken);

                EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: false, "账号或密码错误");
                throw new BizException("账号或密码错误", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
            }

            if (user.FailedCount != 0 || user.LockoutEnd is not null)
            {
                await db.Updateable<SysUser>()
                    .SetColumns(u => new SysUser
                    {
                        FailedCount = 0,
                        LockoutEnd = null,
                        UpdatedAt = now
                    })
                    .Where(u => u.Id == user.Id)
                    .ExecuteCommandAsync(cancellationToken);
            }

            DateTime? minIssuedAt = null;
            var singleSessionValue = await configService.GetValueAsync(
                tenant.Id,
                $"auth.singleSession.{client}",
                cancellationToken);

            if (string.Equals(singleSessionValue?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                var cutoff = DateTime.UtcNow;
                await db.Updateable<SysRefreshToken>()
                    .SetColumns(t => new SysRefreshToken { RevokedAt = cutoff, UpdatedAt = cutoff })
                    .Where(t => t.UserId == user.Id && t.Client == client && t.RevokedAt == null && !t.IsDeleted)
                    .ExecuteCommandAsync(cancellationToken);

                cache.Set(PermissionCacheKeys.TokenCutoffKey(user.Id, client), cutoff);
                minIssuedAt = cutoff;
            }

            var tokenPair = await IssueTokenPairAsync(
                user,
                client,
                familyId: Guid.NewGuid().ToString("N"),
                minIssuedAt,
                cancellationToken);

            EnqueueLoginLog(tenant.Id, tenantCode, account, client, success: true, failReason: null);
            return tokenPair;
        }
    }

    private void EnqueueLoginLog(
        long? tenantId,
        string tenantCode,
        string account,
        string client,
        bool success,
        string? failReason)
    {
        try
        {
            var httpContext = httpContextAccessor.HttpContext;
            logQueue.Enqueue(new LoginLogEntry
            {
                TenantId = tenantId,
                TenantCode = tenantCode,
                Account = account,
                Client = client,
                Success = success,
                FailReason = failReason,
                Ip = HttpLogContextHelper.GetClientIp(httpContext),
                UserAgent = HttpLogContextHelper.GetUserAgent(httpContext),
                CreatedAt = DateTime.UtcNow
            });
        }
        catch
        {
            // Login log failures must never disrupt authentication
        }
    }

    public async Task<TokenPairDto> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        var tokenHash = JwtTokenService.HashRefreshToken(request.RefreshToken);
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var existing = await db.Queryable<SysRefreshToken>()
                .Where(t => t.TokenHash == tokenHash && !t.IsDeleted)
                .FirstAsync(cancellationToken);

            if (existing is null)
                throw new BizException("刷新令牌无效", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

            if (existing.RevokedAt is not null)
            {
                if (!string.IsNullOrEmpty(existing.ReplacedBy))
                {
                    await HandleTokenReuseAsync(existing.UserId, now, cancellationToken);
                    throw new BizException("检测到刷新令牌复用，已吊销所有会话", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
                }

                throw new BizException("刷新令牌已失效", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
            }

            if (existing.ExpireAt <= now)
                throw new BizException("刷新令牌已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == existing.UserId && !u.IsDeleted)
                .FirstAsync(cancellationToken);

            if (user is null || user.Status != 1 || (user.LockoutEnd.HasValue && user.LockoutEnd.Value > now))
                throw new BizException("用户状态异常，请重新登录", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

            var tenant = await db.Queryable<SysTenant>()
                .Where(t => t.Id == user.TenantId && !t.IsDeleted)
                .FirstAsync(cancellationToken);

            if (tenant is null || tenant.Status != 1 || (tenant.ExpireAt.HasValue && tenant.ExpireAt.Value <= now))
                throw new BizException("所属租户已禁用或已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

            var newTokenId = SnowFlakeSingle.Instance.NextId();
            var newRawRefresh = JwtTokenService.GenerateRefreshToken();
            var newRefreshHash = JwtTokenService.HashRefreshToken(newRawRefresh);

            var updated = await db.Updateable<SysRefreshToken>()
                .SetColumns(t => new SysRefreshToken
                {
                    RevokedAt = now,
                    ReplacedBy = newTokenId.ToString(),
                    UpdatedAt = now
                })
                .Where(t => t.Id == existing.Id && t.RevokedAt == null && !t.IsDeleted)
                .ExecuteCommandAsync(cancellationToken);

            if (updated == 0)
            {
                await HandleTokenReuseAsync(existing.UserId, DateTime.UtcNow, cancellationToken);
                throw new BizException("检测到刷新令牌复用，已吊销所有会话", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
            }

            var newRefreshEntity = new SysRefreshToken
            {
                Id = newTokenId,
                TenantId = user.TenantId,
                UserId = user.Id,
                Client = existing.Client,
                TokenHash = newRefreshHash,
                ExpireAt = now.AddDays(_jwtOptions.RefreshTokenDays),
                FamilyId = existing.FamilyId,
                CreatedBy = user.Id,
                UpdatedBy = user.Id,
                CreatedAt = now,
                UpdatedAt = now
            };
            await db.Insertable(newRefreshEntity).ExecuteCommandAsync(cancellationToken);

            var access = CreateTrackedAccessToken(user, existing.Client, minIssuedAt: null);
            return new TokenPairDto(access.Token, newRawRefresh, _jwtOptions.AccessTokenMinutes * 60);
        }
    }

    public async Task LogoutAsync(LogoutRequest? request, CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId ?? throw new BizException("未登录", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        var client = string.IsNullOrWhiteSpace(currentUser.Client) ? AuthClients.Web : currentUser.Client!;
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        {
            if (!string.IsNullOrWhiteSpace(request?.RefreshToken))
            {
                var tokenHash = JwtTokenService.HashRefreshToken(request.RefreshToken);
                await db.Updateable<SysRefreshToken>()
                    .SetColumns(t => new SysRefreshToken { RevokedAt = now, UpdatedAt = now })
                    .Where(t => t.UserId == userId && t.TokenHash == tokenHash && t.RevokedAt == null && !t.IsDeleted)
                    .ExecuteCommandAsync(cancellationToken);
            }
            else
            {
                await db.Updateable<SysRefreshToken>()
                    .SetColumns(t => new SysRefreshToken { RevokedAt = now, UpdatedAt = now })
                    .Where(t => t.UserId == userId && t.Client == client && t.RevokedAt == null && !t.IsDeleted)
                    .ExecuteCommandAsync(cancellationToken);
            }
        }

        cache.Set(PermissionCacheKeys.TokenCutoffKey(userId, client), now);
    }

    public async Task<MeResponseDto> GetMeAsync(CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId ?? throw new BizException("未登录", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        var activeTenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var currentClient = string.IsNullOrWhiteSpace(currentUser.Client) ? AuthClients.Web : currentUser.Client!;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .FirstAsync(cancellationToken)
                ?? throw new BizException("用户不存在", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

            var effectiveTenantId = activeTenantId > 0 ? activeTenantId : user.TenantId;
            var tenant = effectiveTenantId > 0
                ? await db.Queryable<SysTenant>()
                    .Where(t => t.Id == effectiveTenantId && !t.IsDeleted)
                    .FirstAsync(cancellationToken)
                : null;

            var enableMes = await MesFeatureGuard.IsTenantMesEnabledAsync(db, activeTenantId, cancellationToken);
            var permissionsSet = await permissionProvider.GetPermissionsAsync(user.Id, activeTenantId, cancellationToken);
            var permissions = permissionsSet.OrderBy(p => p, StringComparer.Ordinal).ToArray();

            var menus = await LoadAccessibleNavigationMenusAsync(user, activeTenantId, currentClient, enableMes, cancellationToken);

            var profile = new UserProfileDto(
                user.Id,
                user.TenantId,
                user.OrgId == 0 ? null : user.OrgId,
                user.Account,
                user.Name,
                user.Phone,
                user.Email,
                user.Status,
                user.IsSuperAdmin,
                user.IsTenantAdmin,
                tenant?.Name,
                tenant?.Code);

            return new MeResponseDto(profile, menus, permissions, enableMes, tenant?.Name, tenant?.Code);
        }
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId ?? throw new BizException("未登录", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        var now = DateTime.UtcNow;

        using (db.WithoutTenantFilter())
        using (db.WithoutDataScopeFilter())
        {
            var user = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && !u.IsDeleted)
                .FirstAsync(cancellationToken)
                ?? throw new BizException("用户不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

            if (!BCrypt.Net.BCrypt.Verify(request.OldPassword, user.PasswordHash))
                throw new BizException("原密码错误", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);

            var newHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);

            await db.Updateable<SysUser>()
                .SetColumns(u => new SysUser
                {
                    PasswordHash = newHash,
                    TokenInvalidBefore = now,
                    UpdatedBy = userId,
                    UpdatedAt = now
                })
                .Where(u => u.Id == userId)
                .ExecuteCommandAsync(cancellationToken);

            await RevokeAllUserTokensAsync(userId, now, cancellationToken);
        }
    }

    private async Task HandleTokenReuseAsync(long userId, DateTime now, CancellationToken cancellationToken)
    {
        await db.Updateable<SysUser>()
            .SetColumns(u => new SysUser
            {
                TokenInvalidBefore = now,
                UpdatedAt = now
            })
            .Where(u => u.Id == userId)
            .ExecuteCommandAsync(cancellationToken);

        await RevokeAllUserTokensAsync(userId, now, cancellationToken);
    }

    private async Task RevokeAllUserTokensAsync(long userId, DateTime now, CancellationToken cancellationToken)
    {
        await db.Updateable<SysRefreshToken>()
            .SetColumns(t => new SysRefreshToken { RevokedAt = now, UpdatedAt = now })
            .Where(t => t.UserId == userId && t.RevokedAt == null && !t.IsDeleted)
            .ExecuteCommandAsync(cancellationToken);

        cache.Set(PermissionCacheKeys.TokenCutoffKey(userId, AuthClients.Web), now);
        cache.Set(PermissionCacheKeys.TokenCutoffKey(userId, AuthClients.App), now);
    }

    private async Task<TokenPairDto> IssueTokenPairAsync(
        SysUser user,
        string client,
        string familyId,
        DateTime? minIssuedAt,
        CancellationToken cancellationToken)
    {
        var access = CreateTrackedAccessToken(user, client, minIssuedAt);
        var rawRefresh = JwtTokenService.GenerateRefreshToken();
        var refreshHash = JwtTokenService.HashRefreshToken(rawRefresh);
        var now = DateTime.UtcNow;

        var refreshToken = new SysRefreshToken
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = user.TenantId,
            UserId = user.Id,
            Client = client,
            TokenHash = refreshHash,
            ExpireAt = now.AddDays(_jwtOptions.RefreshTokenDays),
            FamilyId = familyId,
            CreatedBy = user.Id,
            UpdatedBy = user.Id,
            CreatedAt = now,
            UpdatedAt = now
        };

        await db.Insertable(refreshToken).ExecuteCommandAsync(cancellationToken);
        return new TokenPairDto(access.Token, rawRefresh, _jwtOptions.AccessTokenMinutes * 60);
    }

    private AccessTokenResult CreateTrackedAccessToken(SysUser user, string client, DateTime? minIssuedAt)
    {
        var access = jwtTokenService.CreateAccessToken(new JwtUserClaims(
            user.Id,
            user.TenantId,
            user.OrgId,
            user.Account,
            client,
            user.IsSuperAdmin,
            user.IsTenantAdmin));

        var issuedAt = DateTime.UtcNow;
        if (minIssuedAt.HasValue && issuedAt <= minIssuedAt.Value)
            issuedAt = minIssuedAt.Value.AddTicks(1);
        if (user.TokenInvalidBefore.HasValue && issuedAt <= user.TokenInvalidBefore.Value)
            issuedAt = user.TokenInvalidBefore.Value.AddTicks(1);

        cache.Set(
            PermissionCacheKeys.TokenIssuedKey(access.Jti),
            issuedAt,
            TimeSpan.FromMinutes(_jwtOptions.AccessTokenMinutes + 5));

        return access;
    }

    private async Task<List<MenuTreeNodeDto>> LoadAccessibleNavigationMenusAsync(
        SysUser user,
        long tenantId,
        string currentClient,
        bool enableMes,
        CancellationToken cancellationToken)
    {
        var targetClient = string.Equals(currentClient, AuthClients.App, StringComparison.OrdinalIgnoreCase)
            ? MenuClient.Mobile
            : MenuClient.Web;

        var rawNavMenus = await db.Queryable<SysMenu>()
            .Where(m => !m.IsDeleted && m.Type != MenuType.Button)
            .ToListAsync(cancellationToken);

        var allNavMenus = MesFeatureGuard.FilterMenusIfDisabled(rawNavMenus, enableMes).ToList();

        HashSet<long>? tenantMenuIds = null;
        if (!user.IsSuperAdmin)
        {
            var tIds = await db.Queryable<SysTenantMenu>()
                .Where(tm => tm.TenantId == tenantId && !tm.IsDeleted)
                .Select(tm => tm.MenuId)
                .ToListAsync(cancellationToken);
            tenantMenuIds = tIds.ToHashSet();
        }

        var clientScopedMenus = allNavMenus
            .Where(m => (m.Client == targetClient || m.Client == MenuClient.All)
                        && !(targetClient == MenuClient.Web
                             && m.Type == MenuType.Menu
                             && !string.IsNullOrWhiteSpace(m.Path)
                             && m.Path.Trim().StartsWith("/work/", StringComparison.OrdinalIgnoreCase))
                        && (tenantMenuIds is null || tenantMenuIds.Contains(m.Id)))
            .ToList();

        if (user.IsSuperAdmin || user.IsTenantAdmin)
        {
            return MenuTreeBuilder.BuildTree(clientScopedMenus);
        }

        var activeRoleIds = await db.Queryable<SysUserRole>()
            .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id)
            .Where((ur, r) => !ur.IsDeleted && !r.IsDeleted
                              && ur.UserId == user.Id && ur.TenantId == tenantId
                              && r.TenantId == tenantId && r.Status == 1)
            .Select((ur, r) => r.Id)
            .ToListAsync(cancellationToken);

        if (activeRoleIds.Count == 0)
            return [];

        var roleMenuIds = (await db.Queryable<SysRoleMenu>()
                .Where(rm => !rm.IsDeleted && rm.TenantId == tenantId && activeRoleIds.Contains(rm.RoleId))
                .Select(rm => rm.MenuId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        // Include granted menus plus any ancestor directories needed to keep the tree connected
        var byId = clientScopedMenus.ToDictionary(m => m.Id);
        var included = new HashSet<long>();
        foreach (var menu in clientScopedMenus)
        {
            if (!roleMenuIds.Contains(menu.Id))
                continue;

            var cursor = menu;
            while (cursor is not null && included.Add(cursor.Id))
            {
                cursor = cursor.ParentId != 0 && byId.TryGetValue(cursor.ParentId, out var parent)
                    ? parent
                    : null;
            }
        }

        var accessible = clientScopedMenus.Where(m => included.Contains(m.Id));
        return MenuTreeBuilder.BuildTree(accessible);
    }

    private static string NormalizeClient(string? client)
    {
        if (string.IsNullOrWhiteSpace(client))
            return AuthClients.Web;

        var normalized = client.Trim().ToLowerInvariant();
        if (normalized != AuthClients.Web && normalized != AuthClients.App)
            throw new BizException("终端类型只能为 web 或 app");

        return normalized;
    }
}
