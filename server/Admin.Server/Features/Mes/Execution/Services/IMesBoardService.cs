using Admin.Server.Features.System.Tasks;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// S5 B5-04 生产看板汇总与生产异常任务提报服务契约。
/// </summary>
public interface IMesBoardService
{
    Task<MesBoardOverviewDto> GetOverviewAsync(MesBoardOverviewQuery query, CancellationToken ct = default);
    Task<TaskDto> ReportExceptionAsync(ReportMesExceptionRequest request, CancellationToken ct = default);
}
