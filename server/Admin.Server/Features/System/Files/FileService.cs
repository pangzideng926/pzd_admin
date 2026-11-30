using System.Security.Cryptography;
using Admin.Framework.Auth;
using Admin.Framework.Persistence;
using Admin.Framework.Storage;
using Admin.Framework.Tenancy;
using Admin.Framework.Web;
using Admin.Server.Features.System.Files.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using SqlSugar;

namespace Admin.Server.Features.System.Files;

public interface IFileService
{
    Task<FileDto> UploadAsync(IFormFile? file, CancellationToken ct = default);
    Task<List<FileBindDto>> BindAsync(FileBindRequest request, CancellationToken ct = default);
    Task<List<FileDto>> GetByBizAsync(string bizType, long bizId, string? fieldCode = null, CancellationToken ct = default);
    Task<FileDownloadResult> DownloadAsync(long id, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed class FileService(
    ISqlSugarClient db,
    IFileStorage fileStorage,
    IOptions<FileStorageOptions> storageOptions,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    IPermissionProvider permissionProvider,
    IEnumerable<IFileAccessChecker> accessCheckers,
    TimeProvider? timeProvider = null) : IFileService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly IReadOnlyList<IFileAccessChecker> _accessCheckers = accessCheckers.ToArray();

    public async Task<FileDto> UploadAsync(IFormFile? file, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var tenantId = ResolveTenantId();

        if (file is null || file.Length <= 0)
        {
            throw new BizException("上传文件不能为空", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var options = storageOptions.Value;
        var maxMb = options.MaxSizeMb > 0 ? options.MaxSizeMb : 20;
        var maxBytes = maxMb * 1024L * 1024L;
        if (file.Length > maxBytes)
        {
            throw new BizException($"文件大小不能超过 {maxMb} MB", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var safeName = SanitizeFileName(file.FileName);
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        var allowed = BuildAllowedExtensionsSet(options.AllowedExtensions);
        if (string.IsNullOrEmpty(ext) || !allowed.Contains(ext))
        {
            throw new BizException($"不允许上传该文件类型 '{ext}'", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        var tempPath = Path.Combine(Path.GetTempPath(), $"admin_upload_{Guid.NewGuid():N}.tmp");
        try
        {
            long actualSize;
            string sha256Hex;

            await using (var buffer = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true))
            {
                await using var source = file.OpenReadStream();
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var chunk = new byte[81920];
                actualSize = 0;

                while (true)
                {
                    var read = await source.ReadAsync(chunk, ct);
                    if (read == 0)
                        break;

                    actualSize += read;
                    if (actualSize > maxBytes)
                    {
                        throw new BizException($"文件大小不能超过 {maxMb} MB", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
                    }

                    hasher.AppendData(chunk, 0, read);
                    await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
                }

                if (actualSize <= 0)
                {
                    throw new BizException("上传文件不能为空", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
                }

                sha256Hex = Convert.ToHexStringLower(hasher.GetHashAndReset());
                buffer.Position = 0;

                var now = _timeProvider.GetUtcNow().UtcDateTime;
                var storageKey = $"tenant/{tenantId}/{now:yyyy}/{now:MM}/{Guid.NewGuid():N}{ext}";

                await fileStorage.SaveAsync(storageKey, buffer, ct);

                var entity = new SysFile
                {
                    Id = SnowFlakeSingle.Instance.NextId(),
                    TenantId = tenantId,
                    Name = safeName,
                    Ext = ext,
                    Size = actualSize,
                    Sha256 = sha256Hex,
                    StorageKey = storageKey,
                    ContentType = string.IsNullOrWhiteSpace(file.ContentType)
                        ? "application/octet-stream"
                        : file.ContentType.Trim(),
                    UploadedBy = userId,
                    CreatedBy = userId,
                    UpdatedBy = userId,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                try
                {
                    await db.Insertable(entity).ExecuteCommandAsync(ct);
                }
                catch
                {
                    try
                    {
                        await fileStorage.DeleteAsync(storageKey, CancellationToken.None);
                    }
                    catch
                    {
                        // Ignore cleanup failure
                    }
                    throw;
                }

                return ToDto(entity);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Ignore temp cleanup race
            }
        }
    }

    public async Task<List<FileBindDto>> BindAsync(FileBindRequest request, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var tenantId = ResolveTenantId();

        var fileIds = new List<long>();
        if (request.FileId.HasValue && request.FileId.Value > 0)
            fileIds.Add(request.FileId.Value);
        if (request.FileIds is { Count: > 0 })
            fileIds.AddRange(request.FileIds.Where(id => id > 0));

        fileIds = fileIds.Distinct().ToList();
        if (fileIds.Count == 0)
        {
            throw new BizException("请至少提供一个有效的文件 ID");
        }

        var files = await db.Queryable<SysFile>()
            .Where(f => fileIds.Contains(f.Id))
            .ToListAsync(ct);

        if (files.Count != fileIds.Count)
        {
            throw new BizException("部分文件不存在或无权访问", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }

        var bizType = request.BizType.Trim();
        var fieldCode = string.IsNullOrWhiteSpace(request.FieldCode) ? null : request.FieldCode.Trim();

        if (!IsAdmin() && files.Any(f => f.UploadedBy != userId))
        {
            var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
            var canBind = perms.Contains("system:file:update")
                || perms.Contains("system:file:create")
                || perms.Contains(DerivePermissionCode(bizType, PermissionActions.Create))
                || perms.Contains(DerivePermissionCode(bizType, PermissionActions.Update));

            if (!canBind)
            {
                throw new BizException("没有绑定文件的权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }
        }

        var existingBinds = await db.Queryable<SysFileBind>()
            .Where(b => b.BizType == bizType && b.BizId == request.BizId && fileIds.Contains(b.FileId))
            .ToListAsync(ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var toInsert = new List<SysFileBind>();
        var result = new List<FileBindDto>(fileIds.Count);

        foreach (var fileId in fileIds)
        {
            var existing = existingBinds.FirstOrDefault(b =>
                b.FileId == fileId && string.Equals(b.FieldCode, fieldCode, StringComparison.Ordinal));
            if (existing is not null)
            {
                result.Add(ToBindDto(existing));
                continue;
            }

            var entity = new SysFileBind
            {
                Id = SnowFlakeSingle.Instance.NextId(),
                TenantId = tenantId,
                FileId = fileId,
                BizType = bizType,
                BizId = request.BizId,
                FieldCode = fieldCode,
                CreatedBy = userId,
                UpdatedBy = userId,
                CreatedAt = now,
                UpdatedAt = now
            };
            toInsert.Add(entity);
            result.Add(ToBindDto(entity));
        }

        if (toInsert.Count > 0)
        {
            await db.Insertable(toInsert).ExecuteCommandAsync(ct);
        }

        return result;
    }

    public async Task<List<FileDto>> GetByBizAsync(
        string bizType,
        long bizId,
        string? fieldCode = null,
        CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var tenantId = ResolveTenantId();

        if (string.IsNullOrWhiteSpace(bizType) || bizId <= 0)
        {
            throw new BizException("业务类型和业务记录 ID 不能为空");
        }

        var trimmedBizType = bizType.Trim();
        var trimmedFieldCode = string.IsNullOrWhiteSpace(fieldCode) ? null : fieldCode.Trim();

        if (!IsAdmin())
        {
            var probeBind = new SysFileBind
            {
                TenantId = tenantId,
                BizType = trimmedBizType,
                BizId = bizId,
                FieldCode = trimmedFieldCode
            };
            var hasAccess = await CanReadBindAsync(tenantId, userId, probeBind, cachedPermissions: null, ct);
            if (!hasAccess)
            {
                throw new BizException("没有查询该业务附件的权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }
        }

        var binds = await db.Queryable<SysFileBind>()
            .Where(b => b.BizType == trimmedBizType && b.BizId == bizId)
            .WhereIF(trimmedFieldCode is not null, b => b.FieldCode == trimmedFieldCode)
            .OrderBy(b => b.Id)
            .ToListAsync(ct);

        if (binds.Count == 0)
        {
            return [];
        }

        var fileIds = binds.Select(b => b.FileId).Distinct().ToList();
        var files = await db.Queryable<SysFile>()
            .Where(f => fileIds.Contains(f.Id))
            .ToListAsync(ct);

        var fileMap = files.ToDictionary(f => f.Id);
        var list = new List<FileDto>(binds.Count);
        foreach (var bind in binds)
        {
            if (fileMap.TryGetValue(bind.FileId, out var file))
            {
                list.Add(ToDto(file, bind.FieldCode));
            }
        }

        return list;
    }

    public async Task<FileDownloadResult> DownloadAsync(long id, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var tenantId = ResolveTenantId();

        var file = await db.Queryable<SysFile>()
            .Where(f => f.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("文件不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        if (!IsAdmin())
        {
            var binds = await db.Queryable<SysFileBind>()
                .Where(b => b.FileId == file.Id)
                .ToListAsync(ct);

            var allowed = false;
            if (binds.Count == 0)
            {
                if (file.UploadedBy == userId)
                {
                    allowed = true;
                }
                else
                {
                    var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
                    allowed = perms.Contains("system:file:select");
                }
            }
            else
            {
                IReadOnlySet<string>? cachedPerms = null;
                foreach (var bind in binds)
                {
                    var checker = _accessCheckers.FirstOrDefault(c => c.CanHandle(bind.BizType));
                    if (checker is not null)
                    {
                        if (await checker.HasReadAccessAsync(tenantId, userId, bind, ct))
                        {
                            allowed = true;
                            break;
                        }
                    }
                    else
                    {
                        cachedPerms ??= await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
                        var requiredCode = DerivePermissionCode(bind.BizType, PermissionActions.Select);
                        if (cachedPerms.Contains(requiredCode))
                        {
                            allowed = true;
                            break;
                        }
                    }
                }
            }

            if (!allowed)
            {
                throw new BizException("没有文件下载权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }
        }

        try
        {
            var stream = await fileStorage.OpenReadAsync(file.StorageKey, ct);
            return new FileDownloadResult
            {
                Content = stream,
                ContentType = string.IsNullOrWhiteSpace(file.ContentType)
                    ? "application/octet-stream"
                    : file.ContentType,
                FileName = file.Name
            };
        }
        catch (FileNotFoundException)
        {
            throw new BizException("存储文件不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);
        }
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var userId = RequireUserId();
        var tenantId = ResolveTenantId();

        var file = await db.Queryable<SysFile>()
            .Where(f => f.Id == id)
            .FirstAsync(ct)
            ?? throw new BizException("文件不存在", StatusCodes.Status404NotFound, StatusCodes.Status404NotFound);

        var binds = await db.Queryable<SysFileBind>()
            .Where(b => b.FileId == file.Id)
            .ToListAsync(ct);

        if (!IsAdmin())
        {
            var perms = await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
            var canDelete = perms.Contains("system:file:delete")
                || (binds.Count == 0 && file.UploadedBy == userId)
                || binds.Any(b => perms.Contains(DerivePermissionCode(b.BizType, PermissionActions.Delete))
                                  || perms.Contains(DerivePermissionCode(b.BizType, PermissionActions.Update)));

            if (!canDelete)
            {
                throw new BizException("没有删除文件的权限", StatusCodes.Status403Forbidden, StatusCodes.Status403Forbidden);
            }
        }

        await db.SoftDeleteByIdAsync<SysFile>(file.Id, userId);
        if (binds.Count > 0)
        {
            await db.SoftDeleteAsync<SysFileBind>(b => b.FileId == file.Id, userId);
        }

        await fileStorage.DeleteAsync(file.StorageKey, ct);
    }

    private async Task<bool> CanReadBindAsync(
        long tenantId,
        long userId,
        SysFileBind bind,
        IReadOnlySet<string>? cachedPermissions,
        CancellationToken ct)
    {
        var checker = _accessCheckers.FirstOrDefault(c => c.CanHandle(bind.BizType));
        if (checker is not null)
        {
            return await checker.HasReadAccessAsync(tenantId, userId, bind, ct);
        }

        cachedPermissions ??= await permissionProvider.GetPermissionsAsync(userId, tenantId, ct);
        return cachedPermissions.Contains(DerivePermissionCode(bind.BizType, PermissionActions.Select));
    }

    private static string DerivePermissionCode(string bizType, string action)
    {
        var trimmed = bizType.Trim();
        var suffix = $":{action}";
        return trimmed.EndsWith(suffix, StringComparison.Ordinal)
            ? trimmed
            : $"{trimmed}{suffix}";
    }

    private static string SanitizeFileName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName) || rawName.IndexOf('\0') >= 0)
        {
            throw new BizException("文件名无效", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        // 同时处理 Windows 反斜杠与 Unix 正斜杠，只保留最后一段文件名
        var normalized = rawName.Trim().Replace('\\', '/');
        var fileName = Path.GetFileName(normalized).Trim();
        if (string.IsNullOrWhiteSpace(fileName) || fileName is "." or "..")
        {
            throw new BizException("文件名无效", StatusCodes.Status400BadRequest, StatusCodes.Status400BadRequest);
        }

        return fileName.Length > 255 ? fileName[..255] : fileName;
    }

    private static HashSet<string> BuildAllowedExtensionsSet(IEnumerable<string>? extensions)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (extensions is null)
            return set;

        foreach (var ext in extensions)
        {
            if (string.IsNullOrWhiteSpace(ext))
                continue;
            var trimmed = ext.Trim();
            set.Add(trimmed.StartsWith('.') ? trimmed.ToLowerInvariant() : "." + trimmed.ToLowerInvariant());
        }

        return set;
    }

    private long RequireUserId()
    {
        if (!currentUser.IsAuthenticated || !currentUser.UserId.HasValue)
        {
            throw new BizException("未登录或登录已过期", StatusCodes.Status401Unauthorized, StatusCodes.Status401Unauthorized);
        }

        return currentUser.UserId.Value;
    }

    private long ResolveTenantId()
        => currentTenant.TenantId ?? currentUser.TenantId ?? 0;

    private bool IsAdmin()
        => currentUser.IsSuperAdmin || currentUser.IsTenantAdmin;

    private static FileDto ToDto(SysFile entity, string? fieldCode = null) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Ext = entity.Ext,
        Size = entity.Size,
        Sha256 = entity.Sha256,
        StorageKey = entity.StorageKey,
        ContentType = entity.ContentType,
        UploadedBy = entity.UploadedBy,
        CreatedAt = entity.CreatedAt,
        FieldCode = fieldCode
    };

    private static FileBindDto ToBindDto(SysFileBind entity) => new()
    {
        Id = entity.Id,
        FileId = entity.FileId,
        BizType = entity.BizType,
        BizId = entity.BizId,
        FieldCode = entity.FieldCode
    };
}
