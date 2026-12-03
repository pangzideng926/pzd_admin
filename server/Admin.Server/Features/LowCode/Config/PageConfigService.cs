using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Ddl;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.LowCode.SystemBinding;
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
    IMemoryCache cache,
    ISystemPageSourceRegistry? systemSourceRegistry = null) : IPageConfigService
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

        var prevConfig = TryDeserializeConfig(existing.DraftJson);
        if (prevConfig is not null)
        {
            var prevStorage = NormalizeStorage(prevConfig.Basic?.Storage);
            var newStorage = NormalizeStorage(config.Basic.Storage);

            if (string.Equals(prevStorage, "system", StringComparison.Ordinal))
            {
                ValidateSystemPageImmutableGuards(existing.Code, newCode, prevConfig, config, newStorage);
            }
            else if (existing.Status == LcPageStatus.Published)
            {
                if (!string.Equals(existing.Code, newCode, StringComparison.Ordinal))
                {
                    throw new BizException("已发布页面不允许修改页面编码");
                }

                if (!string.Equals(prevStorage, newStorage, StringComparison.Ordinal))
                {
                    throw new BizException("已发布页面不允许修改存储方式");
                }
            }
        }
        else if (existing.Status == LcPageStatus.Published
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

        var prevConfig = TryDeserializeConfig(existing.DraftJson);
        if (prevConfig is not null
            && string.Equals(NormalizeStorage(prevConfig.Basic?.Storage), "system", StringComparison.Ordinal))
        {
            throw new BizException("系统内置页面不允许删除");
        }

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

    private (PageConfig Config, string DraftJson) ParseAndValidateRequest(PageSaveRequest request)
    {
        PageConfig config;
        if (request.Config is not null)
        {
            config = request.Config;
            NormalizeConfigDefaults(config);
            PageConfigValidator.ValidateAndCompile(config);
        }
        else if (!string.IsNullOrWhiteSpace(request.DraftJson))
        {
            var effectiveJson = PageActionMigrator.TryMigrateConfigJson(request.DraftJson, out var migratedJson)
                ? migratedJson
                : request.DraftJson;

            PageConfigValidator.ParseValidateAndCompile(effectiveJson, out config);
            NormalizeConfigDefaults(config);
        }
        else
        {
            throw new BizException("页面配置 config 或 draftJson 不能为空");
        }

        ValidateSystemBindingIfConfigured(config);

        var serialized = JsonSerializer.Serialize(config, AdminJsonOptions.Default);
        return (config, serialized);
    }

    private void ValidateSystemBindingIfConfigured(PageConfig config)
    {
        if (!string.Equals(NormalizeStorage(config.Basic?.Storage), "system", StringComparison.Ordinal)
            || systemSourceRegistry is null)
        {
            return;
        }

        var sourceCode = config.Basic?.SystemSource?.Trim() ?? string.Empty;
        var systemSource = systemSourceRegistry.GetSource(sourceCode)
            ?? throw new BizException($"绑定的系统数据源 '{sourceCode}' 不存在");

        var sysErrors = PageConfigValidator.ValidateAgainstSystemSource(config, systemSource);
        if (sysErrors.Count > 0)
        {
            throw PageConfigValidator.ToValidationException(sysErrors);
        }
    }

    private static void NormalizeConfigDefaults(PageConfig config)
    {
        config.Basic ??= new PageBasicConfig();
        if (string.IsNullOrWhiteSpace(config.Basic.Category))
        {
            config.Basic.Category = "business";
        }

        config.Basic.Storage = NormalizeStorage(config.Basic.Storage);

        foreach (var detail in config.Details ?? [])
        {
            if (string.IsNullOrWhiteSpace(detail.Kind))
            {
                detail.Kind = "edit";
            }

            detail.BlankRow ??= true;
        }
    }

    private static string NormalizeStorage(string? storage)
        => string.IsNullOrWhiteSpace(storage) ? "auto" : storage.Trim();

    private void ValidateSystemPageImmutableGuards(
        string existingCode,
        string newCode,
        PageConfig prevConfig,
        PageConfig newConfig,
        string newStorage)
    {
        if (!string.Equals(existingCode, newCode, StringComparison.Ordinal))
        {
            throw new BizException("系统内置页面不允许修改页面编码");
        }

        if (!string.Equals("system", newStorage, StringComparison.Ordinal))
        {
            throw new BizException("系统内置页面不允许修改存储方式");
        }

        if (!string.Equals(
            prevConfig.Basic?.SystemSource?.Trim(),
            newConfig.Basic.SystemSource?.Trim(),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException("系统内置页面不允许修改绑定的系统数据源");
        }

        var prevCategory = string.IsNullOrWhiteSpace(prevConfig.Basic?.Category) ? "business" : prevConfig.Basic.Category.Trim();
        var nextCategory = string.IsNullOrWhiteSpace(newConfig.Basic.Category) ? "business" : newConfig.Basic.Category.Trim();
        if (!string.Equals(prevCategory, nextCategory, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException("系统内置页面不允许修改页面类别");
        }

        var prevLayout = prevConfig.Basic?.Layout?.Trim() ?? string.Empty;
        var nextLayout = newConfig.Basic.Layout?.Trim() ?? string.Empty;
        if (!string.Equals(prevLayout, nextLayout, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException("系统内置页面不允许修改页面布局");
        }

        var prevAudit = string.IsNullOrWhiteSpace(prevConfig.Basic?.Audit) ? "none" : prevConfig.Basic.Audit.Trim();
        var nextAudit = string.IsNullOrWhiteSpace(newConfig.Basic.Audit) ? "none" : newConfig.Basic.Audit.Trim();
        if (!string.Equals(prevAudit, nextAudit, StringComparison.OrdinalIgnoreCase))
        {
            throw new BizException("系统内置页面不允许修改审核开关");
        }

        var sourceCode = prevConfig.Basic?.SystemSource?.Trim() ?? string.Empty;
        var systemSource = !string.IsNullOrWhiteSpace(sourceCode) ? systemSourceRegistry?.GetSource(sourceCode) : null;
        var protectedDetailCodes = systemSource is not null
            ? systemSource.DetailTables.Select(d => d.Code).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : (prevConfig.Details ?? []).Select(d => d.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nextDetailCodes = (newConfig.Details ?? [])
            .Select(d => d.Code?.Trim() ?? string.Empty)
            .Where(c => !string.IsNullOrEmpty(c))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var prevDetail in prevConfig.Details ?? [])
        {
            if (protectedDetailCodes.Contains(prevDetail.Code) && !nextDetailCodes.Contains(prevDetail.Code))
            {
                throw new BizException($"系统内置页面不允许删除系统明细表 '{prevDetail.Title}' ({prevDetail.Code})");
            }
        }

        if (systemSource is not null)
        {
            var sysHeaderCodes = systemSource.HeaderFields
                .Select(f => f.Code)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var nextHeaderCodes = (newConfig.Header?.Fields ?? [])
                .Select(f => f.Code?.Trim() ?? string.Empty)
                .Where(c => !string.IsNullOrEmpty(c))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var prevField in prevConfig.Header?.Fields ?? [])
            {
                if (!string.IsNullOrWhiteSpace(prevField.Code)
                    && sysHeaderCodes.Contains(prevField.Code)
                    && !nextHeaderCodes.Contains(prevField.Code))
                {
                    throw new BizException($"系统内置页面不允许删除系统字段 '{prevField.Label}' ({prevField.Code})");
                }
            }

            var nextDetailsByCode = (newConfig.Details ?? [])
                .Where(d => !string.IsNullOrWhiteSpace(d.Code))
                .GroupBy(d => d.Code.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var prevDetail in prevConfig.Details ?? [])
            {
                if (string.IsNullOrWhiteSpace(prevDetail.Code))
                    continue;

                var sysDetailEntry = systemSource.DetailFieldsByTable
                    .FirstOrDefault(kv => string.Equals(kv.Key, prevDetail.Code, StringComparison.OrdinalIgnoreCase));
                if (sysDetailEntry.Value is null)
                    continue;

                var sysDetailCodes = sysDetailEntry.Value
                    .Select(f => f.Code)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var nextDetailFieldCodes = nextDetailsByCode.TryGetValue(prevDetail.Code.Trim(), out var nextDetail)
                    ? (nextDetail.Fields ?? [])
                        .Select(f => f.Code?.Trim() ?? string.Empty)
                        .Where(c => !string.IsNullOrEmpty(c))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var prevField in prevDetail.Fields ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(prevField.Code)
                        && sysDetailCodes.Contains(prevField.Code)
                        && !nextDetailFieldCodes.Contains(prevField.Code))
                    {
                        throw new BizException($"系统内置页面不允许删除系统字段 '{prevField.Label}' ({prevField.Code})");
                    }
                }
            }
        }
    }

    private static PageConfig? TryDeserializeConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PageConfig>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static PageDto ToDto(LcPage page)
    {
        var config = TryDeserializeConfig(page.DraftJson);

        return new PageDto
        {
            Id = page.Id,
            Code = page.Code,
            Name = page.Name,
            Category = string.IsNullOrWhiteSpace(config?.Basic?.Category) ? "business" : config.Basic.Category,
            Storage = NormalizeStorage(config?.Basic?.Storage),
            SystemSource = config?.Basic?.SystemSource,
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
