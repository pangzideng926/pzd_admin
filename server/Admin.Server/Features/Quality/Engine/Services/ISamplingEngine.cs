namespace Admin.Server.Features.Quality.Engine.Services;

/// <summary>
/// 抽样计算与 GB/T 2828.1 严宽转移引擎接口（S6 B6-02）。
/// </summary>
public interface ISamplingEngine
{
    Task<SamplingCalculateResult> CalculateSamplingAsync(SamplingCalculateRequest request, CancellationToken ct = default);

    Task<AqlSwitchTransitionResult> RecordInspectionResultAsync(RecordInspectionResultRequest request, CancellationToken ct = default);

    Task<AqlSwitchStateDto> GetSwitchStateAsync(string stage, long materialId, long? partnerId = null, CancellationToken ct = default);

    Task<AqlSwitchStateDto> ResetSwitchStateAsync(string stage, long materialId, long? partnerId = null, string? targetSeverity = null, CancellationToken ct = default);
}
