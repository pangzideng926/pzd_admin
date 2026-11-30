using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Posts.Entities;
using Admin.Server.Features.System.Users.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Posts;

public interface IPostService
{
    Task<PagedResult<PostDto>> GetPageAsync(PostPageQuery query, CancellationToken ct = default);
    Task<List<PostDto>> GetAllAsync(int? status = null, CancellationToken ct = default);
    Task<PostDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<PostDto> CreateAsync(PostSaveRequest request, CancellationToken ct = default);
    Task<PostDto> UpdateAsync(long id, PostSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class PostService(ISqlSugarClient db, ICurrentUser currentUser) : IPostService
{
    public async Task<PagedResult<PostDto>> GetPageAsync(PostPageQuery query, CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<SysPost>()
            .WhereIF(!string.IsNullOrEmpty(keyword), p => p.Name.Contains(keyword!) || p.Code.Contains(keyword!))
            .WhereIF(query.Status.HasValue, p => p.Status == query.Status!.Value)
            .OrderBy(p => p.Sort)
            .OrderBy(p => p.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<PostDto>
        {
            Items = items.Select(MapDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<PostDto>> GetAllAsync(int? status = null, CancellationToken ct = default)
    {
        var items = await db.Queryable<SysPost>()
            .WhereIF(status.HasValue, p => p.Status == status!.Value)
            .OrderBy(p => p.Sort)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        return items.Select(MapDto).ToList();
    }

    public async Task<PostDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var post = await db.Queryable<SysPost>()
            .Where(p => p.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("岗位不存在", 404, 404);

        return MapDto(post);
    }

    public async Task<PostDto> CreateAsync(PostSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysPost>().AnyAsync(p => p.Code == code, ct);
        if (exists)
        {
            throw new BizException($"岗位编码 '{code}' 已存在");
        }

        var entity = new SysPost
        {
            Name = request.Name.Trim(),
            Code = code,
            Sort = request.Sort,
            Status = request.Status,
            Remark = request.Remark
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapDto(entity);
    }

    public async Task<PostDto> UpdateAsync(long id, PostSaveRequest request, CancellationToken ct = default)
    {
        var post = await db.Queryable<SysPost>()
            .Where(p => p.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("岗位不存在", 404, 404);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<SysPost>().AnyAsync(p => p.Code == code && p.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"岗位编码 '{code}' 已存在");
        }

        post.Name = request.Name.Trim();
        post.Code = code;
        post.Sort = request.Sort;
        post.Status = request.Status;
        post.Remark = request.Remark;

        await db.Updateable(post).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapDto(post);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysPost>().AnyAsync(p => p.Id == id, ct);
        if (!exists)
        {
            throw new BizException("岗位不存在", 404, 404);
        }

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteByIdAsync<SysPost>(id, currentUser.UserId);
            await db.SoftDeleteAsync<SysUserPost>(up => up.PostId == id, currentUser.UserId);
        });
    }

    private static PostDto MapDto(SysPost post)
        => new()
        {
            Id = post.Id,
            Name = post.Name,
            Code = post.Code,
            Sort = post.Sort,
            Status = post.Status,
            Remark = post.Remark,
            CreatedAt = post.CreatedAt
        };
}
