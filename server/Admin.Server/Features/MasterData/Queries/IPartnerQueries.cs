using Admin.Server.Features.MasterData.Entities;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// 往来单位只读查询与校验服务（Spec §9.4）。
/// </summary>
public interface IPartnerQueries
{
    Task<MdPartner?> GetByIdAsync(long id, CancellationToken ct = default);

    Task<MdPartner?> GetByCodeAsync(string code, CancellationToken ct = default);

    Task<IReadOnlyList<MdPartnerContact>> GetContactsAsync(long partnerId, CancellationToken ct = default);

    Task EnsureCodeUniqueAsync(string code, long? excludeId = null, CancellationToken ct = default);

    Task<MdPartner> EnsureEnabledAsync(
        long partnerId,
        bool? requireSupplier = null,
        bool? requireCustomer = null,
        CancellationToken ct = default);
}
