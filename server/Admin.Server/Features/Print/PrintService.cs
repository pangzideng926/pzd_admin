using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.Print.Entities;
using SqlSugar;

namespace Admin.Server.Features.Print;

public interface IPrintService
{
    Task<PagedResult<PrintTemplateDto>> GetPageAsync(PrintTemplatePageQuery query, CancellationToken ct = default);
    Task<PrintTemplateDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<PrintTemplateDto> GetByCodeAsync(string code, CancellationToken ct = default);
    Task<List<PrintTemplateDto>> GetByFormAsync(long formId, CancellationToken ct = default);
    Task<PrintFormFieldsDto> GetFormFieldsAsync(long formId, CancellationToken ct = default);
    Task<PrintTemplateDto> CreateAsync(PrintTemplateSaveRequest request, CancellationToken ct = default);
    Task<PrintTemplateDto> UpdateAsync(long id, PrintTemplateSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class PrintService(
    ISqlSugarClient db,
    ICurrentUser currentUser) : IPrintService
{
    public async Task<PagedResult<PrintTemplateDto>> GetPageAsync(
        PrintTemplatePageQuery query,
        CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var hasTemplateType = !string.IsNullOrWhiteSpace(query.TemplateType);
        var templateTypeFilter = hasTemplateType ? PrintTemplateTypes.Normalize(query.TemplateType) : null;
        if (hasTemplateType && !PrintTemplateTypes.IsValid(query.TemplateType))
        {
            templateTypeFilter = query.TemplateType!.Trim();
        }

        var sugarQuery = db.Queryable<PrintTemplate>()
            .WhereIF(!string.IsNullOrEmpty(keyword), x => x.Name.Contains(keyword!) || x.Code.Contains(keyword!))
            .WhereIF(hasTemplateType, x => x.TemplateType == templateTypeFilter!)
            .WhereIF(query.LowCodeFormId.HasValue, x => x.LowCodeFormId == query.LowCodeFormId!.Value)
            .WhereIF(query.Status.HasValue, x => x.Status == query.Status!.Value)
            .OrderByDescending(x => x.UpdatedAt)
            .OrderByDescending(x => x.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var formNames = await LoadFormNamesAsync(items, ct);

        return new PagedResult<PrintTemplateDto>
        {
            Items = items.Select(x => ToDto(x, formNames)).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<PrintTemplateDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<PrintTemplate>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("打印模板不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var formNames = await LoadFormNamesAsync([entity], ct);
        return ToDto(entity, formNames);
    }

    public async Task<PrintTemplateDto> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        var trimmedCode = code.Trim();
        var entity = await db.Queryable<PrintTemplate>()
            .Where(x => x.Code == trimmedCode && x.Status == PrintTemplateStatus.Enabled)
            .FirstAsync(ct)
            ?? throw new BizException("打印模板不存在或已禁用", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var formNames = await LoadFormNamesAsync([entity], ct);
        return ToDto(entity, formNames);
    }

    public async Task<List<PrintTemplateDto>> GetByFormAsync(long formId, CancellationToken ct = default)
    {
        var items = await db.Queryable<PrintTemplate>()
            .Where(x => x.LowCodeFormId == formId && x.Status == PrintTemplateStatus.Enabled)
            .OrderByDescending(x => x.UpdatedAt)
            .OrderByDescending(x => x.Id)
            .ToListAsync(ct);

        var formNames = await LoadFormNamesAsync(items, ct);
        return items.Select(x => ToDto(x, formNames)).ToList();
    }

    public async Task<PrintFormFieldsDto> GetFormFieldsAsync(long formId, CancellationToken ct = default)
    {
        var page = await db.Queryable<LcPage>()
            .Where(p => p.Id == formId)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var tables = await db.Queryable<LcTable>()
            .Where(t => t.PageId == page.Id && t.Status == LcMetaStatus.Active)
            .OrderBy(t => t.Role)
            .OrderBy(t => t.Sort)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        var tableIds = tables.Select(t => t.Id).ToList();
        var columns = tableIds.Count == 0
            ? []
            : await db.Queryable<LcColumn>()
                .Where(c => tableIds.Contains(c.TableId) && c.Status == LcMetaStatus.Active)
                .OrderBy(c => c.Sort)
                .OrderBy(c => c.Id)
                .ToListAsync(ct);

        var columnsByTable = columns
            .GroupBy(c => c.TableId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(ToFieldItem).ToList());

        var headerTable = tables.FirstOrDefault(t => t.Role == LcTableRole.Header);
        var mainFields = headerTable is not null && columnsByTable.TryGetValue(headerTable.Id, out var mCols)
            ? mCols
            : [];

        var detailTables = tables
            .Where(t => t.Role == LcTableRole.Detail)
            .Select(t => new PrintDetailTableDto
            {
                Code = t.Code,
                Name = t.Name,
                Columns = columnsByTable.TryGetValue(t.Id, out var dCols) ? dCols : []
            })
            .ToList();

        return new PrintFormFieldsDto
        {
            FormId = page.Id,
            FormCode = page.Code,
            FormName = page.Name,
            MainFields = mainFields,
            DetailTables = detailTables
        };
    }

    public async Task<PrintTemplateDto> CreateAsync(PrintTemplateSaveRequest request, CancellationToken ct = default)
    {
        var code = request.Code.Trim();
        var exists = await db.Queryable<PrintTemplate>()
            .AnyAsync(x => x.Code == code, ct);
        if (exists)
        {
            throw new BizException($"打印模板编码 '{code}' 已存在");
        }

        var formName = await ValidateLowCodeFormAsync(request.LowCodeFormId, ct);

        var entity = new PrintTemplate
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = code,
            Name = request.Name.Trim(),
            TemplateType = PrintTemplateTypes.Normalize(request.TemplateType),
            PaperType = NormalizePaperType(request.PaperType),
            Width = request.Width,
            Height = request.Height,
            Orientation = NormalizeOrientation(request.Orientation),
            TemplateJson = request.TemplateJson,
            SampleDataJson = request.SampleDataJson,
            FieldsJson = request.FieldsJson,
            RequiredFieldsJson = PrintRequiredFieldHelper.SerializeOrNull(request.RequiredFields),
            LowCodeFormId = request.LowCodeFormId,
            Status = request.Status
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity, formName);
    }

    public async Task<PrintTemplateDto> UpdateAsync(long id, PrintTemplateSaveRequest request, CancellationToken ct = default)
    {
        var entity = await db.Queryable<PrintTemplate>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("打印模板不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var code = request.Code.Trim();
        var codeExists = await db.Queryable<PrintTemplate>()
            .AnyAsync(x => x.Code == code && x.Id != id, ct);
        if (codeExists)
        {
            throw new BizException($"打印模板编码 '{code}' 已存在");
        }

        var formName = await ValidateLowCodeFormAsync(request.LowCodeFormId, ct);

        entity.Code = code;
        entity.Name = request.Name.Trim();
        entity.TemplateType = PrintTemplateTypes.Normalize(request.TemplateType);
        entity.PaperType = NormalizePaperType(request.PaperType);
        entity.Width = request.Width;
        entity.Height = request.Height;
        entity.Orientation = NormalizeOrientation(request.Orientation);
        entity.TemplateJson = request.TemplateJson;
        entity.SampleDataJson = request.SampleDataJson;
        entity.FieldsJson = request.FieldsJson;
        entity.RequiredFieldsJson = PrintRequiredFieldHelper.SerializeOrNull(request.RequiredFields);
        entity.LowCodeFormId = request.LowCodeFormId;
        entity.Status = request.Status;

        await db.Updateable(entity)
            .UpdateColumns(x => new
            {
                x.Code,
                x.Name,
                x.TemplateType,
                x.PaperType,
                x.Width,
                x.Height,
                x.Orientation,
                x.TemplateJson,
                x.SampleDataJson,
                x.FieldsJson,
                x.RequiredFieldsJson,
                x.LowCodeFormId,
                x.Status,
                x.UpdatedAt,
                x.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(entity, formName);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<PrintTemplate>()
            .AnyAsync(x => x.Id == id, ct);
        if (!exists)
        {
            throw new BizException("打印模板不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        await db.SoftDeleteByIdAsync<PrintTemplate>(id, currentUser.UserId);
    }

    private async Task<string?> ValidateLowCodeFormAsync(long? formId, CancellationToken ct)
    {
        if (!formId.HasValue)
        {
            return null;
        }

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Id == formId.Value)
            .FirstAsync(ct)
            ?? throw new BizException("关联的低代码页面不存在");

        return page.Name;
    }

    private async Task<Dictionary<long, string>> LoadFormNamesAsync(
        IReadOnlyCollection<PrintTemplate> templates,
        CancellationToken ct)
    {
        var pageIds = templates
            .Where(t => t.LowCodeFormId.HasValue)
            .Select(t => t.LowCodeFormId!.Value)
            .Distinct()
            .ToList();

        if (pageIds.Count == 0)
        {
            return [];
        }

        var pages = await db.Queryable<LcPage>()
            .Where(p => pageIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name })
            .ToListAsync(ct);

        return pages.ToDictionary(p => p.Id, p => p.Name);
    }

    private static string NormalizePaperType(string paperType)
    {
        if (string.Equals(paperType, "A5", StringComparison.OrdinalIgnoreCase))
            return "A5";
        if (string.Equals(paperType, "Custom", StringComparison.OrdinalIgnoreCase))
            return "Custom";
        return "A4";
    }

    private static string NormalizeOrientation(string orientation)
        => string.Equals(orientation, "landscape", StringComparison.OrdinalIgnoreCase)
            ? "landscape"
            : "portrait";

    private static PrintFieldItemDto ToFieldItem(LcColumn col) => new()
    {
        Field = col.Code,
        Text = col.Name,
        DataType = col.DataType,
        DictCode = col.DictCode
    };

    private static PrintTemplateDto ToDto(PrintTemplate entity, IReadOnlyDictionary<long, string> formNames)
    {
        string? formName = null;
        if (entity.LowCodeFormId.HasValue)
        {
            formNames.TryGetValue(entity.LowCodeFormId.Value, out formName);
        }

        return ToDto(entity, formName);
    }

    private static PrintTemplateDto ToDto(PrintTemplate entity, string? formName) => new()
    {
        Id = entity.Id,
        Code = entity.Code,
        Name = entity.Name,
        TemplateType = string.IsNullOrWhiteSpace(entity.TemplateType)
            ? PrintTemplateTypes.Document
            : entity.TemplateType,
        PaperType = entity.PaperType,
        Width = entity.Width,
        Height = entity.Height,
        Orientation = entity.Orientation,
        TemplateJson = entity.TemplateJson,
        SampleDataJson = entity.SampleDataJson,
        FieldsJson = entity.FieldsJson,
        RequiredFields = PrintRequiredFieldHelper.MergeEffective(entity.RequiredFieldsJson, entity.FieldsJson),
        LowCodeFormId = entity.LowCodeFormId,
        LowCodeFormName = formName,
        Status = entity.Status,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };
}
