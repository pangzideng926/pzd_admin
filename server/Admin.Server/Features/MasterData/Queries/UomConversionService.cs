using Admin.Framework.Web;
using Admin.Server.Features.MasterData.Entities;
using SqlSugar;

namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// 计量单位换算服务实现（Spec §9.2：物料专属换算 -> 全局换算 -> 正反双向换算 -> 按目标单位精度四舍五入）。
/// </summary>
public sealed class UomConversionService(ISqlSugarClient db) : IUomConversionService
{
    public async Task<decimal> GetConversionRateAsync(
        long? materialId,
        long fromUomId,
        long toUomId,
        CancellationToken ct = default)
    {
        if (fromUomId <= 0 || toUomId <= 0)
        {
            throw new BizException("计量单位标识无效", 422, 422);
        }

        if (fromUomId == toUomId)
        {
            return 1m;
        }

        // 1. 物料专属单位换算（md_material_uom：1 UomId = Rate * StockUomId）
        if (materialId.HasValue && materialId.Value > 0)
        {
            var materialRate = await TryResolveMaterialRateAsync(materialId.Value, fromUomId, toUomId, ct);
            if (materialRate.HasValue)
            {
                return materialRate.Value;
            }
        }

        // 2. 全局单位换算（md_uom_conversion：正反双向）
        var direct = await db.Queryable<MdUomConversion>()
            .Where(c => c.FromUomId == fromUomId && c.ToUomId == toUomId && c.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct);
        if (direct is not null && direct.Rate > 0m)
        {
            return direct.Rate;
        }

        var reverse = await db.Queryable<MdUomConversion>()
            .Where(c => c.FromUomId == toUomId && c.ToUomId == fromUomId && c.Status == MasterDataStatus.Enabled)
            .FirstAsync(ct);
        if (reverse is not null && reverse.Rate > 0m)
        {
            return 1m / reverse.Rate;
        }

        throw new BizException("未找到可用的计量单位换算关系", 422, 422);
    }

    public async Task<decimal> ConvertQtyAsync(
        long? materialId,
        long fromUomId,
        long toUomId,
        decimal qty,
        CancellationToken ct = default)
    {
        var toUom = await db.Queryable<MdUom>()
            .Where(u => u.Id == toUomId)
            .FirstAsync(ct)
            ?? throw new BizException("目标计量单位不存在", 422, 422);

        var rate = await GetConversionRateAsync(materialId, fromUomId, toUomId, ct);
        var precision = Math.Clamp(toUom.Precision, 0, 6);
        return Math.Round(qty * rate, precision, MidpointRounding.AwayFromZero);
    }

    private async Task<decimal?> TryResolveMaterialRateAsync(
        long materialId,
        long fromUomId,
        long toUomId,
        CancellationToken ct)
    {
        var material = await db.Queryable<MdMaterial>()
            .Where(m => m.Id == materialId)
            .FirstAsync(ct);
        if (material is null || material.StockUomId <= 0)
        {
            return null;
        }

        var uomRates = await db.Queryable<MdMaterialUom>()
            .Where(mu => mu.HeaderId == materialId)
            .ToListAsync(ct);
        if (uomRates.Count == 0)
        {
            return null;
        }

        var stockUomId = material.StockUomId;
        var fromEntry = uomRates.FirstOrDefault(x => x.UomId == fromUomId && x.Rate > 0m);
        var toEntry = uomRates.FirstOrDefault(x => x.UomId == toUomId && x.Rate > 0m);

        // 其他单位 -> 库存单位
        if (toUomId == stockUomId && fromEntry is not null)
        {
            return fromEntry.Rate;
        }

        // 库存单位 -> 其他单位（反向）
        if (fromUomId == stockUomId && toEntry is not null)
        {
            return 1m / toEntry.Rate;
        }

        // 双非库存单位通过库存单位桥接
        if (fromEntry is not null && toEntry is not null)
        {
            return fromEntry.Rate / toEntry.Rate;
        }

        return null;
    }
}
