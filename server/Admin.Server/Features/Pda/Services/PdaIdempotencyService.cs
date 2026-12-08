using System.Text.Json;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.Barcode.Dtos;
using Admin.Server.Features.Documents.Abstractions;
using Admin.Server.Features.LowCode.Entities;
using Admin.Server.Features.Pda.Dtos;
using Microsoft.AspNetCore.Http;
using SqlSugar;

namespace Admin.Server.Features.Pda.Services;

/// <summary>
/// PDA 强制幂等与超时只读状态查询服务（Spec §13）：
/// 1) 强制校验 <c>Idempotency-Key</c>（兼容 <c>X-Idempotency-Key</c>）请求头；
/// 2) 基于 <c>lc_command_request</c>（<c>CommandType</c> 带 <c>pda:</c> 前缀，24h TTL）+ <see cref="IDbLockManager.ExecuteImmediateAsync"/> 实现严格幂等重放；
/// 3) 提供零副作用只读状态查询 <see cref="GetRequestStatusAsync"/>。
/// </summary>
public sealed class PdaIdempotencyService(
    ISqlSugarClient db,
    IDbLockManager dbLockManager,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider? timeProvider = null)
{
    public const string IdempotencyHeader = "Idempotency-Key";
    public const string LegacyIdempotencyHeader = "X-Idempotency-Key";
    public const string ReplayedHeader = "X-Idempotent-Replayed";
    public const string CommandTypePrefix = "pda:";

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public string RequireIdempotencyKey(HttpRequest? request)
    {
        var key = request?.Headers[IdempotencyHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(key))
        {
            key = request?.Headers[LegacyIdempotencyHeader].FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new BizException("PDA 提交必须携带 Idempotency-Key 请求头", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var trimmed = key.Trim();
        if (trimmed.Length > 128)
        {
            throw new BizException("Idempotency-Key 长度不能超过 128 个字符", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        return trimmed;
    }

    public Task<PdaCommandResponseDto<T>> ExecuteIdempotentAsync<T>(
        string pageCode,
        string commandName,
        string idempotencyKey,
        string? bizDedupKey,
        Func<Task<T>> action,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return ExecuteIdempotentAsync(
            pageCode,
            commandName,
            idempotencyKey,
            bizDedupKey,
            async () => (await action(), (IReadOnlyList<BcBarcodeDto>?)null, (string?)null),
            response,
            ct);
    }

    public Task<PdaCommandResponseDto<T>> ExecuteIdempotentAsync<T>(
        string pageCode,
        string commandName,
        string idempotencyKey,
        string? bizDedupKey,
        Func<Task<(T Data, IReadOnlyList<BcBarcodeDto>? GeneratedBarcodes)>> action,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return ExecuteIdempotentAsync(
            pageCode,
            commandName,
            idempotencyKey,
            bizDedupKey,
            async () =>
            {
                var (data, generatedBarcodes) = await action();
                return (data, generatedBarcodes, (string?)null);
            },
            response,
            ct);
    }

    public async Task<PdaCommandResponseDto<T>> ExecuteIdempotentAsync<T>(
        string pageCode,
        string commandName,
        string idempotencyKey,
        string? bizDedupKey,
        Func<Task<(T Data, IReadOnlyList<BcBarcodeDto>? GeneratedBarcodes, string? Message)>> action,
        HttpResponse? response = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        var (tenantId, userId) = RequireActor();
        var key = NormalizeKey(idempotencyKey);
        var cmdType = NormalizeCommandType(commandName);
        var dedup = string.IsNullOrWhiteSpace(bizDedupKey) ? null : bizDedupKey.Trim();

        var preReplay = await TryReplayAsync<T>(tenantId, userId, pageCode, cmdType, key, dedup, ct);
        if (preReplay is not null)
        {
            MarkReplayedHeader(response);
            return preReplay;
        }

        return await dbLockManager.ExecuteImmediateAsync(db, async () =>
        {
            var lockedReplay = await TryReplayAsync<T>(tenantId, userId, pageCode, cmdType, key, dedup, ct);
            if (lockedReplay is not null)
            {
                MarkReplayedHeader(response);
                return lockedReplay;
            }

            var (data, generatedBarcodes, message) = await action();
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var (docNo, diffDocId, diffDocNo) = ResolveDocMetadata(data);
            var related = data as DocumentCommandResult;

            var snapshot = new PdaCommandResponseDto<T>
            {
                Duplicated = false,
                IdempotencyKey = key,
                CommandType = cmdType,
                ExecutedAt = now,
                DocNo = docNo,
                DiffDocId = diffDocId,
                DiffDocNo = diffDocNo,
                RelatedDocType = related?.RelatedDocType,
                RelatedDocNo = related?.RelatedDocNo,
                Message = message,
                Data = data,
                GeneratedBarcodes = generatedBarcodes ?? []
            };

            if (db.DbMaintenance.IsAnyTable("lc_command_request", false))
            {
                await db.Deleteable<LcCommandRequest>()
                    .Where(r => r.TenantId == tenantId && r.UserId == userId && r.IdempotencyKey == key && r.ExpireAt <= now)
                    .ExecuteCommandAsync(ct);

                await db.Insertable(new LcCommandRequest
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    CreatedBy = userId,
                    CreatedAt = now,
                    UpdatedBy = userId,
                    UpdatedAt = now,
                    IsDeleted = false,
                    IdempotencyKey = key,
                    UserId = userId,
                    PageCode = pageCode.Trim(),
                    CommandType = cmdType,
                    BizDedupKey = dedup,
                    ResultJson = JsonSerializer.Serialize(snapshot, AdminJsonOptions.Default),
                    HttpStatusCode = StatusCodes.Status200OK,
                    ExpireAt = now.AddHours(24)
                }).ExecuteCommandAsync(ct);
            }

            return snapshot;
        }, ct);
    }

    public async Task<PdaRequestStatusDto> GetRequestStatusAsync(string key, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new BizException("Idempotency-Key 不能为空", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var (tenantId, userId) = RequireActor();
        var trimmedKey = key.Trim();

        if (!db.DbMaintenance.IsAnyTable("lc_command_request", false))
        {
            return BuildNotFound(trimmedKey);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var existing = await db.Queryable<LcCommandRequest>()
            .Where(r => r.TenantId == tenantId
                     && r.UserId == userId
                     && r.IdempotencyKey == trimmedKey
                     && r.ExpireAt > now)
            .OrderByDescending(r => r.Id)
            .FirstAsync(ct);

        if (existing is null)
        {
            return BuildNotFound(trimmedKey);
        }

        JsonElement? parsedResult = null;
        if (!string.IsNullOrWhiteSpace(existing.ResultJson))
        {
            try
            {
                parsedResult = JsonSerializer.Deserialize<JsonElement>(existing.ResultJson, AdminJsonOptions.Default);
            }
            catch (JsonException)
            {
                parsedResult = null;
            }
        }

        return new PdaRequestStatusDto
        {
            Found = true,
            Status = "completed",
            IdempotencyKey = existing.IdempotencyKey,
            CommandType = existing.CommandType,
            PageCode = existing.PageCode,
            HttpStatusCode = existing.HttpStatusCode,
            ExecutedAt = existing.CreatedAt,
            Result = parsedResult
        };
    }

    private async Task<PdaCommandResponseDto<T>?> TryReplayAsync<T>(
        long tenantId,
        long userId,
        string pageCode,
        string cmdType,
        string key,
        string? dedup,
        CancellationToken ct)
    {
        if (!db.DbMaintenance.IsAnyTable("lc_command_request", false))
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var existing = await db.Queryable<LcCommandRequest>()
            .Where(r => r.TenantId == tenantId
                     && r.UserId == userId
                     && r.IdempotencyKey == key
                     && r.ExpireAt > now)
            .OrderByDescending(r => r.Id)
            .FirstAsync(ct);

        if (existing is null && !string.IsNullOrEmpty(dedup))
        {
            existing = await db.Queryable<LcCommandRequest>()
                .Where(r => r.TenantId == tenantId
                         && r.PageCode == pageCode
                         && r.CommandType == cmdType
                         && r.BizDedupKey == dedup
                         && r.ExpireAt > now)
                .OrderByDescending(r => r.Id)
                .FirstAsync(ct);
        }

        if (existing is null || string.IsNullOrWhiteSpace(existing.ResultJson))
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<PdaCommandResponseDto<T>>(existing.ResultJson, AdminJsonOptions.Default);
            if (stored is null)
            {
                return null;
            }

            var (fallbackDocNo, fallbackDiffId, fallbackDiffNo) = ResolveDocMetadata(stored.Data);
            return new PdaCommandResponseDto<T>
            {
                Duplicated = true,
                IdempotencyKey = existing.IdempotencyKey,
                CommandType = existing.CommandType,
                ExecutedAt = existing.CreatedAt,
                DocNo = !string.IsNullOrWhiteSpace(stored.DocNo) ? stored.DocNo : fallbackDocNo,
                DiffDocId = stored.DiffDocId ?? fallbackDiffId,
                DiffDocNo = !string.IsNullOrWhiteSpace(stored.DiffDocNo) ? stored.DiffDocNo : fallbackDiffNo,
                RelatedDocType = stored.RelatedDocType,
                RelatedDocNo = stored.RelatedDocNo,
                Message = stored.Message,
                Data = stored.Data,
                GeneratedBarcodes = stored.GeneratedBarcodes ?? []
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private (long TenantId, long UserId) RequireActor()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        }

        var tenantId = currentTenant.TenantId ?? currentUser.TenantId ?? 0;
        return (tenantId, currentUser.UserId.Value);
    }

    private static string NormalizeKey(string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw new BizException("PDA 提交必须携带 Idempotency-Key 请求头", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }
        return idempotencyKey.Trim();
    }

    private static string NormalizeCommandType(string commandName)
    {
        var trimmed = (commandName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return $"{CommandTypePrefix}command";
        }
        return trimmed.StartsWith(CommandTypePrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed.ToLowerInvariant()
            : $"{CommandTypePrefix}{trimmed.ToLowerInvariant()}";
    }

    private static void MarkReplayedHeader(HttpResponse? response)
    {
        if (response is not null)
        {
            response.Headers[ReplayedHeader] = "true";
        }
    }

    private static PdaRequestStatusDto BuildNotFound(string key)
        => new()
        {
            Found = false,
            Status = "not_found",
            IdempotencyKey = key,
            Message = "服务端未收到该笔提交记录，确认后可重新作业"
        };

    private static (string? DocNo, long? DiffDocId, string? DiffDocNo) ResolveDocMetadata<T>(T data)
    {
        if (data is DocumentCommandResult docCmd)
        {
            var mainDocNo = !string.IsNullOrWhiteSpace(docCmd.Document?.DocNo) ? docCmd.Document.DocNo : null;
            if (docCmd.Data is PdaStocktakeCountResultDto stkRes)
            {
                var docNo = !string.IsNullOrWhiteSpace(stkRes.DiffDocNo) ? stkRes.DiffDocNo : mainDocNo;
                return (docNo, stkRes.DiffDocId, stkRes.DiffDocNo);
            }
            return (mainDocNo, null, null);
        }

        return (null, null, null);
    }
}
