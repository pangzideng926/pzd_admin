using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Orgs.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.System.Orgs;

public interface IOrgService
{
    Task<List<OrgTreeNode>> GetTreeAsync(OrgTreeQuery query, CancellationToken ct = default);
    Task<OrgTreeNode> GetByIdAsync(long id, CancellationToken ct = default);
    Task<OrgTreeNode> CreateAsync(OrgSaveRequest request, CancellationToken ct = default);
    Task<OrgTreeNode> UpdateAsync(long id, OrgSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class OrgService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    IMemoryCache cache) : IOrgService
{
    public async Task<List<OrgTreeNode>> GetTreeAsync(OrgTreeQuery query, CancellationToken ct = default)
    {
        var allOrgs = await db.Queryable<SysOrg>()
            .OrderBy(o => o.Sort)
            .OrderBy(o => o.Id)
            .ToListAsync(ct);

        if (allOrgs.Count == 0)
        {
            return [];
        }

        var hasKeyword = !string.IsNullOrWhiteSpace(query.Keyword);
        var hasStatus = query.Status.HasValue;

        List<SysOrg> visibleOrgs;
        if (!hasKeyword && !hasStatus)
        {
            visibleOrgs = allOrgs;
        }
        else
        {
            var orgById = allOrgs.ToDictionary(o => o.Id);
            var includedIds = new HashSet<long>();
            var keyword = query.Keyword?.Trim();

            foreach (var org in allOrgs)
            {
                var matchesKeyword = !hasKeyword
                    || org.Name.Contains(keyword!, StringComparison.OrdinalIgnoreCase)
                    || org.Code.Contains(keyword!, StringComparison.OrdinalIgnoreCase);
                var matchesStatus = !hasStatus || org.Status == query.Status!.Value;

                if (!matchesKeyword || !matchesStatus)
                {
                    continue;
                }

                var current = org;
                while (current is not null && includedIds.Add(current.Id))
                {
                    if (current.ParentId <= 0 || !orgById.TryGetValue(current.ParentId, out current))
                    {
                        break;
                    }
                }
            }

            visibleOrgs = allOrgs.Where(o => includedIds.Contains(o.Id)).ToList();
        }

        return BuildTree(visibleOrgs);
    }

    public async Task<OrgTreeNode> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var org = await db.Queryable<SysOrg>()
            .Where(o => o.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("机构不存在", 404, 404);

        return MapNode(org);
    }

    public async Task<OrgTreeNode> CreateAsync(OrgSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysOrg>()
            .AnyAsync(o => o.Code == code, ct);
        if (exists)
        {
            throw new BizException($"机构编码 '{code}' 已存在");
        }

        var parentId = request.ParentId.GetValueOrDefault();
        SysOrg? parent = null;
        if (parentId > 0)
        {
            parent = await db.Queryable<SysOrg>()
                .Where(o => o.Id == parentId)
                .FirstAsync(ct)
                ?? throw new BizException("上级机构不存在");
        }

        var id = SnowFlakeSingle.Instance.NextId();
        var treePath = parent is null ? $"/{id}/" : $"{parent.TreePath}{id}/";

        var entity = new SysOrg
        {
            Id = id,
            ParentId = parentId,
            Name = request.Name.Trim(),
            Code = code,
            Type = request.Type,
            Sort = request.Sort,
            Status = request.Status,
            TreePath = treePath
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        InvalidateTenantVersion();

        return MapNode(entity);
    }

    public async Task<OrgTreeNode> UpdateAsync(long id, OrgSaveRequest request, CancellationToken ct = default)
    {
        var org = await db.Queryable<SysOrg>()
            .Where(o => o.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("机构不存在", 404, 404);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<SysOrg>()
            .AnyAsync(o => o.Code == code && o.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"机构编码 '{code}' 已存在");
        }

        var newParentId = request.ParentId.GetValueOrDefault();
        if (newParentId == id)
        {
            throw new BizException("上级机构不能是自己");
        }

        var parentChanged = newParentId != org.ParentId;
        var oldTreePath = org.TreePath;
        var newTreePath = oldTreePath;

        if (parentChanged)
        {
            SysOrg? targetParent = null;
            if (newParentId > 0)
            {
                targetParent = await db.Queryable<SysOrg>()
                    .Where(o => o.Id == newParentId)
                    .FirstAsync(ct)
                    ?? throw new BizException("上级机构不存在");

                if (targetParent.TreePath.Contains($"/{id}/", StringComparison.Ordinal))
                {
                    throw new BizException("不能将机构移动到自身或其下级机构下");
                }
            }

            newTreePath = targetParent is null ? $"/{id}/" : $"{targetParent.TreePath}{id}/";
        }

        org.ParentId = newParentId;
        org.Name = request.Name.Trim();
        org.Code = code;
        org.Type = request.Type;
        org.Sort = request.Sort;
        org.Status = request.Status;
        org.TreePath = newTreePath;

        if (parentChanged)
        {
            await DbTransactionHelper.ExecuteAsync(db, async () =>
            {
                await db.Updateable(org).EnableDiffLogEvent().ExecuteCommandAsync(ct);

                var descendants = await db.Queryable<SysOrg>()
                    .Where(o => o.TreePath.StartsWith(oldTreePath) && o.Id != id)
                    .ToListAsync(ct);

                if (descendants.Count > 0)
                {
                    foreach (var desc in descendants)
                    {
                        desc.TreePath = newTreePath + desc.TreePath[oldTreePath.Length..];
                    }

                    await db.Updateable(descendants).EnableDiffLogEvent().ExecuteCommandAsync(ct);
                }
            });
        }
        else
        {
            await db.Updateable(org).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        }

        InvalidateTenantVersion();
        return MapNode(org);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysOrg>().AnyAsync(o => o.Id == id, ct);
        if (!exists)
        {
            throw new BizException("机构不存在", 404, 404);
        }

        var hasChildren = await db.Queryable<SysOrg>().AnyAsync(o => o.ParentId == id, ct);
        if (hasChildren)
        {
            throw new BizException("该机构下存在子机构，无法删除");
        }

        bool hasUsers;
        using (db.WithoutDataScopeFilter())
        {
            hasUsers = await db.Queryable<SysUser>().AnyAsync(u => u.OrgId == id, ct);
        }

        if (hasUsers)
        {
            throw new BizException("该机构下存在用户，无法删除");
        }

        await db.SoftDeleteByIdAsync<SysOrg>(id, currentUser.UserId);
        InvalidateTenantVersion();
    }

    private void InvalidateTenantVersion()
    {
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        if (tenantId > 0)
        {
            CacheVersionHelper.IncrementTenantVersion(cache, tenantId);
        }
    }

    private static List<OrgTreeNode> BuildTree(List<SysOrg> flatOrgs)
    {
        var nodes = flatOrgs.ToDictionary(o => o.Id, MapNode);
        var roots = new List<OrgTreeNode>();

        foreach (var org in flatOrgs)
        {
            var node = nodes[org.Id];
            if (org.ParentId > 0 && nodes.TryGetValue(org.ParentId, out var parent))
            {
                parent.Children ??= [];
                parent.Children.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }

        return roots;
    }

    private static OrgTreeNode MapNode(SysOrg org)
        => new()
        {
            Id = org.Id,
            ParentId = org.ParentId,
            Name = org.Name,
            Code = org.Code,
            Type = org.Type,
            Sort = org.Sort,
            TreePath = org.TreePath,
            Status = org.Status
        };
}
