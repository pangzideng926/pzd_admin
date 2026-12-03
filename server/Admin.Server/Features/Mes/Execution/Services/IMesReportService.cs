using Admin.Framework.Web;

namespace Admin.Server.Features.Mes.Execution.Services;

/// <summary>
/// S5 B5-02 报工流水、冲回与 B5-03 PDA 工位扫码解析服务契约。
/// </summary>
public interface IMesReportService
{
    Task<PagedResult<MesReportDto>> GetReportsAsync(MesReportQuery query, CancellationToken ct = default);
    Task<MesReportDto> GetReportByIdAsync(long id, CancellationToken ct = default);
    Task<MesReportDto> StartOperationAsync(StartOperationRequest request, CancellationToken ct = default);
    Task<MesReportDto> CompleteReportAsync(CompleteReportRequest request, CancellationToken ct = default);
    Task<MesReportDto> ReverseReportAsync(long id, ReverseReportRequest? request = null, CancellationToken ct = default);
    Task<PdaMesScanWorkOrderDto> ScanWorkOrderForPdaAsync(string code, long? workCenterId = null, int? stepSeq = null, CancellationToken ct = default);
    Task<IReadOnlyList<PdaMesDefectOptionDto>> GetPdaDefectOptionsAsync(CancellationToken ct = default);
}
