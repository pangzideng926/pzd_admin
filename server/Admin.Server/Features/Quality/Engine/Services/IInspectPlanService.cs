namespace Admin.Server.Features.Quality.Engine.Services;

/// <summary>
/// 统一检验方案管理与方案匹配解析服务接口（S6 B6-01）。
/// </summary>
public interface IInspectPlanService
{
    Task<Admin.Framework.Web.PagedResult<InspectPlanDto>> GetPlansAsync(InspectPlanQuery query, CancellationToken ct = default);
    Task<InspectPlanDto> GetPlanByIdAsync(long id, CancellationToken ct = default);
    Task<InspectPlanDto> CreatePlanAsync(SaveInspectPlanRequest request, CancellationToken ct = default);
    Task<InspectPlanDto> UpdatePlanAsync(long id, SaveInspectPlanRequest request, CancellationToken ct = default);
    Task DeletePlanAsync(long id, CancellationToken ct = default);
    Task<InspectPlanDto> AuditPlanAsync(long id, CancellationToken ct = default);
    Task<InspectPlanDto> InvalidatePlanAsync(long id, CancellationToken ct = default);
    Task<InspectPlanDto> CreateNewVersionAsync(long id, CreateNewVersionRequest? request = null, CancellationToken ct = default);

    /// <summary>
    /// 按精准优先级匹配有效已审核方案（物料+往来单位 &gt; 物料通用 &gt; 物料类别+往来单位 &gt; 物料类别通用）；
    /// 若阶段为 IQC 且无独立方案记录，则自动兼容回退读取物料检验模式与 <c>qm_inspect_item</c> 主数据。
    /// </summary>
    Task<ResolvedInspectPlanDto?> ResolvePlanAsync(
        string stage,
        long materialId,
        long? partnerId = null,
        DateTime? asOfDate = null,
        CancellationToken ct = default);
}
