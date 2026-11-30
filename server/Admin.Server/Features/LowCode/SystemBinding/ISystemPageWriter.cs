using System.Text.Json;
using Admin.Server.Features.LowCode.Config;
using Admin.Server.Features.LowCode.Extensibility;
using SqlSugar;

namespace Admin.Server.Features.LowCode.SystemBinding;

/// <summary>
/// 系统表写入上下文（在命令管线同一事务内执行）。
/// </summary>
public sealed class SystemWriteContext
{
    public required string PageCode { get; init; }
    public required string SourceCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public long OrgId { get; init; }
    public required bool IsUpdate { get; init; }
    public long RecordId { get; init; }
    public int? ExpectedVersion { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IDictionary<string, object?> HeaderValues { get; init; }
    public required IDictionary<string, List<Dictionary<string, object?>>> DetailRows { get; init; }
    public SourceLinkInput? SourceLink { get; init; }
}

/// <summary>
/// 系统表删除上下文（在命令管线同一事务内执行）。
/// </summary>
public sealed class SystemDeleteContext
{
    public required string PageCode { get; init; }
    public required string SourceCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IReadOnlyList<long> Ids { get; init; }
    public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Records { get; init; }
}

/// <summary>
/// 系统表状态流转上下文（在命令管线同一事务内执行）。
/// </summary>
public sealed class SystemStatusContext
{
    public required string PageCode { get; init; }
    public required string SourceCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required string Action { get; init; }
    public string? Opinion { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IReadOnlyList<long> Ids { get; init; }
    public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Records { get; init; }
}

/// <summary>
/// 系统表自定义操作执行上下文（在命令管线同一事务内执行）。
/// </summary>
public sealed class SystemActionContext
{
    public required string PageCode { get; init; }
    public required string SourceCode { get; init; }
    public required long TenantId { get; init; }
    public required long UserId { get; init; }
    public required string ActionCode { get; init; }
    public required string Handler { get; init; }
    public required PageActionConfig ActionConfig { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Payload { get; init; }
    public required PageConfig Config { get; init; }
    public required ISqlSugarClient Db { get; init; }
    public required IReadOnlyList<long> Ids { get; init; }
    public required IReadOnlyList<IReadOnlyDictionary<string, object?>> Records { get; init; }
}

/// <summary>
/// 系统表写入适配器接口：所有操作均在调用方提供的 <see cref="ISqlSugarClient"/> 同事务内执行，
/// 扩展列（<c>ext_*</c>）由框架在写入完成后同事务持久化。
/// </summary>
public interface ISystemPageWriter
{
    string SourceCode { get; }

    /// <summary>执行领域门禁校验（所有终端统一遵守的硬约束）。</summary>
    Task ValidateGatesAsync(SystemWriteContext context, CancellationToken ct = default);

    /// <summary>保存单头与明细系统字段，返回保存后的主表记录 ID。</summary>
    Task<long> SaveAsync(SystemWriteContext context, CancellationToken ct = default);

    /// <summary>执行系统记录软删除。</summary>
    Task DeleteAsync(SystemDeleteContext context, CancellationToken ct = default);

    /// <summary>执行系统记录状态流转。</summary>
    Task ChangeStatusAsync(SystemStatusContext context, CancellationToken ct = default);

    /// <summary>执行系统数据源支持的业务操作。</summary>
    Task<object?> ExecuteActionAsync(SystemActionContext context, CancellationToken ct = default);
}
