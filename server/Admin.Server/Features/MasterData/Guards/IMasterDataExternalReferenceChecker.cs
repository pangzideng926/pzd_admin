namespace Admin.Server.Features.MasterData.Guards;

/// <summary>主数据引用检查操作类型。</summary>
public enum MasterDataReferenceOperation
{
    Delete = 0,
    Disable = 1
}

/// <summary>主数据下游引用检查结果。</summary>
public sealed record MasterDataReferenceCheckResult(bool IsReferenced, string? Reason = null);

/// <summary>
/// 主数据外部模块下游引用检查扩展点（供单据、条码、库存模块接入）。
/// </summary>
public interface IMasterDataExternalReferenceChecker
{
    Task<MasterDataReferenceCheckResult> CheckAsync(
        string entityType,
        long id,
        MasterDataReferenceOperation operation,
        CancellationToken ct = default);
}

/// <summary>
/// 主数据删除/停用引用守卫接口（Spec §9.1：被引用的记录不能删除）。
/// </summary>
public interface IMasterDataReferenceGuard
{
    Task EnsureCanDeleteAsync(string entityType, long id, CancellationToken ct = default);

    Task EnsureCanDisableAsync(string entityType, long id, CancellationToken ct = default);
}
