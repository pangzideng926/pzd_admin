using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Outbox.Entities;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.System.Outbox;

public interface IOutboxService
{
    Task<long> EnqueueAsync(string type, object payload, string? bizKey = null, CancellationToken ct = default);
    Task<PagedResult<OutboxDto>> GetPageAsync(OutboxQuery query, CancellationToken ct = default);
    Task<OutboxDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<OutboxDto> RetryAsync(long id, CancellationToken ct = default);
}

public sealed class OutboxService(
    ISqlSugarClient db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    OutboxDispatcherService dispatcher,
    TimeProvider timeProvider) : IOutboxService
{
    public async Task<long> EnqueueAsync(string type, object payload, string? bizKey = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(payload);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        var payloadJson = JsonSerializer.Serialize(payload, AdminJsonOptions.Default);

        var entity = new SysOutbox
        {
            Id = SnowFlakeSingle.Instance.NextId(),
            TenantId = tenantId,
            Type = type.Trim(),
            PayloadJson = payloadJson,
            Status = OutboxStatus.Pending,
            Attempts = 0,
            NextRetryAt = null,
            TraceId = TraceContext.CurrentTraceId,
            BizKey = string.IsNullOrWhiteSpace(bizKey) ? null : bizKey.Trim(),
            CreatedBy = currentUser.UserId ?? 0,
            UpdatedBy = currentUser.UserId ?? 0,
            CreatedAt = now,
            UpdatedAt = now
        };

        // 复用调用方当前 ISqlSugarClient 连接与事务，不额外开启事务
        await db.Insertable(entity).ExecuteCommandAsync(ct);
        return entity.Id;
    }

    public async Task<PagedResult<OutboxDto>> GetPageAsync(OutboxQuery query, CancellationToken ct = default)
    {
        var status = query.Status?.Trim();
        var type = query.Type?.Trim();
        var traceId = query.TraceId?.Trim();
        var bizKey = query.BizKey?.Trim();
        var kw = query.Keyword?.Trim();
        var start = NormalizeUtc(query.StartTime);
        var end = NormalizeUtc(query.EndTime);

        var q = db.Queryable<SysOutbox>()
            .WhereIF(!string.IsNullOrEmpty(status), x => x.Status == status!)
            .WhereIF(!string.IsNullOrEmpty(type), x => x.Type.Contains(type!))
            .WhereIF(!string.IsNullOrEmpty(traceId), x => x.TraceId != null && x.TraceId.Contains(traceId!))
            .WhereIF(!string.IsNullOrEmpty(bizKey), x => x.BizKey != null && x.BizKey.Contains(bizKey!))
            .WhereIF(!string.IsNullOrEmpty(kw), x =>
                x.Type.Contains(kw!)
                || (x.BizKey != null && x.BizKey.Contains(kw!))
                || (x.TraceId != null && x.TraceId.Contains(kw!))
                || (x.Error != null && x.Error.Contains(kw!)))
            .WhereIF(start.HasValue, x => x.CreatedAt >= start!.Value)
            .WhereIF(end.HasValue, x => x.CreatedAt <= end!.Value);

        RefAsync<int> total = 0;
        var rows = await q
            .OrderByDescending(x => x.CreatedAt)
            .OrderByDescending(x => x.Id)
            .ToPageListAsync(query.Page, query.PageSize, total, ct);

        return new PagedResult<OutboxDto>
        {
            Items = rows.Select(MapDto).ToArray(),
            Total = total.Value,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<OutboxDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysOutbox>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("后台消息不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return MapDto(entity);
    }

    public async Task<OutboxDto> RetryAsync(long id, CancellationToken ct = default)
    {
        var entity = await db.Queryable<SysOutbox>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("后台消息不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (string.Equals(entity.Status, OutboxStatus.Processed, StringComparison.Ordinal))
            throw new BizException("已处理成功的消息不能重复重试");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await db.Updateable<SysOutbox>()
            .SetColumns(x => new SysOutbox
            {
                Status = OutboxStatus.Pending,
                Attempts = 0,
                NextRetryAt = null,
                Error = null,
                UpdatedAt = now
            })
            .Where(x => x.Id == id && x.Status != OutboxStatus.Processed && !x.IsDeleted)
            .ExecuteCommandAsync(ct);

        await dispatcher.DispatchMessageAsync(id, ct);

        var updated = await db.Queryable<SysOutbox>()
            .Where(x => x.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("后台消息不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        return MapDto(updated);
    }

    private static DateTime? NormalizeUtc(DateTime? dt)
    {
        if (!dt.HasValue)
            return null;

        return dt.Value.Kind switch
        {
            DateTimeKind.Utc => dt.Value,
            DateTimeKind.Local => dt.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt.Value, DateTimeKind.Utc)
        };
    }

    private static OutboxDto MapDto(SysOutbox x)
        => new(
            x.Id,
            x.TenantId,
            x.Type,
            x.PayloadJson,
            x.Status,
            x.Attempts,
            x.NextRetryAt,
            x.Error,
            x.TraceId,
            x.ProcessedAt,
            x.BizKey,
            x.CreatedAt,
            x.UpdatedAt);
}
