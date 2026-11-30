namespace Admin.Framework.Storage;

/// <summary>
/// 文件存储配置项。
/// </summary>
public sealed class FileStorageOptions
{
    public const string SectionName = "FileStorage";

    /// <summary>本地存储根目录（相对路径将基于当前工作目录解析），默认 <c>storage</c>。</summary>
    public string RootPath { get; set; } = "storage";

    /// <summary>单文件最大大小（MB），默认 20。</summary>
    public int MaxSizeMb { get; set; } = 20;

    /// <summary>允许上传的文件扩展名白名单（小写含点）。</summary>
    public List<string> AllowedExtensions { get; set; } =
    [
        // 图片
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp",
        // 文档
        ".pdf", ".txt", ".md", ".doc", ".docx", ".rtf",
        // 表格与演示
        ".xls", ".xlsx", ".csv", ".ppt", ".pptx",
        // 压缩包
        ".zip", ".rar", ".7z", ".tar", ".gz"
    ];
}
