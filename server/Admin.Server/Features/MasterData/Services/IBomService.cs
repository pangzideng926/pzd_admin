namespace Admin.Server.Features.MasterData.Services;

/// <summary>
/// BOM 版本审核、替代料管理、多级展开与反查服务（S3 B3-01）。
/// 供控制器及后续 S3-B 工单模块快照直接调用。
/// </summary>
public interface IBomService
{
    Task<BomDetailDto> GetByIdAsync(long id, CancellationToken ct = default);

    Task<BomDetailDto?> GetEffectiveBomAsync(
        long parentMaterialId,
        DateTime? asOfDate = null,
        CancellationToken ct = default);

    Task<BomDetailDto> AuditAsync(long id, CancellationToken ct = default);

    Task<BomDetailDto> UnauditAsync(long id, CancellationToken ct = default);

    Task<BomDetailDto> DisableAsync(long id, CancellationToken ct = default);

    Task<BomDetailDto> CreateNewVersionAsync(
        long id,
        CreateBomNewVersionRequest? request = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<BomSubstituteDto>> GetSubstitutesAsync(
        long bomId,
        long? bomLineId = null,
        CancellationToken ct = default);

    Task<BomSubstituteDto> CreateSubstituteAsync(
        long bomId,
        SaveBomSubstituteRequest request,
        CancellationToken ct = default);

    Task<BomSubstituteDto> UpdateSubstituteAsync(
        long bomId,
        long subId,
        SaveBomSubstituteRequest request,
        CancellationToken ct = default);

    Task DeleteSubstituteAsync(long bomId, long subId, CancellationToken ct = default);

    Task<BomExplodeResultDto> ExplodeAsync(
        long bomId,
        decimal qty = 1m,
        DateTime? asOfDate = null,
        CancellationToken ct = default);

    Task<(byte[] Content, string FileName)> ExportExplodeExcelAsync(
        long bomId,
        decimal qty = 1m,
        DateTime? asOfDate = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<BomWhereUsedItemDto>> WhereUsedAsync(
        long materialId,
        bool includeSubstitutes = true,
        CancellationToken ct = default);
}
