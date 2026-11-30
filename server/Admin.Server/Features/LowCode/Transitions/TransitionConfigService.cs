using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Transitions;

/// <summary>
/// 单据流转规则配置与推送日志查询服务接口。
/// </summary>
public interface ITransitionConfigService
{
    Task<PagedResult<TransitionRuleDto>> GetPageAsync(TransitionListQuery query, CancellationToken ct = default);
    Task<List<TransitionRuleDto>> GetAllEnabledAsync(CancellationToken ct = default);
    Task<List<TransitionRuleDto>> GetByPageAsync(string pageCode, CancellationToken ct = default);
    Task<TransitionRuleDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<TransitionRuleDto> CreateAsync(TransitionSaveRequest request, CancellationToken ct = default);
    Task<TransitionRuleDto> UpdateAsync(long id, TransitionSaveRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task<PagedResult<PushLogDto>> GetPushLogsAsync(PushLogListQuery query, CancellationToken ct = default);
    Task<PushLogDto> GetPushLogByIdAsync(long id, CancellationToken ct = default);
}

/// <summary>
/// 单据流转规则配置与推送日志查询服务实现。
/// </summary>
public sealed class TransitionConfigService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : ITransitionConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<PagedResult<TransitionRuleDto>> GetPageAsync(
        TransitionListQuery query,
        CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var sourcePage = query.SourcePage?.Trim();
        var targetPage = query.TargetPage?.Trim();

        var sugarQuery = db.Queryable<LcTransition>()
            .WhereIF(!string.IsNullOrEmpty(keyword), t => t.Name.Contains(keyword!) || t.Code.Contains(keyword!))
            .WhereIF(!string.IsNullOrEmpty(sourcePage), t => t.SourcePage == sourcePage!)
            .WhereIF(!string.IsNullOrEmpty(targetPage), t => t.TargetPage == targetPage!)
            .WhereIF(query.Enabled.HasValue, t => t.Enabled == query.Enabled!.Value)
            .OrderBy(t => t.Sort)
            .OrderByDescending(t => t.UpdatedAt)
            .OrderByDescending(t => t.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<TransitionRuleDto>
        {
            Items = rows.Select(ToDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<TransitionRuleDto>> GetAllEnabledAsync(CancellationToken ct = default)
    {
        var rows = await db.Queryable<LcTransition>()
            .Where(t => t.Enabled)
            .OrderBy(t => t.Sort)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        return rows.Select(ToDto).ToList();
    }

    public async Task<List<TransitionRuleDto>> GetByPageAsync(string pageCode, CancellationToken ct = default)
    {
        var trimmed = pageCode?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return [];
        }

        var rows = await db.Queryable<LcTransition>()
            .Where(t => t.Enabled)
            .OrderBy(t => t.Sort)
            .OrderBy(t => t.Id)
            .ToListAsync(ct);

        var result = new List<TransitionRuleDto>();
        foreach (var row in rows)
        {
            var dto = ToDto(row);
            var isTarget = string.Equals(row.TargetPage, trimmed, StringComparison.OrdinalIgnoreCase);
            var isSource = string.Equals(row.SourcePage, trimmed, StringComparison.OrdinalIgnoreCase)
                || (dto.Config?.Sources?.Any(s => string.Equals(s.Page, trimmed, StringComparison.OrdinalIgnoreCase)) ?? false);

            if (isTarget || isSource)
            {
                result.Add(dto);
            }
        }

        return result;
    }

    public async Task<TransitionRuleDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<LcTransition>()
            .Where(t => t.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("流转规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToDto(entity);
    }

    public async Task<TransitionRuleDto> CreateAsync(TransitionSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var config = ParseRequestConfig(request);
        var code = config.Code.Trim();

        var exists = await db.Queryable<LcTransition>()
            .AnyAsync(t => t.Code == code, ct);
        if (exists)
        {
            throw new BizException($"流转规则编码 '{code}' 已存在");
        }

        await ValidateAgainstPublishedPagesAndOtherRulesAsync(config, excludeId: null, ct);

        var entity = new LcTransition
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0,
            Code = code,
            Name = config.Name.Trim(),
            SourcePage = config.Sources[0].Page.Trim(),
            TargetPage = config.Target.Page.Trim(),
            Enabled = config.Enabled,
            Sort = request.Sort ?? 0,
            Description = request.Description?.Trim(),
            ConfigJson = JsonSerializer.Serialize(config, AdminJsonOptions.Default)
        };

        await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        return ToDto(entity);
    }

    public async Task<TransitionRuleDto> UpdateAsync(long id, TransitionSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var existing = await db.Queryable<LcTransition>()
            .Where(t => t.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("流转规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var config = ParseRequestConfig(request);
        var code = config.Code.Trim();

        if (!string.Equals(existing.Code, code, StringComparison.Ordinal))
        {
            var codeConflict = await db.Queryable<LcTransition>()
                .AnyAsync(t => t.Code == code && t.Id != id, ct);
            if (codeConflict)
            {
                throw new BizException($"流转规则编码 '{code}' 已存在");
            }
        }

        await ValidateAgainstPublishedPagesAndOtherRulesAsync(config, excludeId: id, ct);

        existing.Code = code;
        existing.Name = config.Name.Trim();
        existing.SourcePage = config.Sources[0].Page.Trim();
        existing.TargetPage = config.Target.Page.Trim();
        existing.Enabled = config.Enabled;
        if (request.Sort.HasValue)
        {
            existing.Sort = request.Sort.Value;
        }
        if (request.Description is not null)
        {
            existing.Description = request.Description.Trim();
        }
        existing.ConfigJson = JsonSerializer.Serialize(config, AdminJsonOptions.Default);

        await db.Updateable(existing)
            .UpdateColumns(t => new
            {
                t.Code,
                t.Name,
                t.SourcePage,
                t.TargetPage,
                t.Enabled,
                t.Sort,
                t.Description,
                t.ConfigJson,
                t.UpdatedAt,
                t.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return ToDto(existing);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var exists = await db.Queryable<LcTransition>()
            .AnyAsync(t => t.Id == id, ct);
        if (!exists)
        {
            throw new BizException("流转规则不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        await db.SoftDeleteByIdAsync<LcTransition>(id, currentUser.UserId);
    }

    public async Task<PagedResult<PushLogDto>> GetPushLogsAsync(
        PushLogListQuery query,
        CancellationToken ct = default)
    {
        var ruleCode = query.RuleCode?.Trim();
        var status = query.Status?.Trim();
        var sourcePage = query.SourcePage?.Trim();
        var targetPage = query.TargetPage?.Trim();

        var sugarQuery = db.Queryable<LcPushLog>()
            .WhereIF(!string.IsNullOrEmpty(ruleCode), l => l.RuleCode == ruleCode!)
            .WhereIF(!string.IsNullOrEmpty(status), l => l.Status == status!)
            .WhereIF(!string.IsNullOrEmpty(sourcePage), l => l.SourcePage == sourcePage!)
            .WhereIF(!string.IsNullOrEmpty(targetPage), l => l.TargetPage == targetPage!)
            .OrderByDescending(l => l.CreatedAt)
            .OrderByDescending(l => l.Id);

        RefAsync<int> total = 0;
        var rows = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<PushLogDto>
        {
            Items = rows.Select(ToPushLogDto).ToList(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<PushLogDto> GetPushLogByIdAsync(long id, CancellationToken ct = default)
    {
        var row = await db.Queryable<LcPushLog>()
            .Where(l => l.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("推单执行记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return ToPushLogDto(row);
    }

    private async Task ValidateAgainstPublishedPagesAndOtherRulesAsync(
        TransitionRuleConfig config,
        long? excludeId,
        CancellationToken ct)
    {
        var publishedPagesByCode = await LoadPublishedPageConfigsAsync(ct);
        var otherEntities = await db.Queryable<LcTransition>()
            .WhereIF(excludeId.HasValue, t => t.Id != excludeId!.Value)
            .ToListAsync(ct);

        var otherRules = new List<TransitionRuleConfig>(otherEntities.Count);
        foreach (var entity in otherEntities)
        {
            var parsed = TryDeserializeConfig(entity.ConfigJson);
            if (parsed is not null)
            {
                parsed.Enabled = entity.Enabled;
                otherRules.Add(parsed);
            }
        }

        TransitionRuleValidator.ValidateAndThrow(config, publishedPagesByCode, otherRules);
    }

    private async Task<Dictionary<string, PageConfig>> LoadPublishedPageConfigsAsync(CancellationToken ct)
    {
        var pages = await db.Queryable<LcPage>()
            .Where(p => p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .ToListAsync(ct);

        var result = new Dictionary<string, PageConfig>(StringComparer.OrdinalIgnoreCase);
        if (pages.Count == 0)
        {
            return result;
        }

        var pageIds = pages.Select(p => p.Id).ToList();
        var versions = await db.Queryable<LcPageVersion>()
            .Where(v => pageIds.Contains(v.PageId))
            .ToListAsync(ct);

        var versionByPageAndVer = versions.ToDictionary(v => (v.PageId, v.Version));

        foreach (var page in pages)
        {
            PageConfig? cfg = null;
            if (versionByPageAndVer.TryGetValue((page.Id, page.PublishedVersion), out var ver)
                && !string.IsNullOrWhiteSpace(ver.ConfigJson))
            {
                cfg = TryDeserializePageConfig(ver.ConfigJson);
            }

            cfg ??= TryDeserializePageConfig(page.DraftJson);
            if (cfg is not null)
            {
                result[page.Code] = cfg;
            }
        }

        return result;
    }

    private static TransitionRuleConfig ParseRequestConfig(TransitionSaveRequest request)
    {
        TransitionRuleConfig? config;
        if (request.Config is not null)
        {
            config = request.Config;
        }
        else if (!string.IsNullOrWhiteSpace(request.ConfigJson))
        {
            try
            {
                config = JsonSerializer.Deserialize<TransitionRuleConfig>(request.ConfigJson, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new ValidationException([new ValidationFailure("configJson", $"流转规则 JSON 格式无效: {ex.Message}")]);
            }
        }
        else
        {
            throw new ValidationException([new ValidationFailure("config", "流转规则配置 config 或 configJson 不能为空")]);
        }

        if (config is null)
        {
            throw new ValidationException([new ValidationFailure("config", "流转规则配置不能为空")]);
        }

        if (request.Enabled.HasValue)
        {
            config.Enabled = request.Enabled.Value;
        }

        config.Code = config.Code?.Trim() ?? string.Empty;
        config.Name = config.Name?.Trim() ?? string.Empty;
        return config;
    }

    private static TransitionRuleConfig? TryDeserializeConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<TransitionRuleConfig>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PageConfig? TryDeserializePageConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PageConfig>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static TransitionRuleDto ToDto(LcTransition entity)
    {
        var config = TryDeserializeConfig(entity.ConfigJson);
        if (config is not null)
        {
            config.Enabled = entity.Enabled;
        }

        return new TransitionRuleDto
        {
            Id = entity.Id,
            Code = entity.Code,
            Name = entity.Name,
            SourcePage = entity.SourcePage,
            TargetPage = entity.TargetPage,
            Enabled = entity.Enabled,
            Sort = entity.Sort,
            Description = entity.Description,
            ConfigJson = entity.ConfigJson,
            Config = config,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };
    }

    internal static PushLogDto ToPushLogDto(LcPushLog entity) => new()
    {
        Id = entity.Id,
        RuleCode = entity.RuleCode,
        SourcePage = entity.SourcePage,
        SourceId = entity.SourceId,
        SourceLineId = entity.SourceLineId,
        Event = entity.Event,
        Depth = entity.Depth,
        Status = entity.Status,
        TargetPage = entity.TargetPage,
        TargetId = entity.TargetId,
        TaskId = entity.TaskId,
        Error = entity.Error,
        TraceId = entity.TraceId,
        Attempts = entity.Attempts,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };
}
