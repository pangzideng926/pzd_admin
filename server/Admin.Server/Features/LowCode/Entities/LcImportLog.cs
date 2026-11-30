using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码通用导入执行记录实体，对应表 <c>lc_import_log</c>（按租户与页面隔离）。
/// </summary>
[SugarTable("lc_import_log")]
public class LcImportLog : EntityBase
{
    /// <summary>所属低代码页面 ID。</summary>
    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    /// <summary>所属低代码页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>上传文件名。</summary>
    [SugarColumn(ColumnName = "file_name", Length = 256)]
    public string FileName { get; set; } = string.Empty;

    /// <summary>使用的映射方案名称（可选）。</summary>
    [SugarColumn(ColumnName = "mapping_name", Length = 100, IsNullable = true)]
    public string? MappingName { get; set; }

    /// <summary>导入事务模式：partial | rollback。</summary>
    [SugarColumn(ColumnName = "mode", Length = 32)]
    public string Mode { get; set; } = "partial";

    /// <summary>数据总行数（不含表头及全空行）。</summary>
    [SugarColumn(ColumnName = "total_rows")]
    public int TotalRows { get; set; }

    /// <summary>成功导入行数。</summary>
    [SugarColumn(ColumnName = "success_rows")]
    public int SuccessRows { get; set; }

    /// <summary>失败行数。</summary>
    [SugarColumn(ColumnName = "failed_rows")]
    public int FailedRows { get; set; }

    /// <summary>导入状态：Succeeded | Partial | Failed。</summary>
    [SugarColumn(ColumnName = "status", Length = 32)]
    public string Status { get; set; } = "Succeeded";

    /// <summary>失败行明细 JSON（含行号、原始列数据与失败原因）。</summary>
    [SugarColumn(ColumnName = "errors_json", ColumnDataType = "text", IsNullable = true)]
    public string? ErrorsJson { get; set; }

    /// <summary>操作人用户 ID。</summary>
    [SugarColumn(ColumnName = "operator_id")]
    public long OperatorId { get; set; }

    /// <summary>操作人账号。</summary>
    [SugarColumn(ColumnName = "operator_account", Length = 64)]
    public string OperatorAccount { get; set; } = string.Empty;

    /// <summary>操作人姓名。</summary>
    [SugarColumn(ColumnName = "operator_name", Length = 100)]
    public string OperatorName { get; set; } = string.Empty;
}
