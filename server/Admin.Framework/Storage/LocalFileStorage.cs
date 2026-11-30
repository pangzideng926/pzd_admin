using Admin.Framework.Web;
using Microsoft.Extensions.Options;

namespace Admin.Framework.Storage;

/// <summary>
/// 基于本地磁盘的文件存储实现，强制校验路径规范化与根目录边界防止路径穿越。
/// </summary>
public sealed class LocalFileStorage : IFileStorage
{
    private readonly string _rootFullPath;
    private readonly string _rootWithSeparator;

    public LocalFileStorage(IOptions<FileStorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configuredRoot = string.IsNullOrWhiteSpace(options.Value.RootPath)
            ? "storage"
            : options.Value.RootPath.Trim();

        _rootFullPath = Path.GetFullPath(configuredRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _rootWithSeparator = _rootFullPath + Path.DirectorySeparatorChar;
    }

    public async Task SaveAsync(string storageKey, Stream content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var fullPath = ResolveSafePath(storageKey);

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (content.CanSeek && content.Position != 0)
        {
            content.Position = 0;
        }

        await using var fs = new FileStream(
            fullPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);
        await content.CopyToAsync(fs, ct);
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var fullPath = ResolveSafePath(storageKey);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("存储文件不存在", fullPath);
        }

        Stream stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string storageKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var fullPath = ResolveSafePath(storageKey);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 规范化存储键并校验解析后的绝对路径必须严格位于根目录内。
    /// </summary>
    internal string ResolveSafePath(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new BizException("非法的存储路径", 400, 400);
        }

        var normalizedKey = storageKey.Trim().Replace('\\', '/');
        if (normalizedKey.StartsWith('/')
            || Path.IsPathRooted(storageKey)
            || normalizedKey.Contains(':', StringComparison.Ordinal))
        {
            throw new BizException("非法的存储路径：不允许绝对路径", 400, 400);
        }

        var segments = normalizedKey.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
        {
            throw new BizException("非法的存储路径：不允许路径穿越", 400, 400);
        }

        var combined = Path.Combine(_rootFullPath, Path.Combine(segments));
        var fullPath = Path.GetFullPath(combined);

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(_rootWithSeparator, comparison))
        {
            throw new BizException("非法的存储路径：超出存储根目录", 400, 400);
        }

        return fullPath;
    }
}
