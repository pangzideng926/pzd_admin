using Admin.Framework.Persistence;
using SqlSugar;

namespace Admin.Server.Features.LowCode.Entities;

/// <summary>
/// 低代码单据字段级变更异动日志实体，对应表 <c>lc_change_log</c>。
/// 记录主单及所属明细行在新增、编辑、导入、状态流转、删除与自定义操作下的字段前后值快照。
/// </summary>
[SugarTable("lc_change_log")]
public class LcChangeLog : EntityBase, ITenantScoped
{
    /// <summary>所属低代码页面 ID。</summary>
    [SugarColumn(ColumnName = "page_id")]
    public long PageId { get; set; }

    /// <summary>所属低代码页面编码。</summary>
    [SugarColumn(ColumnName = "page_code", Length = 64)]
    public string PageCode { get; set; } = string.Empty;

    /// <summary>所属主表记录 ID（明细行增改删亦归属其所属主单 RecordId）。</summary>
    [SugarColumn(ColumnName = "record_id")]
    public long RecordId { get; set; }

    /// <summary>同一保存/流转/操作共享的批次 GUID（格式 <c>"N"</c>）。</summary>
    [SugarColumn(ColumnName = "batch_id", Length = 64)]
    public string BatchId { get; set; } = string.Empty;

    /// <summary>变更目标表编码（单头为 <c>"header"</c>，明细表为明细表 Code）。</summary>
    [SugarColumn(ColumnName = "table_code", Length = 64)]
    public string TableCode { get; set; } = string.Empty;

    /// <summary>变更目标表标题（单头为 <c>"单头"</c>，明细表为明细表 Title）。</summary>
    [SugarColumn(ColumnName = "table_title", Length = 100)]
    public string TableTitle { get; set; } = string.Empty;

    /// <summary>明细行主键值或行标识（单头为 <c>null</c>）。</summary>
    [SugarColumn(ColumnName = "row_key", Length = 64, IsNullable = true)]
    public string? RowKey { get; set; }

    /// <summary>业务动作名称（新增 / 编辑 / 导入 / 确认 / 取消确认 / 审核 / 反审核 / 删除 / 自定义操作 Label）。</summary>
    [SugarColumn(ColumnName = "action", Length = 64)]
    public string Action { get; set; } = string.Empty;

    /// <summary>差异类型（Insert / Update / Delete / Status / Action）。</summary>
    [SugarColumn(ColumnName = "diff_type", Length = 32)]
    public string DiffType { get; set; } = string.Empty;

    /// <summary>字段级变更明细列表序列化 JSON（<c>List&lt;FieldChangeItem&gt;</c>）。</summary>
    [SugarColumn(ColumnName = "changes_json", ColumnDataType = "text")]
    public string ChangesJson { get; set; } = "[]";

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
