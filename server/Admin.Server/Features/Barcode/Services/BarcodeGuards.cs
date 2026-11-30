using Admin.Server.Features.Barcode.Entities;
using Admin.Server.Features.MasterData.Guards;
using SqlSugar;

namespace Admin.Server.Features.Barcode.Services;

/// <summary>
/// 物料管控类型变更外部占用守卫提供者：若存在未删除条码记录，阻止修改物料管控类型（Spec §9.2）。
/// </summary>
public sealed class BarcodeControlTypeUsageProvider(ISqlSugarClient db) : IMaterialControlTypeUsageProvider
{
    public async Task<MaterialControlTypeUsageResult> CheckUsageAsync(
        long materialId,
        string currentControlType,
        string targetControlType,
        CancellationToken ct = default)
    {
        if (!db.DbMaintenance.IsAnyTable("bc_barcode", false))
        {
            return new MaterialControlTypeUsageResult(false);
        }

        var hasBarcode = await db.Queryable<BcBarcode>()
            .Where(b => b.MaterialId == materialId)
            .AnyAsync(ct);

        return hasBarcode
            ? new MaterialControlTypeUsageResult(true, "物料已有条码记录，请先清空库存和条码后再修改管控类型")
            : new MaterialControlTypeUsageResult(false);
    }
}

/// <summary>
/// 主数据删除引用检查器：阻止删除已生成条码的物料/计量单位，以及已绑定条码或容器的仓库/库位/容器类型。
/// </summary>
public sealed class BarcodeMasterDataReferenceChecker(ISqlSugarClient db) : IMasterDataExternalReferenceChecker
{
    public async Task<MasterDataReferenceCheckResult> CheckAsync(
        string entityType,
        long id,
        MasterDataReferenceOperation operation,
        CancellationToken ct = default)
    {
        if (operation != MasterDataReferenceOperation.Delete)
        {
            return new MasterDataReferenceCheckResult(false);
        }

        var hasBarcodeTable = db.DbMaintenance.IsAnyTable("bc_barcode", false);
        var hasContainerTable = db.DbMaintenance.IsAnyTable("bc_container", false);

        switch ((entityType ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "md_material":
                if (hasBarcodeTable && await db.Queryable<BcBarcode>().Where(b => b.MaterialId == id).AnyAsync(ct))
                {
                    return new MasterDataReferenceCheckResult(true, "该物料已生成条码，不能删除，请改为停用");
                }
                break;

            case "md_uom":
                if (hasBarcodeTable && await db.Queryable<BcBarcode>().Where(b => b.UomId == id).AnyAsync(ct))
                {
                    return new MasterDataReferenceCheckResult(true, "该计量单位已被条码引用，不能删除，请改为停用");
                }
                break;

            case "md_warehouse":
                if ((hasBarcodeTable && await db.Queryable<BcBarcode>().Where(b => b.WarehouseId == id).AnyAsync(ct))
                    || (hasContainerTable && await db.Queryable<BcContainer>().Where(c => c.WarehouseId == id).AnyAsync(ct)))
                {
                    return new MasterDataReferenceCheckResult(true, "该仓库已被条码或容器绑定，不能删除，请改为停用");
                }
                break;

            case "md_location":
                if ((hasBarcodeTable && await db.Queryable<BcBarcode>().Where(b => b.LocationId == id).AnyAsync(ct))
                    || (hasContainerTable && await db.Queryable<BcContainer>().Where(c => c.LocationId == id).AnyAsync(ct)))
                {
                    return new MasterDataReferenceCheckResult(true, "该库位已被条码或容器绑定，不能删除，请改为停用");
                }
                break;

            case "md_container_type":
                if (hasContainerTable && await db.Queryable<BcContainer>().Where(c => c.ContainerTypeId == id).AnyAsync(ct))
                {
                    return new MasterDataReferenceCheckResult(true, "该容器类型已被容器绑定，不能删除，请改为停用");
                }
                break;
        }

        return new MasterDataReferenceCheckResult(false);
    }
}
