using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.System.Files.Entities;

/// <summary>
/// 文件与业务记录关联实体，对应表 <c>sys_file_bind</c>。
/// </summary>
[SugarTable("sys_file_bind")]
public class SysFileBind : EntityBase
{
    [SugarColumn(ColumnName = "file_id")]
    public long FileId { get; set; }

    [SugarColumn(ColumnName = "biz_type", Length = 64)]
    public string BizType { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "biz_id")]
    public long BizId { get; set; }

    [SugarColumn(ColumnName = "field_code", Length = 64, IsNullable = true)]
    public string? FieldCode { get; set; }
}
