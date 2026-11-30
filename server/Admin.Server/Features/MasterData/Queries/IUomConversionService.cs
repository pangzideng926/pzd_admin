namespace Admin.Server.Features.MasterData.Queries;

/// <summary>
/// 计量单位换算查询与计算服务（Spec §9.2：物料专属换算 -> 全局换算 -> 正反双向 -> 目标精度四舍五入）。
/// </summary>
public interface IUomConversionService
{
    Task<decimal> GetConversionRateAsync(
        long? materialId,
        long fromUomId,
        long toUomId,
        CancellationToken ct = default);

    Task<decimal> ConvertQtyAsync(
        long? materialId,
        long fromUomId,
        long toUomId,
        decimal qty,
        CancellationToken ct = default);
}
