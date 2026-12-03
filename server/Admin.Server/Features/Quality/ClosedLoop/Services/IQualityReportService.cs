namespace Admin.Server.Features.Quality.ClosedLoop.Services;

/// <summary>
/// 质量报表服务契约：合格率汇总、不良帕累托（Pareto）与趋势统计（S8 B8-04）。
/// </summary>
public interface IQualityReportService
{
    Task<QualityReportSummaryDto> GetSummaryAsync(QualityReportQuery query, CancellationToken ct = default);
    Task<QualityParetoDto> GetParetoAsync(QualityReportQuery query, CancellationToken ct = default);
    Task<QualityTrendDto> GetTrendAsync(QualityReportQuery query, CancellationToken ct = default);
}
