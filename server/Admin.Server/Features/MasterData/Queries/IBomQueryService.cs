using Admin.Server.Features.MasterData.Entities;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>BOM 子件展开明细 DTO。</summary>
public sealed record BomLineDetailDto(
    long LineId,
    long ChildMaterialId,
    string ChildMaterialCode,
    string ChildMaterialName,
    decimal Qty,
    long UomId,
    decimal ScrapRate,
    string IssueMode);

/// <summary>
/// BOM 查询与环路检测服务（Spec §9.6）。
/// </summary>
public interface IBomQueryService
{
    Task ValidateBomNoCycleAsync(
        long parentMaterialId,
        IEnumerable<long> childMaterialIds,
        CancellationToken ct = default);

    Task ValidateBomByIdNoCycleAsync(long bomId, CancellationToken ct = default);

    Task<MdBom?> GetActiveBomByMaterialAsync(
        long parentMaterialId,
        DateTime? asOfDate = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<BomLineDetailDto>> GetActiveBomLinesAsync(
        long parentMaterialId,
        CancellationToken ct = default);
}
