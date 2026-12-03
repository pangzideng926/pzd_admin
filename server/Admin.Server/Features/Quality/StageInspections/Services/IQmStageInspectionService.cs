using Admin.Framework.Web;

namespace Admin.Server.Features.Quality.StageInspections.Services;

/// <summary>
/// 阶段质量检验服务契约（S6 B6-03 IPQC 首/巡/末检与在制冻结 + B6-04 FQC/OQC 检验）。
/// </summary>
public interface IQmStageInspectionService
{
    Task<PagedResult<StageInspectionDto>> GetPageAsync(StageInspectionPageQuery query, CancellationToken ct = default);
    Task<StageInspectionDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<StageInspectionPreviewDto> PreviewSamplingAsync(StageInspectionPreviewRequest request, CancellationToken ct = default);
    Task<StageInspectionDto> CreateAsync(CreateStageInspectionRequest request, CancellationToken ct = default);
    Task<StageInspectionDto> JudgeAsync(long id, JudgeStageInspectionRequest request, CancellationToken ct = default);
    Task<StageInspectionDto> ReleaseWipFreezeAsync(long id, ReleaseWipFreezeRequest request, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}
