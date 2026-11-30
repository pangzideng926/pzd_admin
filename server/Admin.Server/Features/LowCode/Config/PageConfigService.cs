using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System;
using Admin.Server.Features.System.Auth;
using Admin.Server.Features.System.Menus.Entities;
using Microsoft.Extensions.Caching.Memory;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Config;

/// <summary>
/// 低代码页面配置管理服务接口（草稿 CRUD 与版本历史查询）。
/// </summary>
public interface IPageConfigService
{
    Task<PagedResult<PageDto>> GetPageAsync(PageListQuery query, CancellationToken ct = default);
    Task<List<PageDto>> GetAllAsync(int? status = null, CancellationToken ct = default);
    Task<PageDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<List<PageVersionDto>> GetVersionsAsync(long id, CancellationToken ct = default);
    Task<PageDto> CreateAsync(PageSaveRequest request, CancellationToken ct = default);
    Task<PageDto> UpdateAsync(long id, PageSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

/// <summary>
/// 低代码页面配置管理服务实现。
/// </summary>
public sealed class PageConfigService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IMemoryCache cache) : IPageConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<PagedResult<PageDto>> GetPageAsync(
        PageListQuery query,
        CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sugarQuery = db.Queryable<LcPage>()
            .WhereIF(!string.IsNullOrEmpty(keyword), p => p.Name.Contains(keyword!) || p.Code.Contains(keyword!))
            .WhereIF(query.Status.HasValue, p => p.Status == query.Status!.Value)
            .OrderByDescending(p => p.UpdatedAt)
            .OrderByDescending(p => p.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<PageDto>
        {
            Items = items.Select(ToDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<PageDto>> GetAllAsync(int? status = null, CancellationToken ct = default)
    {
        var items = await db.Queryable<LcPage>()
            .WhereIF(status.HasValue, p => p.Status == status!.Value)
            .OrderByDescending(p => p.UpdatedAt)
            .OrderByDescending(p => p.Id)
            .ToListAsync(ct);

        return items.Select(ToDto).ToList();
    }

    public async Task<PageDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var page = await db.Queryable<LcPage>()
            .Where(p => p.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToDto(page);
    }

    public async Task<List<PageVersionDto>> GetVersionsAsync(long id, CancellationToken ct = default)
    {
        var pageExists = await db.Queryable<LcPage>()
            .AnyAsync(p => p.Id == id, ct);
        if (!pageExists)
        {
            throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var versions = await db.Queryable<LcPageVersion>()
            .Where(v => v.PageId == id)
            .OrderByDescending(v => v.Version)
            .OrderByDescending(v => v.Id)
            .ToListAsync(ct);

        return versions.Select(ToVersionDto).ToList();
    }

    public async Task<PageDto> CreateAsync(PageSaveRequest request, CancellationToken ct = default)
    {
        var (config, draftJson) = ParseAndValidateRequest(request);
        var code = config.Basic.Code.Trim();
        var name = config.Basic.Name.Trim();

        var exists = await db.Queryable<LcPage>()
            .AnyAsync(p => p.Code == code, ct);
        if (exists)
        {
            throw new BizException($"页面编码 '{code}' 已存在");
        }

        var entity = new LcPage
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            Code = code,
            Name = name,
            Status = LcPageStatus.Draft,
            PublishedVersion = 0,
            DraftJson = draftJson
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity);
    }

    public async Task<PageDto> UpdateAsync(long id, PageSaveRequest request, CancellationToken ct = default)
    {
        var existing = await db.Queryable<LcPage>()
            .Where(p => p.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var (config, draftJson) = ParseAndValidateRequest(request);
        var newCode = config.Basic.Code.Trim();
        var newName = config.Basic.Name.Trim();

        if (existing.Status == LcPageStatus.Published
            && !string.Equals(existing.Code, newCode, StringComparison.Ordinal))
        {
            throw new BizException("已发布页面不允许修改页面编码");
        }

        if (!string.Equals(existing.Code, newCode, StringComparison.Ordinal))
        {
            var codeConflict = await db.Queryable<LcPage>()
                .AnyAsync(p => p.Code == newCode && p.Id != id, ct);
            if (codeConflict)
            {
                throw new BizException($"页面编码 '{newCode}' 已存在");
            }
        }

        existing.Code = newCode;
        existing.Name = newName;
        existing.DraftJson = draftJson;

        await db.Updateable(existing)
            .UpdateColumns(p => new
            {
                p.Code,
                p.Name,
                p.DraftJson,
                p.UpdatedAt,
                p.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(existing);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var existing = await db.Queryable<LcPage>()
            .Where(p => p.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("低代码页面不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var hadMenu = false;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            var tableIds = await db.Queryable<LcTable>()
                .Where(t => t.PageId == existing.Id)
                .Select(t => t.Id)
                .ToListAsync(ct);

            if (tableIds.Count > 0)
            {
                await db.SoftDeleteAsync<LcColumn>(c => tableIds.Contains(c.TableId), currentUser.UserId);
            }

            await db.SoftDeleteAsync<LcTable>(t => t.PageId == existing.Id, currentUser.UserId);
            await db.SoftDeleteAsync<LcPageVersion>(v => v.PageId == existing.Id, currentUser.UserId);

            // 同步清理已发布菜单与子按钮，避免后续同编码重新发布冲突
            var menuIds = await db.Queryable<SysMenu>()
                .Where(m => m.LowCodeFormId == existing.Id && !m.IsDeleted)
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (menuIds.Count > 0)
            {
                hadMenu = true;
                await db.SoftDeleteAsync<SysMenu>(m => menuIds.Contains(m.Id), currentUser.UserId);
            }

            await db.SoftDeleteByIdAsync<LcPage>(existing.Id, currentUser.UserId);
        });

        if (hadMenu)
        {
            PermissionCacheKeys.BumpGlobalVersion(cache);
            var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
            if (tenantId > 0)
            {
                PermissionCacheKeys.BumpTenantVersion(cache, tenantId);
            }
        }
    }

    private static (PageConfig Config, string DraftJson) ParseAndValidateRequest(PageSaveRequest request)
    {
        if (request.Config is not null)
        {
            PageConfigValidator.ValidateAndCompile(request.Config);
            var serialized = JsonSerializer.Serialize(request.Config, AdminJsonOptions.Default);
            return (request.Config, serialized);
        }

        if (!string.IsNullOrWhiteSpace(request.DraftJson))
        {
            PageConfigValidator.ParseValidateAndCompile(request.DraftJson, out var parsed);
            var normalized = JsonSerializer.Serialize(parsed, AdminJsonOptions.Default);
            return (parsed, normalized);
        }

        throw new BizException("页面配置 config 或 draftJson 不能为空");
    }

    internal static PageDto ToDto(LcPage page)
    {
        PageConfig? config = null;
        if (!string.IsNullOrWhiteSpace(page.DraftJson))
        {
            try
            {
                config = JsonSerializer.Deserialize<PageConfig>(page.DraftJson, JsonOptions);
            }
            catch (JsonException)
            {
                config = null;
            }
        }

        return new PageDto
        {
            Id = page.Id,
            Code = page.Code,
            Name = page.Name,
            Status = page.Status,
            PublishedVersion = page.PublishedVersion,
            DraftJson = page.DraftJson,
            Config = config,
            PublishedAt = page.PublishedAt,
            MenuId = page.MenuId,
            CreatedAt = page.CreatedAt,
            UpdatedAt = page.UpdatedAt
        };
    }

    private static PageVersionDto ToVersionDto(LcPageVersion version)
    {
        PageConfig? config = null;
        if (!string.IsNullOrWhiteSpace(version.ConfigJson))
        {
            try
            {
                config = JsonSerializer.Deserialize<PageConfig>(version.ConfigJson, JsonOptions);
            }
            catch (JsonException)
            {
                config = null;
            }
        }

        IReadOnlyList<DdlChangeItem> changes = [];
        if (!string.IsNullOrWhiteSpace(version.DdlJson))
        {
            try
            {
                changes = JsonSerializer.Deserialize<List<DdlChangeItem>>(version.DdlJson, JsonOptions) ?? [];
            }
            catch (JsonException)
            {
                changes = [];
            }
        }

        return new PageVersionDto
        {
            Id = version.Id,
            PageId = version.PageId,
            Version = version.Version,
            ConfigJson = version.ConfigJson,
            Config = config,
            DdlJson = version.DdlJson,
            Changes = changes,
            PublishedBy = version.PublishedBy,
            PublishedAt = version.PublishedAt,
            CreatedAt = version.CreatedAt
        };
    }
}
