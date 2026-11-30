using Admin.Server.Features.MasterData.Entities;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>物料完整档案 DTO（含分类与 5 个扩展明细页签）。</summary>
public sealed record MaterialDetailProfileDto(
    MdMaterial Material,
    MdMaterialCategory? Category,
    IReadOnlyList<MdMaterialUom> Uoms,
    IReadOnlyList<MdMaterialPartner> Partners,
    IReadOnlyList<MdMaterialLocation> Locations,
    IReadOnlyList<MdMaterialPackage> Packages,
    IReadOnlyList<MdMaterialInspect> InspectItems);

/// <summary>
/// 物料基础数据只读查询与校验服务（Spec §9.1 / §9.2）。
/// </summary>
public interface IMaterialQueries
{
    Task<MdMaterial?> GetByIdAsync(long id, CancellationToken ct = default);

    Task<MdMaterial?> GetByCodeAsync(string code, CancellationToken ct = default);

    Task<MaterialDetailProfileDto?> GetProfileAsync(long materialId, CancellationToken ct = default);

    Task EnsureCodeUniqueAsync(string code, long? excludeId = null, CancellationToken ct = default);

    Task<MdMaterial> EnsureEnabledAsync(long materialId, CancellationToken ct = default);
}
