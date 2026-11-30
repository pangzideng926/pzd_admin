using System.Globalization;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.Runtime;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Roles.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Roles;

/// <summary>
/// 角色与页面字段权限配置服务接口。
/// </summary>
public interface IFieldPermService
{
    Task<FieldPermPageDto> GetFieldPermsAsync(long roleId, long pageId, CancellationToken ct = default);
    Task SaveFieldPermsAsync(long roleId, long pageId, SaveFieldPermsRequest request, CancellationToken ct = default);
    Task<PageFieldPermMatrixDto> GetPageMatrixAsync(long pageId, CancellationToken ct = default);
    Task SavePageMatrixAsync(long pageId, SavePageFieldPermsRequest request, CancellationToken ct = default);
}

/// <summary>
/// 角色与页面字段权限配置服务实现（字段路径统一使用 <c>header.{field}</c> 与 <c>details.{detailCode}.{field}</c>）。
/// </summary>
public sealed class FieldPermService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IMemoryCache cache) : IFieldPermService
{
    public async Task<FieldPermPageDto> GetFieldPermsAsync(
        long roleId,
        long pageId,
        CancellationToken ct = default)
    {
        var roleExists = await db.Queryable<SysRole>()
            .AnyAsync(r => r.Id == roleId, ct);
        if (!roleExists)
        {
            throw new BizException("角色不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Id == pageId)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var savedPerms = await db.Queryable<SysFieldPerm>()
            .Where(fp => fp.RoleId == roleId && fp.PageId == pageId)
            .ToListAsync(ct);

        var modeByPath = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var perm in savedPerms)
        {
            if (!string.IsNullOrWhiteSpace(perm.FieldPath))
            {
                modeByPath[perm.FieldPath] = NormalizeMode(perm.Mode);
            }
        }

        var groups = await BuildFieldGroupsAsync(page, modeByPath, ct);

        return new FieldPermPageDto
        {
            PageId = page.Id,
            PageCode = page.Code,
            PageName = page.Name,
            Groups = groups
        };
    }

    public async Task SaveFieldPermsAsync(
        long roleId,
        long pageId,
        SaveFieldPermsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var roleExists = await db.Queryable<SysRole>()
            .AnyAsync(r => r.Id == roleId, ct);
        if (!roleExists)
        {
            throw new BizException("角色不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var pageExists = await db.Queryable<LcPage>()
            .AnyAsync(p => p.Id == pageId, ct);
        if (!pageExists)
        {
            throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;

        var deduped = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in request.Items ?? [])
        {
            var path = item.FieldPath?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                throw new BizException("字段路径不能为空");
            }

            if (item.Mode is not (FieldPermissionMode.Hidden
                or FieldPermissionMode.ReadOnly
                or FieldPermissionMode.Editable))
            {
                throw new BizException($"无效的字段权限模式 '{item.Mode}'");
            }

            deduped[path] = item.Mode;
        }

        var entities = deduped.Select(kvp => new SysFieldPerm
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            RoleId = roleId,
            PageId = pageId,
            FieldPath = kvp.Key,
            Mode = kvp.Value
        }).ToList();

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteAsync<SysFieldPerm>(
                fp => fp.TenantId == tenantId && fp.RoleId == roleId && fp.PageId == pageId,
                currentUser.UserId);

            if (entities.Count > 0)
            {
                await db.Insertable(entities).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        });

        if (tenantId > 0)
        {
            PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        }
    }

