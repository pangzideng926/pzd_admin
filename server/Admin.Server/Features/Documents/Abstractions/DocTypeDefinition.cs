namespace Admin.Server.Features.Documents.Abstractions;

/// <summary>
/// 单据身份分类（Spec §12.1）。
/// </summary>
public enum DocCategory
{
    Source,
    Business,
    Quality
}

/// <summary>
/// 单据审核模式。
/// </summary>
public enum DocAuditMode
{
    None,
    ConfirmAudit
}

/// <summary>
/// 通用单据动作枚举。
/// </summary>
public enum DocAction
{
    Save,
    Confirm,
    Unconfirm,
    Audit,
    Unaudit,
    Reject,
    Execute,
    Unexecute,
    RevokeLine,
    Close,
    Reopen,
    Delete
}

/// <summary>
/// 通用单据门禁校验阶段（Spec §12.1）。
/// </summary>
public enum DocGateStage
{
    Scan,
    Save,
    Confirm,
    Unconfirm,
    Audit,
    Unaudit,
    Reject,
    Execute,
    Unexecute,
    RevokeLine,
    Close,
    Reopen,
    Delete
}

/// <summary>
/// 单据动作对应的库存/条码过账模式。
/// </summary>
public enum DocPostingMode
{
    None,
    StockInbound,
    StockOutbound,
    StockMove,
    StockTransitOut,
    StockTransitIn,
    BarcodeOnly,
    LockOnly,
    UnlockOnly
}

/// <summary>
/// 单据物理表映射描述。
/// </summary>
public sealed record DocTables(
    string HeaderTable,
    string LineTable,
    string? BarcodeTable = null,
    Type? HeaderType = null,
    Type? LineType = null,
    Type? BarcodeType = null);

/// <summary>
/// 单个单据动作的状态机迁移规则。
/// </summary>
public sealed record StateTransitionRule(
    IReadOnlyList<int> AllowedFromStatuses,
    int? TargetStatus = null,
    bool RequireOpinion = false,
    bool BlockedWhenHeld = true,
    bool Enabled = true,
    string? PermissionSuffix = null);

/// <summary>
/// 单据状态机声明。
/// </summary>
public sealed record StateMachineSpec(
    IReadOnlyDictionary<DocAction, StateTransitionRule> Transitions)
{
    public bool TryGetRule(DocAction action, out StateTransitionRule rule)
        => Transitions.TryGetValue(action, out rule!);

    public static StateMachineSpec CreateDefault(DocAuditMode auditMode = DocAuditMode.ConfirmAudit)
    {
        var map = new Dictionary<DocAction, StateTransitionRule>
        {
            [DocAction.Save] = new([DocStatuses.Draft], DocStatuses.Draft),
            [DocAction.Delete] = new([DocStatuses.Draft]),
            [DocAction.Close] = new([DocStatuses.Audited], DocStatuses.Closed, RequireOpinion: true),
            [DocAction.Reopen] = new([DocStatuses.Closed], DocStatuses.Audited, RequireOpinion: true)
        };

        if (auditMode == DocAuditMode.ConfirmAudit)
        {
            map[DocAction.Confirm] = new([DocStatuses.Draft], DocStatuses.Confirmed);
            map[DocAction.Unconfirm] = new([DocStatuses.Confirmed], DocStatuses.Draft);
            map[DocAction.Reject] = new([DocStatuses.Confirmed], DocStatuses.Draft, RequireOpinion: true);
            map[DocAction.Audit] = new([DocStatuses.Confirmed], DocStatuses.Audited);
            map[DocAction.Unaudit] = new([DocStatuses.Audited], DocStatuses.Confirmed);
            map[DocAction.Execute] = new([DocStatuses.Audited]);
            map[DocAction.Unexecute] = new([DocStatuses.Audited]);
            map[DocAction.RevokeLine] = new([DocStatuses.Audited], RequireOpinion: true);
        }
        else
        {
            map[DocAction.Execute] = new([DocStatuses.Draft, DocStatuses.Audited]);
            map[DocAction.Unexecute] = new([DocStatuses.Draft, DocStatuses.Audited]);
            map[DocAction.RevokeLine] = new([DocStatuses.Draft, DocStatuses.Audited], RequireOpinion: true);
        }

        return new StateMachineSpec(map);
    }
}

/// <summary>
/// 单据行数量槽声明。
/// </summary>
public sealed record QtySlotSpec(
    string Code,
    string ColumnName,
    string Label,
    string? WritebackFrom = null,
    bool IsExecutionTarget = false,
    bool IsTotalTarget = false);

/// <summary>
/// 单据动作的执行过账声明。
/// </summary>
public sealed record ExecutionSpec(
    DocPostingMode PostingMode = DocPostingMode.None,
    string? ChangeType = null,
    IReadOnlyList<string>? AllowedLockReasons = null,
    string? BarcodeAction = null,
    string? BarcodeFlowStatus = null,
    string? BarcodeQualityStatus = null,
    string? LockReason = null,
    bool SupportsAutoAudit = false,
    bool ReverseOnAction = false,
    bool AutoCloseOnComplete = false,
    string? DetailReason = null);

/// <summary>
/// 单据门禁绑定声明。
/// </summary>
public sealed record GateBinding(
    DocGateStage Stage,
    string GateCode,
    string? ParamKey = null,
    string? ConfigJson = null);

/// <summary>
/// 单据扩展字段元数据声明（供 WP9A-2 投影可绑定系统数据源时使用）。
/// </summary>
public sealed record DocFieldSpec(
    string Code,
    string Label,
    string DataType,
    int? Length = null,
    int? Precision = null,
    int? Scale = null,
    string Control = "input",
    bool Editable = true,
    bool Required = false,
    bool Unique = false,
    bool Filterable = false,
    bool Sortable = false);

/// <summary>
/// 通用单据类型声明（Spec §12.1）：所有单据差异均收敛在此声明、门禁实现与扩展点中。
/// </summary>
public sealed record DocTypeDefinition(
    string Code,
    string Name,
    DocCategory Category,
    DocAuditMode AuditMode,
    DocTables Tables,
    StateMachineSpec States,
    IReadOnlyList<QtySlotSpec> Slots,
    IReadOnlyDictionary<DocAction, ExecutionSpec> Execution,
    IReadOnlyList<GateBinding> Gates,
    IReadOnlyList<string> Extensions,
    string? AutoAuditParam = null,
    string NumberRule = "",
    string? DefaultNumberPattern = null,
    bool SupportsProgress = true,
    IReadOnlyList<DocFieldSpec>? ExtraHeaderFields = null,
    IReadOnlyList<DocFieldSpec>? ExtraLineFields = null);
