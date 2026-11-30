using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Guards;

/// <summary>
/// 物料管控类型变更守卫默认实现：
/// 1. 校验目标管控类型合法性；
/// 2. 校验所有扩展占用提供者（如库存、条码）；
/// 3. 若数据库已存在 <c>inv_balance</c> / <c>bc_barcode</c> 表则进行兜底检查；
/// 4. 校验子表冲突（如切换为单品管控时校验专属包装规格每码数量必须为 1）。
/// </summary>
public sealed class DefaultMaterialControlTypeChangeGuard(
    ISqlSugarClient db,
    IEnumerable<IMaterialControlTypeUsageProvider>? usageProviders = null) : IMaterialControlTypeChangeGuard
{
    public async Task EnsureCanChangeAsync(long materialId, string targetControlType, CancellationToken ct = default)
    {
        if (!MaterialControlTypes.IsValid(targetControlType))
        {
            throw new BizException($"不支持的物料管控类型 '{targetControlType}'", 422, 422);
        }

        var normalizedTarget = MaterialControlTypes.Normalize(targetControlType);

        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == materialId)
            .FirstAsync(ct)
            ?? throw new BizException("物料不存在", 404, 404);

        var current = MaterialControlTypes.Normalize(material.ControlType);
        if (string.Equals(current, normalizedTarget, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (usageProviders is not null)
        {
            foreach (var provider in usageProviders)
            {
                var usage = await provider.CheckUsageAsync(materialId, current, normalizedTarget, ct);
                if (usage.IsBlocked)
                {
                    throw new BizException(
                        string.IsNullOrWhiteSpace(usage.Reason)
                            ? "物料已有库存或条码记录，请先清空库存后再修改管控类型"
                            : usage.Reason,
                        422,
                        422);
                }
            }
        }

        await EnsureNoPhysicalStockOrBarcodeAsync(material.TenantId, materialId);

        if (string.Equals(normalizedTarget, MaterialControlTypes.Unit, StringComparison.OrdinalIgnoreCase))
        {
            await EnsureCompatibleWithUnitControlAsync(material, ct);
        }
    }

    private async Task EnsureNoPhysicalStockOrBarcodeAsync(long tenantId, long materialId)
    {
        if (db.DbMaintenance.IsAnyTable("inv_balance", false))
        {
            var stockCount = await db.Ado.GetIntAsync(
                "SELECT COUNT(1) FROM \"inv_balance\" WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"material_id\" = @materialId AND (\"on_hand\" > 0 OR \"locked\" > 0)",
                new[] { new SugarParameter("@tenantId", tenantId), new SugarParameter("@materialId", materialId) });

            if (stockCount > 0)
            {
                throw new BizException("物料已有库存记录，请先清空库存后再修改管控类型", 422, 422);
            }
        }

        if (db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            var barcodeCount = await db.Ado.GetIntAsync(
                "SELECT COUNT(1) FROM \"bc_barcode\" WHERE \"tenant_id\" = @tenantId AND \"is_deleted\" = 0 AND \"material_id\" = @materialId",
                new[] { new SugarParameter("@tenantId", tenantId), new SugarParameter("@materialId", materialId) });

            if (barcodeCount > 0)
            {
                throw new BizException("物料已有条码记录，请先清空库存和条码后再修改管控类型", 422, 422);
            }
        }
    }

    private async Task EnsureCompatibleWithUnitControlAsync(MdMaterial material, CancellationToken ct)
    {
        if (material.DefaultPackageSpecId.HasValue)
        {
            var defaultSpec = await db.Queryable<MdPackageSpec>()
                .Where(p => p.Id == material.DefaultPackageSpecId.Value)
                .FirstAsync(ct);

            if (defaultSpec is not null && defaultSpec.QtyPerPack != 1m)
            {
                throw new BizException("单品管控物料默认包装规格的每码数量必须为 1", 422, 422);
            }
        }

        var invalidDedicatedSpec = await db.Queryable<MdPackageSpec>()
            .Where(p => p.MaterialId == material.Id && p.Status == MasterDataStatus.Enabled && p.QtyPerPack != 1m)
            .AnyAsync(ct);

        if (invalidDedicatedSpec)
        {
            throw new BizException("单品管控物料存在每码数量不为 1 的专属包装规格，无法切换为单品管控", 422, 422);
        }

        var boundSpecIds = await db.Queryable<MdMaterialPackage>()
            .Where(mp => mp.HeaderId == material.Id)
            .Select(mp => mp.PackageSpecId)
            .ToListAsync(ct);

        if (boundSpecIds.Count > 0)
        {
            var hasNonUnitSpec = await db.Queryable<MdPackageSpec>()
                .Where(p => boundSpecIds.Contains(p.Id) && p.Status == MasterDataStatus.Enabled && p.QtyPerPack != 1m)
                .AnyAsync(ct);

            if (hasNonUnitSpec)
            {
                throw new BizException("单品管控物料已关联每码数量不为 1 的包装规格，请先调整包装规格明细", 422, 422);
            }
        }
    }
}
