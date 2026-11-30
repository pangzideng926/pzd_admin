using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>物料基础数据只读查询与校验服务实现。</summary>
public sealed class MaterialQueries(ISqlSugarClient db) : IMaterialQueries
{
    public Task<MdMaterial?> GetByIdAsync(long id, CancellationToken ct = default)
        => db.Queryable<MdMaterial>().Where(m => m.Id == id).FirstAsync(ct)!;

    public async Task<MdMaterial?> GetByCodeAsync(string code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var normalized = code.Trim();
        return await db.Queryable<MdMaterial>().Where(m => m.Code == normalized).FirstAsync(ct);
    }

    public async Task<MaterialDetailProfileDto?> GetProfileAsync(long materialId, CancellationToken ct = default)
    {
        var material = await GetByIdAsync(materialId, ct);
        if (material is null)
        {
            return null;
        }

        MdMaterialCategory? category = null;
        if (material.CategoryId.HasValue)
        {
            category = await db.Queryable<MdMaterialCategory>()
                .Where(c => c.Id == material.CategoryId.Value)
                .FirstAsync(ct);
        }

        var uoms = await db.Queryable<MdMaterialUom>()
            .Where(x => x.HeaderId == materialId)
            .OrderBy(x => x.Sort, OrderByType.Asc)
            .OrderBy(x => x.Id, OrderByType.Asc)
            .ToListAsync(ct);

        var partners = await db.Queryable<MdMaterialPartner>()
            .Where(x => x.HeaderId == materialId)
            .OrderBy(x => x.Sort, OrderByType.Asc)
            .OrderBy(x => x.Id, OrderByType.Asc)
            .ToListAsync(ct);

        var locations = await db.Queryable<MdMaterialLocation>()
            .Where(x => x.HeaderId == materialId)
            .OrderBy(x => x.SceneCode, OrderByType.Asc)
            .OrderBy(x => x.Priority, OrderByType.Asc)
            .ToListAsync(ct);

        var packages = await db.Queryable<MdMaterialPackage>()
            .Where(x => x.HeaderId == materialId)
            .OrderBy(x => x.Sort, OrderByType.Asc)
            .OrderBy(x => x.Id, OrderByType.Asc)
            .ToListAsync(ct);

        var inspectItems = await db.Queryable<MdMaterialInspect>()
            .Where(x => x.HeaderId == materialId)
            .OrderBy(x => x.Sort, OrderByType.Asc)
            .OrderBy(x => x.Id, OrderByType.Asc)
            .ToListAsync(ct);

        return new MaterialDetailProfileDto(material, category, uoms, partners, locations, packages, inspectItems);
    }

    public async Task EnsureCodeUniqueAsync(string code, long? excludeId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new BizException("物料编码不能为空", 422, 422);
        }

        var normalized = code.Trim();
        var query = db.Queryable<MdMaterial>().Where(m => m.Code == normalized);
        if (excludeId.HasValue)
        {
            query = query.Where(m => m.Id != excludeId.Value);
        }

        if (await query.AnyAsync(ct))
        {
            throw new BizException($"物料编码 '{normalized}' 已存在", 422, 422);
        }
    }

    public async Task<MdMaterial> EnsureEnabledAsync(long materialId, CancellationToken ct = default)
    {
        var material = await GetByIdAsync(materialId, ct)
            ?? throw new BizException("物料不存在", 404, 404);

        if (material.Status != MasterDataStatus.Enabled)
        {
            throw new BizException($"物料 '{material.Code}' 已停用，禁止新单据选择", 422, 422);
        }

        return material;
    }
}
