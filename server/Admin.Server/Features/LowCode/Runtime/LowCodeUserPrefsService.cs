using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.System;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 低代码用户个人偏好服务接口（查询方案与列展示偏好，按租户+用户+页面隔离）。
/// </summary>
public interface ILowCodeUserPrefsService
{
    Task<List<UserSchemeDto>> GetSchemesAsync(string code, CancellationToken ct = default);
    Task<UserSchemeDto> CreateSchemeAsync(string code, SaveUserSchemeRequest request, CancellationToken ct = default);
    Task<UserSchemeDto> UpdateSchemeAsync(string code, long id, SaveUserSchemeRequest request, CancellationToken ct = default);
    Task DeleteSchemeAsync(string code, long id, CancellationToken ct = default);
    Task<UserColumnsDto> GetColumnsAsync(string code, CancellationToken ct = default);
    Task<UserColumnsDto> SaveColumnsAsync(string code, SaveUserColumnsRequest request, CancellationToken ct = default);
}

/// <summary>
/// 低代码用户个人偏好服务实现。
/// </summary>
public sealed class LowCodeUserPrefsService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider) : ILowCodeUserPrefsService
{
    private static readonly JsonSerializerOptions JsonOptions = new(AdminJsonOptions.Default)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<List<UserSchemeDto>> GetSchemesAsync(string code, CancellationToken ct = default)
    {
        var (userId, tenantId, page) = await RequirePageAccessAsync(code, ct);

        var rows = await db.Queryable<LcUserScheme>()
            .Where(s => s.TenantId == tenantId && s.UserId == userId && s.PageId == page.Id)
            .OrderByDescending(s => s.IsDefault)
            .OrderBy(s => s.Sort)
            .OrderBy(s => s.Id)
            .ToListAsync(ct);

        return rows.Select(ToSchemeDto).ToList();
    }

    public async Task<UserSchemeDto> CreateSchemeAsync(
        string code,
        SaveUserSchemeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId, page) = await RequirePageAccessAsync(code, ct);

