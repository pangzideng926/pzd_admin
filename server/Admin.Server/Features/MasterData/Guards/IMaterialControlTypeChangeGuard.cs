namespace Admin.Server.Features.MasterData.Guards;

/// <summary>物料管控类型变更前外部占用检查结果。</summary>
public sealed record MaterialControlTypeUsageResult(bool IsBlocked, string? Reason = null);

/// <summary>
/// 物料管控类型变更外部占用检查扩展点（供条码/库存模块在后续波次接入）。
/// </summary>
public interface IMaterialControlTypeUsageProvider
{
    Task<MaterialControlTypeUsageResult> CheckUsageAsync(
        long materialId,
        string currentControlType,
        string targetControlType,
        CancellationToken ct = default);
}

/// <summary>
/// 物料管控类型变更守卫（Spec §9.2：已有库存或条码的物料不能修改管控类型，返回 422）。
/// </summary>
public interface IMaterialControlTypeChangeGuard
{
    Task EnsureCanChangeAsync(long materialId, string targetControlType, CancellationToken ct = default);
}
