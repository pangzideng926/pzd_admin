namespace Admin.Framework.Storage;

/// <summary>
/// 统一文件存储抽象，支持按 <c>storageKey</c> 保存、读取流与删除文件。
/// </summary>
public interface IFileStorage
{
    /// <summary>保存文件流到指定存储键。</summary>
    Task SaveAsync(string storageKey, Stream content, CancellationToken ct = default);

    /// <summary>打开只读文件流。</summary>
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default);

    /// <summary>删除指定存储键对应的文件（不存在时静默忽略）。</summary>
    Task DeleteAsync(string storageKey, CancellationToken ct = default);
}