        var queryJson = NormalizeQueryJson(request);
        var entity = new LcUserScheme
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            PageId = page.Id,
            PageCode = page.Code,
            UserId = userId,
            Name = request.Name.Trim(),
            QueryJson = queryJson,
            IsDefault = request.IsDefault,
            Sort = request.Sort
        };

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            if (entity.IsDefault)
            {
                await ClearDefaultSchemeAsync(tenantId, userId, page.Id, excludeId: null, ct);
            }

            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        });

        return ToSchemeDto(entity);
    }

    public async Task<UserSchemeDto> UpdateSchemeAsync(
        string code,
        long id,
        SaveUserSchemeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId, page) = await RequirePageAccessAsync(code, ct);

        var entity = await db.Queryable<LcUserScheme>()
            .Where(s => s.Id == id && s.TenantId == tenantId && s.UserId == userId && s.PageId == page.Id)
            .FirstAsync(ct)
            ?? throw new BizException("查询方案不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        entity.Name = request.Name.Trim();
        entity.QueryJson = NormalizeQueryJson(request);
        entity.IsDefault = request.IsDefault;
        entity.Sort = request.Sort;

        await DbTransactionHelper.ExecuteAsync(db, async () =>
        {
            if (entity.IsDefault)
            {
                await ClearDefaultSchemeAsync(tenantId, userId, page.Id, excludeId: entity.Id, ct);
            }

            await db.Updateable(entity)
                .UpdateColumns(s => new
                {
                    s.Name,
                    s.QueryJson,
                    s.IsDefault,
                    s.Sort,
                    s.UpdatedAt,
                    s.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        });

        return ToSchemeDto(entity);
    }

    public async Task DeleteSchemeAsync(string code, long id, CancellationToken ct = default)
    {
        var (userId, tenantId, page) = await RequirePageAccessAsync(code, ct);

        var exists = await db.Queryable<LcUserScheme>()
            .AnyAsync(s => s.Id == id && s.TenantId == tenantId && s.UserId == userId && s.PageId == page.Id, ct);
        if (!exists)
        {
            throw new BizException("查询方案不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        await db.SoftDeleteByIdAsync<LcUserScheme>(id, userId);
    }

    public async Task<UserColumnsDto> GetColumnsAsync(string code, CancellationToken ct = default)
    {
        var (userId, tenantId, page) = await RequirePageAccessAsync(code, ct);

        var entity = await db.Queryable<LcUserColumns>()
            .Where(c => c.TenantId == tenantId && c.UserId == userId && c.PageId == page.Id)
            .FirstAsync(ct);

        if (entity is null)
        {
            return new UserColumnsDto
            {
                PageId = page.Id,
                PageCode = page.Code,
                Columns = [],
                ShowSystemFields = false,
                ShowPageSummary = null,
                ShowTotalSummary = null
            };
        }

        return ToColumnsDto(entity);
    }

    public async Task<UserColumnsDto> SaveColumnsAsync(
        string code,
        SaveUserColumnsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (userId, tenantId, page) = await RequirePageAccessAsync(code, ct);

        var columns = ResolveAndValidateColumns(request);
        var columnsJson = JsonSerializer.Serialize(columns, AdminJsonOptions.Default);

        var existing = await db.Queryable<LcUserColumns>()
            .Where(c => c.TenantId == tenantId && c.UserId == userId && c.PageId == page.Id)
            .FirstAsync(ct);

        if (existing is null)
        {
            existing = new LcUserColumns
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                PageId = page.Id,
                PageCode = page.Code,
                UserId = userId,
                ColumnsJson = columnsJson,
                ShowSystemFields = request.ShowSystemFields,
                ShowPageSummary = request.ShowPageSummary,
                ShowTotalSummary = request.ShowTotalSummary
            };
            await db.Insertable(existing).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        }
        else
        {
            existing.ColumnsJson = columnsJson;
            existing.ShowSystemFields = request.ShowSystemFields;
            existing.ShowPageSummary = request.ShowPageSummary;
            existing.ShowTotalSummary = request.ShowTotalSummary;
            await db.Updateable(existing)
                .UpdateColumns(c => new
                {
                    c.ColumnsJson,
                    c.ShowSystemFields,
                    c.ShowPageSummary,
                    c.ShowTotalSummary,
                    c.UpdatedAt,
                    c.UpdatedBy
                })
                .EnableDiffLogEvent()
                .ExecuteCommandAsync(ct);
        }

        return ToColumnsDto(existing);
    }

    private async Task<(long UserId, long TenantId, LcPage Page)> RequirePageAccessAsync(
        string code,
        CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);

        var userId = currentUser.UserId.Value;
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;

        if (!currentUser.IsSuperAdmin && !currentUser.IsTenantAdmin)
        {
            var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
            if (!perms.Contains($"lc:{code}:{PermissionActions.Select}"))
                throw new BizException("没有操作权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
        }

        if (!PageConfigValidator.IsValidCode(code))
            throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var page = await db.Queryable<LcPage>()
            .Where(p => p.Code == code && p.Status == LcPageStatus.Published && p.PublishedVersion > 0)
            .FirstAsync(ct)
            ?? throw new BizException($"低代码页面 '{code}' 不存在或尚未发布", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return (userId, tenantId, page);
    }

    private async Task ClearDefaultSchemeAsync(
        long tenantId,
        long userId,
        long pageId,
        long? excludeId,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var update = db.Updateable<LcUserScheme>()
            .SetColumns(s => new LcUserScheme
            {
                IsDefault = false,
                UpdatedAt = now,
                UpdatedBy = userId
            })
            .Where(s => s.TenantId == tenantId && s.UserId == userId && s.PageId == pageId && s.IsDefault);

        if (excludeId.HasValue)
        {
            update = update.Where(s => s.Id != excludeId.Value);
        }

        await update.ExecuteCommandAsync(ct);
    }

    private static string NormalizeQueryJson(SaveUserSchemeRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.QueryJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(request.QueryJson);
                return doc.RootElement.GetRawText();
            }
            catch (JsonException ex)
            {
                throw new BizException($"查询方案 JSON 格式无效: {ex.Message}");
            }
        }

        if (request.Query.HasValue && request.Query.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return request.Query.Value.GetRawText();
        }

        return "{}";
    }

    private static List<UserColumnItemDto> ResolveAndValidateColumns(SaveUserColumnsRequest request)
    {
        List<UserColumnItemDto> items;
        if (request.Columns is not null)
        {
            items = request.Columns;
        }
        else if (!string.IsNullOrWhiteSpace(request.ColumnsJson))
        {
            try
            {
                items = JsonSerializer.Deserialize<List<UserColumnItemDto>>(request.ColumnsJson, JsonOptions) ?? [];
            }
            catch (JsonException ex)
            {
                throw new BizException($"列配置 JSON 格式无效: {ex.Message}");
            }
        }
        else
        {
            items = [];
        }

        var result = new List<UserColumnItemDto>(items.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var colCode = item.Code?.Trim();
            if (string.IsNullOrEmpty(colCode))
                throw new BizException("列配置编码不能为空");

            if (!string.IsNullOrEmpty(item.Pin) && item.Pin is not ("left" or "right"))
                throw new BizException($"列 '{colCode}' 的固定位置只能为 left 或 right");

            if (seen.Add(colCode))
            {
                result.Add(new UserColumnItemDto
                {
                    Code = colCode,
                    Visible = item.Visible,
                    Width = item.Width,
                    Pin = string.IsNullOrEmpty(item.Pin) ? null : item.Pin
                });
            }
        }

        return result;
    }

    private static UserSchemeDto ToSchemeDto(LcUserScheme entity) => new()
    {
        Id = entity.Id,
        PageId = entity.PageId,
        PageCode = entity.PageCode,
        Name = entity.Name,
        QueryJson = entity.QueryJson,
        IsDefault = entity.IsDefault,
        Sort = entity.Sort,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt
    };

    private static UserColumnsDto ToColumnsDto(LcUserColumns entity)
    {
        List<UserColumnItemDto> columns;
        try
        {
            columns = JsonSerializer.Deserialize<List<UserColumnItemDto>>(entity.ColumnsJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            columns = [];
        }

        return new UserColumnsDto
        {
            PageId = entity.PageId,
            PageCode = entity.PageCode,
            Columns = columns,
            ShowSystemFields = entity.ShowSystemFields,
            ShowPageSummary = entity.ShowPageSummary,
            ShowTotalSummary = entity.ShowTotalSummary
        };
    }
}
