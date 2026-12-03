using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Admin.Server.Features.Quality.StageInspections.Entities;
using Admin.Server.Features.Quality.StageInspections.Services;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.Quality.StageInspections;

/// <summary>
/// S6 B6-03 / B6-04 阶段质量检验控制器（IPQC 首/巡/末检与在制冻结 + FQC 完工检验 + OQC 出货检验）。
/// </summary>
[ApiController]
[Route("api/v1/qms/stage-inspections")]
public sealed class QmsStageInspectionsController(
    IQmStageInspectionService stageInspectionService) : ControllerBase
{
    [HttpGet]
    [Permission(QmsStageInspectPermissions.Select)]
    public async Task<ApiResult<PagedResult<StageInspectionDto>>> GetPage(
        [FromQuery] StageInspectionPageQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await stageInspectionService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission(QmsStageInspectPermissions.Select)]
    public async Task<ApiResult<StageInspectionDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await stageInspectionService.GetByIdAsync(id, ct));

    [HttpPost("preview-sampling")]
    [Permission(QmsStageInspectPermissions.Select)]
    public async Task<ApiResult<StageInspectionPreviewDto>> PreviewSampling(
        [FromBody] StageInspectionPreviewRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await stageInspectionService.PreviewSamplingAsync(request, ct));

    [HttpPost]
    [Permission(QmsStageInspectPermissions.Create)]
    [OpLog("新建阶段质量检验单", "质量管理")]
    public async Task<ApiResult<StageInspectionDto>> Create(
        [FromBody] CreateStageInspectionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await stageInspectionService.CreateAsync(request, ct));

    [HttpPost("{id:long}/judge")]
    [Permission(QmsStageInspectPermissions.Judge)]
    [OpLog("录入阶段检验判定结果", "质量管理")]
    public async Task<ApiResult<StageInspectionDto>> Judge(
        long id,
        [FromBody] JudgeStageInspectionRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await stageInspectionService.JudgeAsync(id, request, ct));

    [HttpPost("{id:long}/release-wip-freeze")]
    [Permission(QmsStageInspectPermissions.Release)]
    [OpLog("IPQC在制冻结评审放行解冻", "质量管理")]
    public async Task<ApiResult<StageInspectionDto>> ReleaseWipFreeze(
        long id,
        [FromBody] ReleaseWipFreezeRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await stageInspectionService.ReleaseWipFreezeAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission(QmsStageInspectPermissions.Delete)]
    [OpLog("删除待检阶段检验单", "质量管理")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await stageInspectionService.DeleteAsync(id, ct);
        return ApiResult.Ok();
    }
}
