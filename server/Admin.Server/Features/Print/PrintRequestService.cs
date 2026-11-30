using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Print.Entities;
using Admin.Server.Features.System.Users.Entities;
using Microsoft.Data.Sqlite;
using SqlSugar;

namespace Admin.Server.Features.Print;

public interface IPrintRequestService
{
    Task<PrintRequestDto> SubmitAsync(PrintRequestSubmitRequest request, CancellationToken ct = default);
    Task<PrintRequestDto> UpdateStatusAsync(long id, PrintRequestStatusUpdateRequest request, CancellationToken ct = default);
    Task<PagedResult<PrintRequestDto>> GetPageAsync(PrintRequestPageQuery query, CancellationToken ct = default);
    Task<List<PrintSummaryItemDto>> GetSummaryAsync(string? bizType, IReadOnlyList<string> bizIds, CancellationToken ct = default);
}

public sealed class PrintRequestService(
    ISqlSugarClient db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant) : IPrintRequestService
{
    public async Task<PrintRequestDto> SubmitAsync(PrintRequestSubmitRequest request, CancellationToken ct = default)
    {
        var requestId = request.RequestId.Trim();
        var templateCode = request.TemplateCode.Trim();
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;

        // 1. 幂等校验：命中同租户 + RequestId 时直接返回首次记录
        var existing = await FindByRequestIdAsync(tenantId, requestId, ct);
        if (existing is not null)
        {
            return await ToSingleDtoAsync(existing, duplicated: true, ct);
        }

        // 2. 校验模板存在且已启用
        var template = await db.Queryable<PrintTemplate>()
            .Where(x => x.Code == templateCode)
            .FirstAsync(ct)
            ?? throw new BizException($"打印模板 '{templateCode}' 不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (template.Status != PrintTemplateStatus.Enabled)
        {
            throw new BizException(
                $"打印模板 '{templateCode}' 已禁用",
                StatusCodes.Status422UnprocessableEntity,
                StatusCodes.Status422UnprocessableEntity);
        }

        // 3. 若传入 Records 且非空，逐条核验必填字段；缺失则阻断写入并抛出 422
        if (request.Records is { Count: > 0 })
        {
            var requiredFields = PrintRequiredFieldHelper.MergeEffective(
                template.RequiredFieldsJson,
                template.FieldsJson);
            var missingFields = PrintRequiredFieldHelper.FindMissingFields(requiredFields, request.Records);
            if (missingFields.Count > 0)
            {
                throw new BizException(
                    $"打印数据缺少必填字段：{string.Join("、", missingFields)}",
                    StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status422UnprocessableEntity,
                    new { missingFields });
            }
        }

        var normalizedBizIds = NormalizeBizIds(request.BizIds);
        var entity = new PrintRequest
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            RequestId = requestId,
            TemplateCode = template.Code,
            BizType = request.BizType?.Trim() ?? string.Empty,
            BizIdsJson = JsonSerializer.Serialize(normalizedBizIds, AdminJsonOptions.Default),
            Copies = request.Copies,
            Terminal = PrintTerminals.Normalize(request.Terminal),
            Printer = string.IsNullOrWhiteSpace(request.Printer) ? null : request.Printer.Trim(),
            IsReprint = request.IsReprint,
            Status = PrintRequestStatuses.Submitted,
            ErrorMessage = null,
            SubmittedBy = currentUser.UserId ?? 0,
            SubmittedAt = DateTime.UtcNow,
            TraceId = TraceContext.CurrentTraceId
        };

        try
        {
            await db.Insertable(entity).EnableDiffLogEvent().ExecuteCommandAsync(ct);
        }
        catch (Exception ex) when (IsUniqueConstraintViolation(ex))
        {
            var concurrent = await FindByRequestIdAsync(tenantId, requestId, ct);
            if (concurrent is not null)
            {
                return await ToSingleDtoAsync(concurrent, duplicated: true, ct);
            }

            throw;
        }

        return await ToSingleDtoAsync(entity, duplicated: false, template.Name, template.TemplateType, ct);
    }

    public async Task<PrintRequestDto> UpdateStatusAsync(
        long id,
        PrintRequestStatusUpdateRequest request,
        CancellationToken ct = default)
    {
        var entity = await db.Queryable<PrintRequest>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("打印请求记录不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var nextStatus = PrintRequestStatuses.NormalizeUpdateStatus(request.Status);
        entity.Status = nextStatus;
        entity.ErrorMessage = nextStatus == PrintRequestStatuses.Printed
            ? null
            : (string.IsNullOrWhiteSpace(request.ErrorMessage) ? null : request.ErrorMessage.Trim());

        await db.Updateable(entity)
            .UpdateColumns(x => new
            {
                x.Status,
                x.ErrorMessage,
                x.UpdatedAt,
                x.UpdatedBy
            })
            .EnableDiffLogEvent()
            .ExecuteCommandAsync(ct);

        return await ToSingleDtoAsync(entity, duplicated: false, ct);
    }

    public async Task<PagedResult<PrintRequestDto>> GetPageAsync(
        PrintRequestPageQuery query,
        CancellationToken ct = default)
    {
        var keyword = query.Keyword?.Trim();
        var templateCode = query.TemplateCode?.Trim();
        var bizType = query.BizType?.Trim();
        var bizId = query.BizId?.Trim();
        var bizIdJsonToken = string.IsNullOrEmpty(bizId)
            ? null
            : JsonSerializer.Serialize(bizId, AdminJsonOptions.Default);

        var hasStatus = !string.IsNullOrWhiteSpace(query.Status);
        var normalizedStatus = hasStatus
            ? (PrintRequestStatuses.TryNormalize(query.Status) ?? query.Status!.Trim())
            : null;

        var sugarQuery = db.Queryable<PrintRequest>()
            .WhereIF(!string.IsNullOrEmpty(keyword), x =>
                x.RequestId.Contains(keyword!)
                || x.TemplateCode.Contains(keyword!)
                || x.BizType.Contains(keyword!)
                || x.BizIdsJson.Contains(keyword!)
                || (x.Printer != null && x.Printer.Contains(keyword!))
                || (x.TraceId != null && x.TraceId.Contains(keyword!)))
            .WhereIF(!string.IsNullOrEmpty(templateCode), x => x.TemplateCode == templateCode!)
            .WhereIF(!string.IsNullOrEmpty(bizType), x => x.BizType == bizType!)
            .WhereIF(!string.IsNullOrEmpty(bizIdJsonToken), x => x.BizIdsJson.Contains(bizIdJsonToken!))
            .WhereIF(query.SubmittedBy.HasValue, x => x.SubmittedBy == query.SubmittedBy!.Value)
            .WhereIF(query.IsReprint.HasValue, x => x.IsReprint == query.IsReprint!.Value)
            .WhereIF(hasStatus, x => x.Status == normalizedStatus!)
            .WhereIF(query.StartTime.HasValue, x => x.SubmittedAt >= query.StartTime!.Value)
            .WhereIF(query.EndTime.HasValue, x => x.SubmittedAt <= query.EndTime!.Value)
            .OrderByDescending(x => x.SubmittedAt)
            .OrderByDescending(x => x.Id);

        RefAsync<int> total = 0;
        var items = await sugarQuery.ToPageListAsync(query.Page, query.PageSize, total, ct);
        var dtos = await ToDtosAsync(items, ct);

        return new PagedResult<PrintRequestDto>
        {
            Items = dtos,
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<List<PrintSummaryItemDto>> GetSummaryAsync(
        string? bizType,
        IReadOnlyList<string> bizIds,
        CancellationToken ct = default)
    {
        var normalizedIds = NormalizeSummaryBizIds(bizIds);
        if (normalizedIds.Count == 0)
        {
            return [];
        }

        var trimmedBizType = bizType?.Trim();
        var targetSet = normalizedIds.ToHashSet(StringComparer.Ordinal);

        var rows = await db.Queryable<PrintRequest>()
            .Where(x => x.Status != PrintRequestStatuses.Failed)
            .WhereIF(!string.IsNullOrEmpty(trimmedBizType), x => x.BizType == trimmedBizType!)
            .Select(x => new { x.BizIdsJson, x.SubmittedAt })
            .ToListAsync(ct);

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lastPrintedAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var ids = DeserializeBizIds(row.BizIdsJson);
            if (ids.Count == 0)
                continue;

            var matchedInRow = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                if (targetSet.Contains(id) && matchedInRow.Add(id))
                {
                    counts[id] = counts.TryGetValue(id, out var current) ? current + 1 : 1;
                    if (!lastPrintedAt.TryGetValue(id, out var existingMax) || row.SubmittedAt > existingMax)
                    {
                        lastPrintedAt[id] = row.SubmittedAt;
                    }
                }
            }
        }

        return normalizedIds
            .Select(id => new PrintSummaryItemDto
            {
                BizId = id,
                PrintCount = counts.TryGetValue(id, out var count) ? count : 0,
                LastPrintedAt = lastPrintedAt.TryGetValue(id, out var lastAt) ? lastAt : null
            })
            .ToList();
    }

    private Task<PrintRequest?> FindByRequestIdAsync(long tenantId, string requestId, CancellationToken ct)
        => db.Queryable<PrintRequest>()
            .Where(x => x.TenantId == tenantId && x.RequestId == requestId)
            .FirstAsync(ct)!;

    private async Task<PrintRequestDto> ToSingleDtoAsync(
        PrintRequest entity,
        bool duplicated,
        CancellationToken ct)
    {
        var dtos = await ToDtosAsync([entity], ct, duplicated: duplicated);
        return dtos[0];
    }

    private async Task<PrintRequestDto> ToSingleDtoAsync(
        PrintRequest entity,
        bool duplicated,
        string templateName,
        string templateType,
        CancellationToken ct)
    {
        var userNames = await LoadUserNamesAsync([entity.SubmittedBy], ct);
        return MapDto(entity, userNames, new Dictionary<string, (string Name, string TemplateType)>(StringComparer.Ordinal)
        {
            [entity.TemplateCode] = (templateName, templateType)
        }, duplicated);
    }

    private async Task<List<PrintRequestDto>> ToDtosAsync(
        IReadOnlyCollection<PrintRequest> items,
        CancellationToken ct,
        bool duplicated = false)
    {
        if (items.Count == 0)
            return [];

        var userIds = items.Select(x => x.SubmittedBy).Where(id => id > 0).Distinct().ToList();
        var templateCodes = items.Select(x => x.TemplateCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();

        var userNames = await LoadUserNamesAsync(userIds, ct);
        var templateMeta = await LoadTemplateMetaAsync(templateCodes, ct);

        return items.Select(x => MapDto(x, userNames, templateMeta, duplicated)).ToList();
    }

    private async Task<Dictionary<long, string>> LoadUserNamesAsync(
        IReadOnlyCollection<long> userIds,
        CancellationToken ct)
    {
        var validIds = userIds.Where(id => id > 0).Distinct().ToList();
        if (validIds.Count == 0)
            return [];

        using (db.WithoutDataScopeFilter())
        {
            var users = await db.Queryable<SysUser>()
                .Where(u => validIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Account })
                .ToListAsync(ct);

            return users.ToDictionary(
                u => u.Id,
                u => string.IsNullOrWhiteSpace(u.Name) ? u.Account : u.Name);
        }
    }

    private async Task<Dictionary<string, (string Name, string TemplateType)>> LoadTemplateMetaAsync(
        IReadOnlyCollection<string> templateCodes,
        CancellationToken ct)
    {
        if (templateCodes.Count == 0)
            return [];

        var templates = await db.Queryable<PrintTemplate>()
            .Where(t => templateCodes.Contains(t.Code))
            .Select(t => new { t.Code, t.Name, t.TemplateType })
            .ToListAsync(ct);

        var dict = new Dictionary<string, (string Name, string TemplateType)>(StringComparer.Ordinal);
        foreach (var tpl in templates)
        {
            dict.TryAdd(tpl.Code, (
                tpl.Name,
                string.IsNullOrWhiteSpace(tpl.TemplateType) ? PrintTemplateTypes.Document : tpl.TemplateType));
        }
        return dict;
    }

    private static PrintRequestDto MapDto(
        PrintRequest entity,
        IReadOnlyDictionary<long, string> userNames,
        IReadOnlyDictionary<string, (string Name, string TemplateType)> templateMeta,
        bool duplicated)
    {
        userNames.TryGetValue(entity.SubmittedBy, out var submittedByName);
        var hasMeta = templateMeta.TryGetValue(entity.TemplateCode, out var meta);

        return new PrintRequestDto
        {
            Id = entity.Id,
            RequestId = entity.RequestId,
            TemplateCode = entity.TemplateCode,
            TemplateName = hasMeta ? meta.Name : null,
            TemplateType = hasMeta ? meta.TemplateType : PrintTemplateTypes.Document,
            BizType = entity.BizType,
            BizIds = DeserializeBizIds(entity.BizIdsJson),
            Copies = entity.Copies,
            Terminal = entity.Terminal,
            Printer = entity.Printer,
            IsReprint = entity.IsReprint,
            Status = entity.Status,
            ErrorMessage = entity.ErrorMessage,
            SubmittedBy = entity.SubmittedBy,
            SubmittedByName = submittedByName,
            SubmittedAt = entity.SubmittedAt,
            TraceId = entity.TraceId,
            Duplicated = duplicated
        };
    }

    private static List<string> NormalizeBizIds(IEnumerable<string>? bizIds)
    {
        if (bizIds is null)
            return [];

        return bizIds
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .ToList();
    }

    private static List<string> NormalizeSummaryBizIds(IEnumerable<string>? rawBizIds)
    {
        if (rawBizIds is null)
            return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var entry in rawBizIds)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            foreach (var part in entry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!string.IsNullOrWhiteSpace(part) && seen.Add(part))
                {
                    result.Add(part);
                }
            }
        }

        return result;
    }

    private static List<string> DeserializeBizIds(string? bizIdsJson)
    {
        if (string.IsNullOrWhiteSpace(bizIdsJson))
            return [];

        try
        {
            var items = JsonSerializer.Deserialize<List<string>>(bizIdsJson, AdminJsonOptions.Default);
            return items is null
                ? []
                : items.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool IsUniqueConstraintViolation(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SqliteException sqliteEx && sqliteEx.SqliteErrorCode == 19)
            {
                return true;
            }

            if (current.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
                || current.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
