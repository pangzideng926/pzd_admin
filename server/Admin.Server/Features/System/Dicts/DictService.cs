using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.System.Dicts.Entities;
using SqlSugar;

namespace Admin.Server.Features.System.Dicts;

public interface IDictService
{
    Task<PagedResult<DictTypeDto>> GetTypesPageAsync(DictPageQuery query, CancellationToken ct = default);
    Task<DictTypeDto> CreateTypeAsync(DictTypeSaveRequest request, CancellationToken ct = default);
    Task<DictTypeDto> UpdateTypeAsync(long id, DictTypeSaveRequest request, CancellationToken ct = default);
    Task DeleteTypeAsync(long id, CancellationToken ct = default);

    Task<List<DictDataDto>> GetItemsByCodeAsync(string dictCode, CancellationToken ct = default);
    Task<PagedResult<DictDataDto>> GetItemsPageByTypeAsync(long dictTypeId, DictPageQuery query, CancellationToken ct = default);
    Task<DictDataDto> CreateItemAsync(DictDataSaveRequest request, CancellationToken ct = default);
    Task<DictDataDto> UpdateItemAsync(long id, DictDataSaveRequest request, CancellationToken ct = default);
    Task DeleteItemAsync(long id, CancellationToken ct = default);
}

public sealed class DictService(ISqlSugarClient db, ICurrentUser currentUser) : IDictService
{
    public async Task<PagedResult<DictTypeDto>> GetTypesPageAsync(DictPageQuery query, CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<SysDictType>()
            .WhereIF(!string.IsNullOrEmpty(keyword), t => t.Name.Contains(keyword!) || t.Code.Contains(keyword!))
            .WhereIF(query.Status.HasValue, t => t.Status == query.Status!.Value)
            .OrderByDescending(t => t.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<DictTypeDto>
        {
            Items = items.Select(MapTypeDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<DictTypeDto> CreateTypeAsync(DictTypeSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<SysDictType>().AnyAsync(t => t.Code == code, ct);
        if (exists)
        {
            throw new BizException($"字典编码 '{code}' 已存在");
        }

        var entity = new SysDictType
        {
            Name = request.Name.Trim(),
            Code = code,
            Status = request.Status,
            Remark = request.Remark
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapTypeDto(entity);
    }

    public async Task<DictTypeDto> UpdateTypeAsync(long id, DictTypeSaveRequest request, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysDictType>()
            .Where(t => t.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("字典类型不存在", 404, 404);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<SysDictType>()
            .AnyAsync(t => t.Code == code && t.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"字典编码 '{code}' 已存在");
        }

        entity.Name = request.Name.Trim();
        entity.Code = code;
        entity.Status = request.Status;
        entity.Remark = request.Remark;

        await db.Updateable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapTypeDto(entity);
    }

    public async Task DeleteTypeAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysDictType>().AnyAsync(t => t.Id == id, ct);
        if (!exists)
        {
            throw new BizException("字典类型不存在", 404, 404);
        }

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            await db.SoftDeleteByIdAsync<SysDictType>(id, currentUser.UserId);
            await db.SoftDeleteAsync<SysDictData>(d => d.DictTypeId == id, currentUser.UserId);
        });
    }

    public async Task<List<DictDataDto>> GetItemsByCodeAsync(string dictCode, CancellationToken ct = default)
    {
        var code = dictCode.Trim();
        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.Code == code && t.Status == 1)
            .FirstAsync(ct);

        if (dictType is null)
        {
            return [];
        }

        var items = await db.Queryable<SysDictData>()
            .Where(d => d.DictTypeId == dictType.Id && d.Status == 1)
            .OrderBy(d => d.Sort)
            .OrderBy(d => d.Id)
            .ToListAsync(ct);

        return items.Select(d => MapDataDto(d, dictType.Code)).ToList();
    }

    public async Task<PagedResult<DictDataDto>> GetItemsPageByTypeAsync(
        long dictTypeId,
        DictPageQuery query,
        CancellationToken ct = default)
    {
        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.Id == dictTypeId)
            .FirstAsync(ct)
            ?? throw new BizException("字典类型不存在", 404, 404);

        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<SysDictData>()
            .Where(d => d.DictTypeId == dictTypeId)
            .WhereIF(!string.IsNullOrEmpty(keyword), d => d.Label.Contains(keyword!) || d.Value.Contains(keyword!))
            .WhereIF(query.Status.HasValue, d => d.Status == query.Status!.Value)
            .OrderBy(d => d.Sort)
            .OrderBy(d => d.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<DictDataDto>
        {
            Items = items.Select(d => MapDataDto(d, dictType.Code)).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<DictDataDto> CreateItemAsync(DictDataSaveRequest request, CancellationToken ct = default)
    {
        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.Id == request.DictTypeId)
            .FirstAsync(ct)
            ?? throw new BizException("字典类型不存在");

        var value = request.Value.Trim();
        var valueExists = await db.Queryable<SysDictData>()
            .AnyAsync(d => d.DictTypeId == request.DictTypeId && d.Value == value, ct);
        if (valueExists)
        {
            throw new BizException($"字典键值 '{value}' 已存在");
        }

        var entity = new SysDictData
        {
            DictTypeId = request.DictTypeId,
            Label = request.Label.Trim(),
            Value = value,
            TagColor = request.Color?.Trim(),
            Sort = request.Sort,
            Status = request.Status,
            Remark = request.Remark
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapDataDto(entity, dictType.Code);
    }

    public async Task<DictDataDto> UpdateItemAsync(long id, DictDataSaveRequest request, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysDictData>()
            .Where(d => d.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("字典数据不存在", 404, 404);

        var dictType = await db.Queryable<SysDictType>()
            .Where(t => t.Id == request.DictTypeId)
            .FirstAsync(ct)
            ?? throw new BizException("字典类型不存在");

        var value = request.Value.Trim();
        var valueExists = await db.Queryable<SysDictData>()
            .AnyAsync(d => d.DictTypeId == request.DictTypeId && d.Value == value && d.Id != id, ct);
        if (valueExists)
        {
            throw new BizException($"字典键值 '{value}' 已存在");
        }

        entity.DictTypeId = request.DictTypeId;
        entity.Label = request.Label.Trim();
        entity.Value = value;
        entity.TagColor = request.Color?.Trim();
        entity.Sort = request.Sort;
        entity.Status = request.Status;
        entity.Remark = request.Remark;

        await db.Updateable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return MapDataDto(entity, dictType.Code);
    }

    public async Task DeleteItemAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<SysDictData>().AnyAsync(d => d.Id == id, ct);
        if (!exists)
        {
            throw new BizException("字典数据不存在", 404, 404);
        }

        await db.SoftDeleteByIdAsync<SysDictData>(id, currentUser.UserId);
    }

    private static DictTypeDto MapTypeDto(SysDictType entity)
        => new()
        {
            Id = entity.Id,
            Name = entity.Name,
            Code = entity.Code,
            Status = entity.Status,
            Remark = entity.Remark,
            CreatedAt = entity.CreatedAt
        };

    private static DictDataDto MapDataDto(SysDictData entity, string dictCode)
        => new()
        {
            Id = entity.Id,
            DictTypeId = entity.DictTypeId,
            DictCode = dictCode,
            Label = entity.Label,
            Value = entity.Value,
            Color = entity.TagColor,
            Sort = entity.Sort,
            Status = entity.Status,
            Remark = entity.Remark
        };
}
