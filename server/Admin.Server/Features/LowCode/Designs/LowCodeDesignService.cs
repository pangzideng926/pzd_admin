using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Designs;

public interface ILowCodeDesignService
{
    Task<PagedResult<LowCodeFormDto>> GetPageAsync(LowCodeFormPageQuery query, CancellationToken ct = default);
    Task<List<LowCodeFormDto>> GetAllAsync(int? status = null, CancellationToken ct = default);
    Task<LowCodeFormDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<LowCodeFormDto> CreateAsync(LowCodeFormCreateRequest request, CancellationToken ct = default);
    Task<LowCodeFormDto> UpdateAsync(long id, LowCodeFormUpdateRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class LowCodeDesignService(
    ISqlSugarClient db,
    ICurrentUser currentUser) : ILowCodeDesignService
{
    public async Task<PagedResult<LowCodeFormDto>> GetPageAsync(
        LowCodeFormPageQuery query,
        CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<LcForm>()
            .WhereIF(!string.IsNullOrEmpty(keyword), f => f.Name.Contains(keyword!) || f.Code.Contains(keyword!))
            .WhereIF(query.Status.HasValue, f => f.Status == query.Status!.Value)
            .OrderByDescending(f => f.UpdatedAt)
            .OrderByDescending(f => f.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<LowCodeFormDto>
        {
            Items = items.Select(ToDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<LowCodeFormDto>> GetAllAsync(int? status = null, CancellationToken ct = default)
    {
        var items = await db.Queryable<LcForm>()
            .WhereIF(status.HasValue, f => f.Status == status!.Value)
            .OrderByDescending(f => f.UpdatedAt)
            .OrderByDescending(f => f.Id)
            .ToListAsync(ct);

        return items.Select(ToDto).ToList();
    }

    public async Task<LowCodeFormDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var form = await db.Queryable<LcForm>()
            .Where(f => f.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("低代码表单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToDto(form);
    }

    public async Task<LowCodeFormDto> CreateAsync(LowCodeFormCreateRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var compiled = LowCodeMetaValidator.ParseValidateAndCompile(code, request.DesignJson);

        var exists = await db.Queryable<LcForm>()
            .AnyAsync(f => f.Code == code, ct);
        if (exists)
        {
            throw new BizException($"表单编码 '{code}' 已存在");
        }

        var entity = new LcForm
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = compiled.FormCode,
            Name = request.Name.Trim(),
            Status = LcFormStatus.Draft,
            Version = 0,
            DesignJson = request.DesignJson,
            SchemaJson = request.SchemaJson,
            ListJson = request.ListJson
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity);
    }

    public async Task<LowCodeFormDto> UpdateAsync(long id, LowCodeFormUpdateRequest request, CancellationToken ct = default)
    {
        var existing = await db.Queryable<LcForm>()
            .Where(f => f.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("低代码表单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var compiled = LowCodeMetaValidator.ParseValidateAndCompile(existing.Code, request.DesignJson);

        if (existing.Status == LcFormStatus.Published)
        {
            var existingMain = await db.Queryable<LcTable>()
                .Where(t => t.FormId == existing.Id && t.Role == LcTableRole.Main && t.Status == LcMetaStatus.Active)
                .FirstAsync(ct);

            if (existingMain is not null
                && !string.Equals(existingMain.Code, compiled.MainTable.Code, StringComparison.Ordinal))
            {
                throw new BizException("已发布表单不允许修改主表编码");
            }
        }

        existing.Name = request.Name.Trim();
        existing.DesignJson = request.DesignJson;
        existing.SchemaJson = request.SchemaJson;
        existing.ListJson = request.ListJson;

        await db.Updateable(existing)
            .UpdateColumns(f => new
            {
                f.Name,
                f.DesignJson,
                f.SchemaJson,
                f.ListJson,
                f.UpdatedAt,
                f.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(existing);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var existing = await db.Queryable<LcForm>()
            .Where(f => f.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("低代码表单不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            var tableIds = await db.Queryable<LcTable>()
                .Where(t => t.FormId == existing.Id)
                .Select(t => t.Id)
                .ToListAsync(ct);

            if (tableIds.Count > 0)
            {
                await db.SoftDeleteAsync<LcColumn>(c => tableIds.Contains(c.TableId), currentUser.UserId);
            }

            await db.SoftDeleteAsync<LcTable>(t => t.FormId == existing.Id, currentUser.UserId);
            await db.SoftDeleteAsync<LcFormVersion>(v => v.FormId == existing.Id, currentUser.UserId);
            await db.SoftDeleteByIdAsync<LcForm>(existing.Id, currentUser.UserId);
        });
    }

    internal static LowCodeFormDto ToDto(LcForm form) => new()
    {
        Id = form.Id,
        Code = form.Code,
        Name = form.Name,
        Status = form.Status,
        Version = form.Version,
        DesignJson = form.DesignJson,
        SchemaJson = form.SchemaJson,
        ListJson = form.ListJson,
        PublishedAt = form.PublishedAt,
        MenuId = form.MenuId,
        CreatedAt = form.CreatedAt,
        UpdatedAt = form.UpdatedAt
    };
}
