using Admin.Framework.Logging;
using Admin.Server.Features.LowCode.Extensibility;

namespace Admin.Server.Features.LowCode.Runtime;

/// <summary>
/// 单个字段的前后值变更条目。
/// </summary>
public sealed class FieldChangeItem
{
    /// <summary>字段编码。</summary>
    public string FieldCode { get; set; } = string.Empty;

    /// <summary>字段显示标签。</summary>
    public string FieldLabel { get; set; } = string.Empty;

    /// <summary>字段权限路径（<c>header.{code}</c> / <c>details.{detail}.{code}</c> / <c>header.doc_status</c>）。</summary>
    public string FieldPath { get; set; } = string.Empty;

    /// <summary>变更前原始值（字符串化）。</summary>
    public string? OldValue { get; set; }

    /// <summary>变更后原始值（字符串化）。</summary>
    public string? NewValue { get; set; }

    /// <summary>变更前人类可读翻译值（如布尔/选项/字典/单据状态标签）。</summary>
    public string? OldDisplay { get; set; }

    /// <summary>变更后人类可读翻译值（如布尔/选项/字典/单据状态标签）。</summary>
    public string? NewDisplay { get; set; }
}

/// <summary>
/// 单条异动日志条目 DTO（对应单头或单行明细的变更）。
/// </summary>
public sealed class RecordChangeLogEntryDto
{
    /// <summary>异动日志主键 ID。</summary>
    public long Id { get; set; }

    /// <summary>所属主单记录 ID。</summary>
    public long RecordId { get; set; }

    /// <summary>同批次操作 GUID。</summary>
    public string BatchId { get; set; } = string.Empty;

    /// <summary>业务动作名称。</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>差异类型（Insert / Update / Delete / Status / Action）。</summary>
    public string DiffType { get; set; } = string.Empty;

    /// <summary>目标表编码（<c>"header"</c> 或明细表 Code）。</summary>
    public string TableCode { get; set; } = string.Empty;

    /// <summary>目标表标题。</summary>
    public string TableTitle { get; set; } = string.Empty;

    /// <summary>明细行 ID 或行标识（单头为 <c>null</c>）。</summary>
    public string? RowKey { get; set; }

    /// <summary>操作人用户 ID。</summary>
    public long OperatorId { get; set; }

    /// <summary>操作人账号。</summary>
    public string OperatorAccount { get; set; } = string.Empty;

    /// <summary>操作人姓名。</summary>
    public string OperatorName { get; set; } = string.Empty;

    /// <summary>操作时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>已按当前用户字段权限裁剪 Hidden 字段后的变更字段明细。</summary>
    public List<FieldChangeItem> Changes { get; set; } = [];
}

/// <summary>
/// 按批次分组的单据变更异动记录 DTO（单次保存/流转/操作下的主单与明细条目聚合）。
/// </summary>
public sealed class RecordChangeLogBatchDto
{
    /// <summary>批次 GUID。</summary>
    public string BatchId { get; set; } = string.Empty;

    /// <summary>所属主单记录 ID。</summary>
    public long RecordId { get; set; }

    /// <summary>业务动作名称。</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>操作人用户 ID。</summary>
    public long OperatorId { get; set; }

    /// <summary>操作人账号。</summary>
    public string OperatorAccount { get; set; } = string.Empty;

    /// <summary>操作人姓名。</summary>
    public string OperatorName { get; set; } = string.Empty;

    /// <summary>操作时间（UTC）。</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>该批次包含的异动日志明细条目列表。</summary>
    public List<RecordChangeLogEntryDto> Entries { get; set; } = [];
}

/// <summary>
/// 字段级变更异动日志分页查询参数。
/// </summary>
public sealed class ChangeLogQueryRequest
{
    private int _page = 1;
    private int _pageSize = 20;

    /// <summary>页码（默认 1）。</summary>
    public int Page
    {
        get => _page;
        set => _page = value < 1 ? 1 : value;
    }

    /// <summary>每页批次数（默认 20，上限 100）。</summary>
    public int PageSize
    {
        get => _pageSize;
        set => _pageSize = value < 1 ? 20 : value > 100 ? 100 : value;
    }

    /// <summary>按主单记录 ID 精确筛选。</summary>
    public long? RecordId { get; set; }

    /// <summary>按业务动作名称筛选。</summary>
    public string? Action { get; set; }

    /// <summary>关键字搜索（匹配动作/操作人/表名/行标识/变更内容）。</summary>
    public string? Keyword { get; set; }

    /// <summary>起始时间（UTC）。</summary>
    public DateTime? StartTime { get; set; }

    /// <summary>结束时间（UTC）。</summary>
    public DateTime? EndTime { get; set; }
}

/// <summary>
/// 字段级变更异动日志分页响应（按 <c>BatchId</c> 分组分页）。
/// </summary>
public sealed class ChangeLogPageResult
{
    /// <summary>当前页批次列表。</summary>
    public List<RecordChangeLogBatchDto> Items { get; set; } = [];

    /// <summary>符合条件的总批次数。</summary>
    public int Total { get; set; }

    /// <summary>当前页码。</summary>
    public int Page { get; set; }

    /// <summary>每页条数。</summary>
    public int PageSize { get; set; }
}

/// <summary>
/// 低代码运行时单据创建高级选项（供 Excel 导入等内部编排方复用事务、动作标签与差异日志收集）。
/// </summary>
public sealed class RuntimeCreateOptions
{
    /// <summary>写入 <c>lc_change_log.action</c> 的业务动作名，默认为 <c>"新增"</c>。</summary>
    public string ActionName { get; set; } = "新增";

    /// <summary>可选指定批次 GUID（为空时自动生成）。</summary>
    public string? BatchId { get; set; }

    /// <summary>是否复用外层已开启的数据库事务（为 true 时不再开启内层事务，也不直接入队后台日志）。</summary>
    public bool UseExistingTransaction { get; set; }

    /// <summary>是否跳过 <c>lc:{code}:add</c> 权限校验（供已通过导入等其他权限校验的编排调用）。</summary>
    public bool SkipPermissionCheck { get; set; }

    /// <summary>可选外部差异日志接收集合（用于外层事务提交后再统一入队）。</summary>
    public List<DiffLogEntry>? ExternalDiffLogs { get; set; }

    /// <summary>可选请求幂等键。</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>可选业务去重键。</summary>
    public string? BizDedupKey { get; set; }

    /// <summary>已确认放行的 warn 级校验规则 ID 列表。</summary>
    public List<string>? AcknowledgedWarnings { get; set; }

    /// <summary>上游关联单据信息（如 openPage 下推创建时自动写入 lc_doc_link）。</summary>
    public SourceLinkInput? SourceLink { get; set; }
}
