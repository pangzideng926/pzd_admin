using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Guards;

/// <summary>
/// 主数据删除/停用引用守卫（校验基础数据内部交叉引用与外部模块扩展检查器）。
/// </summary>
public sealed class MasterDataReferenceGuard(
    ISqlSugarClient db,
    IEnumerable<IMasterDataExternalReferenceChecker>? externalCheckers = null) : IMasterDataReferenceGuard
{
    public async Task EnsureCanDeleteAsync(string entityType, long id, CancellationToken ct = default)
    {
        var normalized = NormalizeEntityType(entityType);
        var internalReason = await CheckInternalReferencesForDeleteAsync(normalized, id, ct);
        if (!string.IsNullOrWhiteSpace(internalReason))
        {
            throw new BizException(internalReason, 422, 422);
        }

        await EnsureExternalNotReferencedAsync(normalized, id, MasterDataReferenceOperation.Delete, ct);
    }

    public async Task EnsureCanDisableAsync(string entityType, long id, CancellationToken ct = default)
    {
        var normalized = NormalizeEntityType(entityType);
        await EnsureExternalNotReferencedAsync(normalized, id, MasterDataReferenceOperation.Disable, ct);
    }

    private async Task EnsureExternalNotReferencedAsync(
        string entityType,
        long id,
        MasterDataReferenceOperation operation,
        CancellationToken ct)
    {
        if (externalCheckers is null)
        {
            return;
        }

        foreach (var checker in externalCheckers)
        {
            var result = await checker.CheckAsync(entityType, id, operation, ct);
            if (result.IsReferenced)
            {
                var actionText = operation == MasterDataReferenceOperation.Delete ? "删除" : "停用";
                throw new BizException(
                    string.IsNullOrWhiteSpace(result.Reason)
                        ? $"记录已被下游业务引用，无法{actionText}"
                        : result.Reason,
                    422,
                    422);
            }
        }
    }

    private async Task<string?> CheckInternalReferencesForDeleteAsync(string entityType, long id, CancellationToken ct)
        => entityType switch
        {
            "md_material_category" => await CheckMaterialCategoryDeleteAsync(id, ct),
            "md_uom" => await CheckUomDeleteAsync(id, ct),
            "md_material" => await CheckMaterialDeleteAsync(id, ct),
            "md_warehouse" => await CheckWarehouseDeleteAsync(id, ct),
            "md_zone" => await CheckZoneDeleteAsync(id, ct),
            "md_location" => await CheckLocationDeleteAsync(id, ct),
            "md_partner" => await CheckPartnerDeleteAsync(id, ct),
            "md_package_spec" => await CheckPackageSpecDeleteAsync(id, ct),
            "md_operation" => await CheckOperationDeleteAsync(id, ct),
            "qm_defect_category" => await CheckDefectCategoryDeleteAsync(id, ct),
            "qm_inspect_item" => await CheckInspectItemDeleteAsync(id, ct),
            _ => null
        };

    private async Task<string?> CheckMaterialCategoryDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdMaterialCategory>().Where(c => c.ParentId == id).AnyAsync(ct))
            return "该物料分类下存在子分类，不能删除";
        if (await db.Queryable<MdMaterial>().Where(m => m.CategoryId == id).AnyAsync(ct))
            return "该物料分类已被物料引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckUomDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdMaterial>().Where(m => m.StockUomId == id || m.PurchaseUomId == id || m.SalesUomId == id).AnyAsync(ct))
            return "该计量单位已被物料引用，不能删除，请改为停用";
        if (await db.Queryable<MdMaterialUom>().Where(mu => mu.UomId == id).AnyAsync(ct))
            return "该计量单位已被物料单位换算引用，不能删除，请改为停用";
        if (await db.Queryable<MdUomConversion>().Where(c => c.FromUomId == id || c.ToUomId == id).AnyAsync(ct))
            return "该计量单位已被全局单位换算引用，不能删除";
        if (await db.Queryable<MdPackageSpec>().Where(p => p.UomId == id).AnyAsync(ct))
            return "该计量单位已被包装规格引用，不能删除";
        if (await db.Queryable<MdBomLine>().Where(b => b.UomId == id).AnyAsync(ct))
            return "该计量单位已被 BOM 明细引用，不能删除";
        return null;
    }

    private async Task<string?> CheckMaterialDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdBom>().Where(b => b.ParentMaterialId == id).AnyAsync(ct))
            return "该物料已建有 BOM 主表，不能删除，请改为停用";
        if (await db.Queryable<MdBomLine>().Where(b => b.ChildMaterialId == id).AnyAsync(ct))
            return "该物料已被 BOM 子件明细引用，不能删除，请改为停用";
        if (await db.Queryable<MdBomSubstitute>().Where(s => s.SubstituteMaterialId == id).AnyAsync(ct))
            return "该物料已被 BOM 替代料引用，不能删除，请改为停用";
        if (await db.Queryable<MdRouting>().Where(r => r.MaterialId == id).AnyAsync(ct))
            return "该物料已被工艺路线引用，不能删除，请改为停用";
        if (await db.Queryable<MdPackageSpec>().Where(p => p.MaterialId == id).AnyAsync(ct))
            return "该物料已被包装规格引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckWarehouseDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdZone>().Where(z => z.WarehouseId == id).AnyAsync(ct))
            return "该仓库下存在库区，不能删除";
        if (await db.Queryable<MdLocation>().Where(l => l.WarehouseId == id).AnyAsync(ct))
            return "该仓库下存在库位，不能删除，请改为停用";
        if (await db.Queryable<MdMaterial>().Where(m => m.DefaultWarehouseId == id).AnyAsync(ct))
            return "该仓库已被物料预设仓位引用，不能删除，请改为停用";
        if (await db.Queryable<MdMaterialLocation>().Where(ml => ml.WarehouseId == id).AnyAsync(ct))
            return "该仓库已被物料场景默认仓位引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckZoneDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdLocation>().Where(l => l.ZoneId == id).AnyAsync(ct))
            return "该库区下存在库位，不能删除";
        if (await db.Queryable<MdMaterialLocation>().Where(ml => ml.ZoneId == id).AnyAsync(ct))
            return "该库区已被物料场景默认仓位引用，不能删除";
        return null;
    }

    private async Task<string?> CheckLocationDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdMaterial>().Where(m => m.DefaultLocationId == id).AnyAsync(ct))
            return "该库位已被物料预设仓位引用，不能删除，请改为停用";
        if (await db.Queryable<MdMaterialLocation>().Where(ml => ml.LocationId == id).AnyAsync(ct))
            return "该库位已被物料场景默认仓位引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckPartnerDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdWarehouse>().Where(w => w.PartnerId == id).AnyAsync(ct))
            return "该往来单位已被委外仓引用，不能删除，请改为停用";
        if (await db.Queryable<MdMaterialPartner>().Where(mp => mp.PartnerId == id).AnyAsync(ct))
            return "该往来单位已被物料往来料号引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckPackageSpecDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdMaterial>().Where(m => m.DefaultPackageSpecId == id).AnyAsync(ct))
            return "该包装规格已被物料默认包装规格引用，不能删除";
        if (await db.Queryable<MdMaterialPackage>().Where(mp => mp.PackageSpecId == id).AnyAsync(ct))
            return "该包装规格已被物料包装规格明细引用，不能删除";
        return null;
    }

    private async Task<string?> CheckOperationDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdRoutingStep>().Where(rs => rs.OperationId == id).AnyAsync(ct))
            return "该工序已被工艺路线工序步骤引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckDefectCategoryDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<QmDefectCategory>().Where(c => c.ParentId == id).AnyAsync(ct))
            return "该不良分类下存在子分类，不能删除";
        if (await db.Queryable<QmDefect>().Where(d => d.CategoryId == id).AnyAsync(ct))
            return "该不良分类已被不良信息引用，不能删除，请改为停用";
        return null;
    }

    private async Task<string?> CheckInspectItemDeleteAsync(long id, CancellationToken ct)
    {
        if (await db.Queryable<MdMaterialInspect>().Where(mi => mi.InspectItemId == id).AnyAsync(ct))
            return "该检验项目已被物料检验配置引用，不能删除，请改为停用";
        return null;
    }

    private static string NormalizeEntityType(string entityType)
        => (entityType ?? string.Empty).Trim().ToLowerInvariant();
}
