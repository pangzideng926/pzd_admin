using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>往来单位只读查询与校验服务实现。</summary>
public sealed class PartnerQueries(ISqlSugarClient db) : IPartnerQueries
{
    public Task<MdPartner?> GetByIdAsync(long id, CancellationToken ct = default)
        => db.Queryable<MdPartner>().Where(p => p.Id == id).FirstAsync(ct)!;

    public async Task<MdPartner?> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var normalized = code.Trim();
        return await db.Queryable<MdPartner>().Where(p => p.Code == normalized).FirstAsync(ct);
    }

    public async Task<IReadOnlyList<MdPartnerContact>> GetContactsAsync(long partnerId, CancellationToken ct = default)
        => await db.Queryable<MdPartnerContact>()
            .Where(c => c.HeaderId == partnerId)
            .OrderBy(c => c.IsDefault, OrderByType.Desc)
            .OrderBy(c => c.Sort, OrderByType.Asc)
            .OrderBy(c => c.Id, OrderByType.Asc)
            .ToListAsync(ct);

    public async Task EnsureCodeUniqueAsync(string code, long? excludeId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new BizException("往来单位编码不能为空", 422, 422);
        }

        var normalized = code.Trim();
        var query = db.Queryable<MdPartner>().Where(p => p.Code == normalized);
        if (excludeId.HasValue)
        {
            query = query.Where(p => p.Id != excludeId.Value);
        }

        if (await query.AnyAsync(ct))
        {
            throw new BizException($"往来单位编码 '{normalized}' 已存在", 422, 422);
        }
    }

    public async Task<MdPartner> EnsureEnabledAsync(
        long partnerId,
        bool? requireSupplier = null,
        bool? requireCustomer = null,
        CancellationToken ct = default)
    {
        var partner = await GetByIdAsync(partnerId, ct)
            ?? throw new BizException("往来单位不存在", 404, 404);

        if (partner.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"往来单位 '{partner.Code}' 已停用，禁止新单据选择", 422, 422);
        }

        if (requireSupplier == true && !partner.IsSupplier)
        {
            throw new BizException($"往来单位 '{partner.Name}' 不是供应商，不能用于采购业务", 422, 422);
        }

        if (requireCustomer == true && !partner.IsCustomer)
        {
            throw new BizException($"往来单位 '{partner.Name}' 不是客户，不能用于销售业务", 422, 422);
        }

        return partner;
    }
}