    public async Task<PageFieldPermMatrixDto> GetPageMatrixAsync(
        long pageId,
        CancellationToken ct = default)
    {
        var page = await db.Queryable<LcPage>()
            .Where(p => p.Id == pageId)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var roles = await db.Queryable<SysRole>()
            .Where(r => r.Status == 1)
            .OrderBy(r => r.Sort)
            .OrderBy(r => r.Id)
            .ToListAsync(ct);

        var savedPerms = await db.Queryable<SysFieldPerm>()
            .Where(fp => fp.PageId == pageId)
            .ToListAsync(ct);

        var savedLookup = new Dictionary<(long RoleId, string FieldPath), string>();
        foreach (var perm in savedPerms)
        {
            if (!string.IsNullOrWhiteSpace(perm.FieldPath))
            {
                savedLookup[(perm.RoleId, perm.FieldPath)] = NormalizeMode(perm.Mode);
            }
        }

        var groups = await BuildFieldGroupsAsync(page, modeByPath: null, ct);
        var allPaths = groups.SelectMany(g => g.Fields).Select(f => f.FieldPath).ToList();

        var matrix = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            var roleMatrix = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var fieldPath in allPaths)
            {
                roleMatrix[fieldPath] = savedLookup.TryGetValue((role.Id, fieldPath), out var mode)
                    ? mode
                    : FieldPermissionMode.Editable;
            }
            matrix[role.Id.ToString(CultureInfo.InvariantCulture)] = roleMatrix;
        }

        return new PageFieldPermMatrixDto
        {
            PageId = page.Id,
            PageCode = page.Code,
            PageName = page.Name,
            Roles = roles.Select(r => new PageFieldPermRoleDto
            {
                RoleId = r.Id,
                RoleCode = r.Code,
                RoleName = r.Name
            }).ToList(),
            Groups = groups,
            Matrix = matrix
        };
    }

    public async Task SavePageMatrixAsync(
        long pageId,
        SavePageFieldPermsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Id == pageId)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var groups = await BuildFieldGroupsAsync(page, modeByPath: null, ct);
        var validPaths = groups
            .SelectMany(g => g.Fields)
            .Select(f => f.FieldPath)
            .ToHashSet(StringComparer.Ordinal);

        var deduped = new Dictionary<(long RoleId, string FieldPath), string>();
        var requestedRoleIds = new HashSet<long>();

        foreach (var item in request.Items ?? [])
        {
            if (item.RoleId <= 0)
                throw new BizException("角色 ID 无效");

            var path = item.FieldPath?.Trim();
            if (string.IsNullOrEmpty(path))
                throw new BizException("字段路径不能为空");

            if (validPaths.Count > 0 && !validPaths.Contains(path))
                throw new BizException($"字段路径 '{path}' 不属于当前页面");

            if (item.Mode is not (FieldPermissionMode.Hidden
                or FieldPermissionMode.ReadOnly
                or FieldPermissionMode.Editable))
            {
                throw new BizException($"无效的字段权限模式 '{item.Mode}'");
            }

            requestedRoleIds.Add(item.RoleId);
            deduped[(item.RoleId, path)] = item.Mode;
        }

        if (requestedRoleIds.Count > 0)
        {
            var roleIdList = requestedRoleIds.ToList();
            var existingRoleCount = await db.Queryable<SysRole>()
                .Where(r => roleIdList.Contains(r.Id))
                .CountAsync(ct);
            if (existingRoleCount != roleIdList.Count)
            {
                throw new BizException("包含不存在或不属于当前租户的角色 ID");
            }
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var entities = deduped.Select(kvp => new SysFieldPerm
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            RoleId = kvp.Key.RoleId,
            PageId = pageId,
            FieldPath = kvp.Key.FieldPath,
            Mode = kvp.Value
        }).ToList();

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteAsync<SysFieldPerm>(
                fp => fp.TenantId == tenantId && fp.PageId == pageId,
                currentUser.UserId);

            if (entities.Count > 0)
            {
                await db.Insertable(entities).EnableDiffLogEvent().ExecuteCommandAsync(ct);
            }
        });

        if (tenantId > 0)
        {
            PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
        }
    }

    private async Task<List<FieldPermGroupDto>> BuildFieldGroupsAsync(
        LcPage page,
        IReadOnlyDictionary<string, string>? modeByPath,
        CancellationToken ct)
    {
        var tables = await db.Queryable<LcTable>()
            .Where(t => t.PageId == page.Id && t.Status == LcMetaStatus.Active)
            .OrderBy(t => t.Role)
            .OrderBy(t => t.Sort)
            .ToListAsync(ct);

        var groups = new List<FieldPermGroupDto>();

        if (tables.Count > 0)
        {
            var tableIds = tables.Select(t => t.Id).ToList();
            var columns = await db.Queryable<LcColumn>()
                .Where(c => tableIds.Contains(c.TableId) && c.Status == LcMetaStatus.Active)
                .OrderBy(c => c.Sort)
                .ToListAsync(ct);

            var colsByTableId = columns
                .GroupBy(c => c.TableId)
                .ToDictionary(g => g.Key, g => g.ToList());

            foreach (var table in tables)
            {
                var tableCols = colsByTableId.GetValueOrDefault(table.Id, []);
                var isHeader = table.Role == LcTableRole.Header;
                var fields = tableCols.Select(col =>
                {
                    var fieldPath = BuildFieldPath(isHeader, table.Code, col.Code);
                    var mode = modeByPath is not null && modeByPath.TryGetValue(fieldPath, out var savedMode)
                        ? savedMode
                        : FieldPermissionMode.Editable;

                    return new FieldPermItemDto
                    {
                        FieldPath = fieldPath,
                        Code = col.Code,
                        Label = col.Name,
                        DataType = col.DataType,
                        Mode = mode
                    };
                }).ToList();

                groups.Add(new FieldPermGroupDto
                {
                    TableCode = table.Code,
                    TableName = table.Name,
                    Role = table.Role,
                    Fields = fields
                });
            }
        }
        else if (!string.IsNullOrWhiteSpace(page.DraftJson))
        {
            var compiled = PageConfigValidator.ParseValidateAndCompile(page.DraftJson, out _);
            foreach (var table in compiled.AllTables)
            {
                var isHeader = table.Role == LcTableRole.Header;
                var fields = table.Columns.Select(col =>
                {
                    var fieldPath = BuildFieldPath(isHeader, table.Code, col.Code);
                    var mode = modeByPath is not null && modeByPath.TryGetValue(fieldPath, out var savedMode)
                        ? savedMode
                        : FieldPermissionMode.Editable;

                    return new FieldPermItemDto
                    {
                        FieldPath = fieldPath,
                        Code = col.Code,
                        Label = col.Name,
                        DataType = col.DataType,
                        Mode = mode
                    };
                }).ToList();

                groups.Add(new FieldPermGroupDto
                {
                    TableCode = table.Code,
                    TableName = table.Name,
                    Role = table.Role,
                    Fields = fields
                });
            }
        }

        return groups;
    }

    private static string BuildFieldPath(bool isHeader, string tableCode, string colCode)
        => isHeader ? $"header.{colCode}" : $"details.{tableCode}.{colCode}";

    private static string NormalizeMode(string? mode) => mode switch
    {
        FieldPermissionMode.Hidden => FieldPermissionMode.Hidden,
        FieldPermissionMode.ReadOnly => FieldPermissionMode.ReadOnly,
        _ => FieldPermissionMode.Editable
    };
}
