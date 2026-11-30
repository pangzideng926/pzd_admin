using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Actions.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Actions;

public interface IActionService
{
    Task<List<ActionDto>> GetAllAsync(CancellationToken ct = default);
    Task<ActionDto> CreateAsync(ActionSaveRequest request, CancellationToken ct = default);
    Task<ActionDto> UpdateAsync(long id, ActionSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class ActionService(ISqlSugarClient db, ICurrentUser currentUser) : IActionService
{
    public async Task<List<ActionDto>> GetAllAsync(CancellationToken ct = default)
    {
        var items = await db.Queryable<SysAction>()
            .Where(a => !a.IsDeleted)
            .OrderBy(a => a.Sort)
            .OrderBy(a => a.Id)
            .ToListAsync(ct);

        return items.Select(ToDto).ToList();
    }

    public async Task<ActionDto> CreateAsync(ActionSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysAction>()
            .AnyAsync(a => !a.IsDeleted && a.Code == code, ct);
        if (exists)
        {
            throw new BizException($"动作编码 '{code}' 已存在");
        }

        var now = DateTime.UtcNow;
        var entity = new SysAction
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = code,
            Name = request.Name.Trim(),
            Sort = request.Sort,
            IsBuiltin = false,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            CreatedAt = now,
            UpdatedAt = now
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity);
    }

    public async Task<ActionDto> UpdateAsync(long id, ActionSaveRequest request, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysAction>()
            .Where(a => a.Id == id && !a.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("权限动作不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var code = request.Code.Trim();
        if (entity.IsBuiltin && !string.Equals(entity.Code, code, StringComparison.Ordinal))
        {
            throw new BizException("内置权限动作不允许修改编码");
        }

        var codeExists = await db.Queryable<SysAction>()
            .AnyAsync(a => !a.IsDeleted && a.Id != id && a.Code == code, ct);
        if (codeExists)
        {
            throw new BizException($"动作编码 '{code}' 已存在");
        }

        entity.Code = code;
        entity.Name = request.Name.Trim();
        entity.Sort = request.Sort;
        entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        await db.Updateable(entity)
            .UpdateColumns(a => new { a.Code, a.Name, a.Sort, a.Description, a.UpdatedAt, a.UpdatedBy })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(entity);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysAction>()
            .Where(a => a.Id == id && !a.IsDeleted)
            .FirstAsync(ct)
            ?? throw new BizException("权限动作不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (entity.IsBuiltin)
        {
            throw new BizException("内置权限动作不允许删除");
        }

        await db.SoftDeleteByIdAsync<SysAction>(id, currentUser.UserId);
    }

    private static ActionDto ToDto(SysAction entity) => new(
        entity.Id,
        entity.Code,
        entity.Name,
        entity.Sort,
        entity.IsBuiltin,
        entity.Description,
        entity.CreatedAt,
        entity.UpdatedAt);
}
