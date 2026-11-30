using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Files.Entities;

/// <summary>
/// 文件元数据实体，对应表 <c>sys_file</c>。
/// </summary>
[SugarTable("sys_file")]
public class SysFile : EntityBase
{
    [SugarColumn(ColumnName = "name", Length = 255)]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "ext", Length = 32)]
    public string Ext { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "size")]
    public long Size { get; set; }

    [SugarColumn(ColumnName = "sha256", Length = 64)]
    public string Sha256 { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "storage_key", Length = 500)]
    public string StorageKey { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "content_type", Length = 128)]
    public string ContentType { get; set; } = "application/octet-stream";

    [SugarColumn(ColumnName = "uploaded_by")]
    public long UploadedBy { get; set; }
}
